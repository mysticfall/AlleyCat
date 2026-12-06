using AlleyCat.Animations;
using AlleyCat.Motion;
using AlleyCat.TestFramework;
using Godot;
using Xunit;
using Frame = AlleyCat.IntegrationTests.Animations.IdleTransitionHarness.Frame;

namespace AlleyCat.IntegrationTests.Animations;

/// <summary>
/// ANIM-003 TR12–TR21 on the installed reference female NPC with real MotionBricks inference: SOMA idle presentation,
/// idle↔idle and idle↔locomotion bridges, interruption and locomotion variant switching.
/// </summary>
/// <remarks>
/// Bounds come from the idle-bridge spike on the same rig (<c>game/temp/idle-spike/analysis4.txt</c>), measured per
/// 1/30 s on the final visible pose: a settled idle moves at most 0.32° per frame, while an unbridged cut moves
/// 44.5°; the unblended seam kinks measured 2.70°/frame² (no ease-out) and 2.99°/frame² (interruption without a velocity
/// blend), against a bridge-interior p95 of about 1.2°/frame².
/// </remarks>
[IsolatedProcess]
public sealed class CatalogueIdleTransitionTests
{

    /// <summary>Largest body-bone rotation per 1/30 s at a writer seam: the settled idle envelope plus margin.</summary>
    private const double SeamPoseBound = .5;

    /// <summary>Largest body-bone angular-velocity change per 1/30 s around a seam or interruption.</summary>
    internal const double SeamAccelerationBound = 1.5;

    /// <summary>Largest unmapped-bone translation per 1/30 s at a writer seam (spike idle joints move about 0.1 cm).</summary>
    private const double UnmappedSeamPositionBound = .002;

    /// <summary>
    /// TR12–TR13: while an idle plays, the retargeter presents it from the hidden SOMA source skeleton every tick, the
    /// source skeleton holds the catalogue take's own SOMA sample, and the AnimationTree keeps running.
    /// </summary>
    [Fact]
    public async Task Idle_PresentsThroughTheSomaRetargeter()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        SomaMotionData data = new(ProjectSettings.GlobalizePath("res://assets/animations/motionbricks/poses.json"));
        SomaTake take = AnimationCatalogue.RequireFor(harness.Actor).Idle.GetClip(data, "default");
        Skeleton3D source = harness.Retarget.GetParent<Skeleton3D>();
        AnimationTree tree = harness.Actor.GetNode<AnimationTree>("AnimationTree");
        int[] joints = [.. new[] { "Spine1", "Chest", "Neck1", "Head", "LeftArm", "RightArm", "LeftLeg", "RightLeg" }
            .Select(name => Array.IndexOf(data.Names, name))];
        double worst = 0, motion = 0;
        int samples = 0, retargetActive = 0;
        Quaternion[]? first = null;
        void Check()
        {
            if (!harness.Navigation.IdleOwnsBody)
            {
                return;
            }

            retargetActive += harness.Retarget.Active ? 1 : 0;
            double time = harness.Navigation.IdleTime * 30;
            int a = (int)Math.Floor(time) % take.FrameCount, b = (a + 1) % take.FrameCount;
            first ??= [.. joints.Select(source.GetBonePoseRotation)];
            for (int i = 0; i < joints.Length; i++)
            {
                int j = joints[i];
                Quaternion expected = take.Frame(a)[j].Basis.GetRotationQuaternion()
                    .Slerp(take.Frame(b)[j].Basis.GetRotationQuaternion(), (float)(time - Math.Floor(time)));
                Quaternion shown = source.GetBonePoseRotation(j);
                worst = Math.Max(worst, Mathf.RadToDeg(expected.AngleTo(shown)));
                motion = Math.Max(motion, Mathf.RadToDeg(first[i].AngleTo(shown)));
            }

            samples++;
        }

        harness.Skeleton.SkeletonUpdated += Check;
        try
        {
            await harness.PhysicsFramesAsync(90);
        }
        finally
        {
            harness.Skeleton.SkeletonUpdated -= Check;
        }

        Note($"idle samples {samples}, worst source deviation from the take {worst:F4}°, take motion {motion:F3}°, retarget active {retargetActive}");
        Assert.True(samples >= 80, $"Only {samples} idle observations.");
        Assert.Equal(samples, retargetActive);
        Assert.True(motion > .05, $"The idle did not move ({motion:F4}°); the check is vacuous.");
        Assert.True(worst < .5, $"The SOMA source skeleton deviated {worst:F4}° from the idle take.");
        Assert.True(tree.Active, "The AnimationTree stopped while the idle played.");
        Assert.Equal("initial-idle", harness.Navigation.Phase);
    }

    /// <summary>
    /// TR15–TR19: an idle change bridges from the realised pose into the new idle's start, with ease-in, ease-out, held
    /// actor, carried hips and continuous unmapped bones, then plays the target. One transition event is raised.
    /// </summary>
    [Fact]
    public async Task IdleToIdle_BridgesIntoTargetWithoutPop()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(30);
        harness.StartRecording();
        await harness.PhysicsFramesAsync(20);
        Vector3 actor = harness.Actor.GlobalPosition;
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => !harness.Navigation.IdleOwnsBody, 120, "bridge start");
        IdleBridgePlan plan = Assert.NotNull(harness.Navigation.ActiveBridgePlan);
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody, 240, "slump");
        await harness.PhysicsFramesAsync(60);
        harness.StopRecording();
        harness.Dump("idle_to_idle");

        Assert.Equal(new IdleBridgePlan(true, true, true, true, AnimationTransitionKind.IdleToIdle), plan);
        AnimationTransition transition = Assert.Single(harness.Transitions);
        Assert.Equal((AnimationCategory.Idle, "slump", AnimationTransitionKind.IdleToIdle),
            (transition.Category, transition.Entry.ID, transition.Kind));
        Assert.Same(harness.Actor, transition.Subject);
        Assert.Equal("slump", harness.Navigation.CurrentIdle?.ID);
        Assert.Equal("settled-idle", harness.Navigation.Phase);
        Assert.True(harness.Actor.GlobalPosition.DistanceTo(actor) < 1e-4f, "A stationary idle bridge moved the actor.");
        AssertSeams(harness.Frames, expected: 2);
        AssertUnmappedBlend(harness.Frames);
        AssertHipsCarried(harness.Frames);
    }

    /// <summary>
    /// TR20: a new idle request during a bridge restarts from the current realised pose with a velocity blend; a request
    /// for the bridge's own target changes nothing; a result superseded by a newer request before it arrives is
    /// discarded. Context-age (staleness) regeneration is covered by the <c>StaleContext_*</c> tests.
    /// </summary>
    [Fact]
    public async Task Interruption_RestartsFromRealisedPoseWithVelocityBlend()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(30);
        int discarded = harness.Navigation.DiscardedResults;
        harness.StartRecording();
        await harness.PhysicsFramesAsync(10);

        // Superseded before installation: only the latest request may be installed.
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.PhysicsFramesAsync(1);
        Assert.True(harness.Navigation.SetIdlePreference(null));
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => !harness.Navigation.IdleOwnsBody, 120, "first bridge");
        _ = Assert.Single(harness.Transitions);
        await harness.PhysicsFramesAsync(24);
        Assert.False(harness.Navigation.IdleOwnsBody);
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.PhysicsFramesAsync(4);
        _ = Assert.Single(harness.Transitions);

        long interruptTick = (long)Engine.GetPhysicsFrames();
        Assert.True(harness.Navigation.SetIdlePreference(null));
        await harness.WaitUntilAsync(() => harness.Transitions.Count == 2, 120, "interrupting bridge");
        IdleBridgePlan plan = Assert.NotNull(harness.Navigation.ActiveBridgePlan);
        Assert.True(harness.Navigation.VelocityBlendActive);
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody, 240, "default");
        await harness.PhysicsFramesAsync(45);
        harness.StopRecording();
        harness.Dump("interruption");

        Assert.Equal(new IdleBridgePlan(false, true, true, true, AnimationTransitionKind.IdleToIdle), plan);
        Assert.Equal(["slump", "default"], harness.Transitions.Select(t => t.Entry.ID));
        Assert.Equal("default", harness.Navigation.CurrentIdle?.ID);
        Assert.True(harness.Navigation.DiscardedResults > discarded, "The superseded request result was not rejected.");
        AssertSeams(harness.Frames, expected: 2);
        int install = harness.Frames.ToList().FindIndex(f => f.Tick > interruptTick && f.Blend);
        Assert.True(install > 4, "No blended interruption install was observed.");
        double acceleration = Enumerable.Range(install, 8).Where(i => i < harness.Frames.Count)
            .Max(i => IdleTransitionHarness.MaxAcceleration(harness.Frames[i - 4], harness.Frames[i - 2], harness.Frames[i]));
        // Same-run reference: the replacement bridge's own interior acceleration, away from the blend and the seams.
        int blendEnd = Enumerable.Range(install, harness.Frames.Count - install).First(i => !harness.Frames[i].Blend);
        int seamIn = Enumerable.Range(blendEnd, harness.Frames.Count - blendEnd).First(i => harness.Frames[i].Idle);
        double interior = Enumerable.Range(blendEnd + 12, Math.Max(0, seamIn - blendEnd - 24))
            .Select(i => IdleTransitionHarness.MaxAcceleration(harness.Frames[i - 4], harness.Frames[i - 2], harness.Frames[i])).DefaultIfEmpty().Max();
        double before = Enumerable.Range(install - 12, 8)
            .Max(i => IdleTransitionHarness.MaxAcceleration(harness.Frames[i - 4], harness.Frames[i - 2], harness.Frames[i]));
        Note($"interruption acceleration {acceleration:F3}°/frame² (outgoing bridge before {before:F3}, replacement interior {interior:F3}); install phase {harness.Frames[install].Time * 30 % 1:F2} frame");
        Assert.True(acceleration <= SeamAccelerationBound, $"Interruption velocity kink {acceleration:F3}°/frame².");
        AssertUnmappedBlend(harness.Frames);
    }

    /// <summary>
    /// TR15, TR21: a move request bridges from the idle into locomotion, and arrival bridges into the effective idle's
    /// start, then the idle plays.
    /// </summary>
    [Fact]
    public async Task IdleToLocomotionAndBack_BridgesThroughNavigation()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(30);
        harness.StartRecording();
        await harness.PhysicsFramesAsync(20);
        Vector3 start = harness.Actor.GlobalPosition;
        var destination = new Transform3D(Basis.Identity, start + new Vector3(0, 0, -1.6f));
        Assert.Equal(0, harness.Scene.Call("_submit_destination", destination, Array.Empty<Vector3>()).AsInt32());
        await harness.WaitUntilAsync(() => !harness.Navigation.IdleOwnsBody, 240, "departure");
        IdleBridgePlan departure = Assert.NotNull(harness.Navigation.ActiveBridgePlan);
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody && harness.Navigation.Phase == "settled-idle", 900, "arrival into idle");
        await harness.PhysicsFramesAsync(60);
        harness.StopRecording();
        harness.Dump("idle_locomotion_idle");

        Assert.Equal("", harness.Navigation.Failure);
        Assert.Equal(new IdleBridgePlan(true, false, false, true, AnimationTransitionKind.IdleToLocomotion), departure);
        Assert.Equal([(AnimationTransitionKind.IdleToLocomotion, "default"), (AnimationTransitionKind.LocomotionToIdle, "default")],
            harness.Transitions.Select(t => (t.Kind, t.Entry.ID)));
        Assert.True(harness.Actor.GlobalPosition.DistanceTo(destination.Origin) < .35f,
            $"Arrived {harness.Actor.GlobalPosition.DistanceTo(destination.Origin):F3} m from the destination.");
        AssertSeams(harness.Frames, expected: 2);
        AssertUnmappedBlend(harness.Frames);
    }

    /// <summary>
    /// TR15, ANIM-002 TR4: switching the locomotion variant while moving samples the new set for later windows, rejects
    /// stale work, announces the switch once and completes the move. Unknown ids are refused without change.
    /// </summary>
    [Fact]
    public async Task LocomotionVariantSwitch_SamplesNewVariantWhileMoving()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        Assert.False(harness.Navigation.SetIdlePreference("missing"));
        Assert.False(harness.Navigation.SetLocomotionPreference("missing"));
        Assert.Equal("default", harness.Navigation.CurrentLocomotion?.ID);
        await harness.WarmUpAsync();
        Vector3 start = harness.Actor.GlobalPosition;
        var destination = new Transform3D(Basis.Identity, start + new Vector3(0, 0, -3f));
        Assert.Equal(0, harness.Scene.Call("_submit_destination", destination, Array.Empty<Vector3>()).AsInt32());
        await harness.WaitUntilAsync(() => harness.Navigation.Phase is "departure" or "sustained-walk", 300, "walking");
        int windows = harness.Windows.Count;
        Assert.True(harness.Navigation.SetLocomotionPreference("stroll"));
        await harness.WaitUntilAsync(() => harness.Transitions.Any(t => t.Kind == AnimationTransitionKind.LocomotionToLocomotion), 300, "variant switch");
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody && harness.Navigation.Phase == "settled-idle", 900, "arrival");

        Assert.Equal("", harness.Navigation.Failure);
        Assert.Equal("stroll", harness.Navigation.CurrentLocomotion?.ID);
        Assert.True(harness.Windows.Count > windows);
        Assert.Equal(1, harness.Transitions.Count(t => t.Kind == AnimationTransitionKind.LocomotionToLocomotion));
        Assert.Equal("stroll", harness.Transitions.Single(t => t.Kind == AnimationTransitionKind.LocomotionToLocomotion).Entry.ID);
        Assert.Equal(AnimationTransitionKind.LocomotionToIdle, harness.Transitions[^1].Kind);
    }

    /// <summary>
    /// TR20 (B1): from an idle, X → Y (pending) → X cancels Y. Y never installs or announces, and X stays.
    /// </summary>
    [Fact]
    public async Task Redirect_FromIdleBackToCurrentCancelsPendingTarget()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(20);
        int discarded = harness.Navigation.DiscardedResults;
        int windows = harness.Windows.Count;
        // Hold the slump generation long enough to redirect while it is pending, but below the staleness limit.
        harness.DelayNextGeneration(TimeSpan.FromMilliseconds(250));
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => harness.Windows.Count > windows, 30, "slump submission");
        long slump = harness.Windows[^1];
        Assert.True(harness.Navigation.SetIdlePreference(null));
        await harness.PhysicsFramesAsync(90);

        Assert.DoesNotContain(slump, harness.Installed);
        Assert.Empty(harness.Transitions);
        Assert.True(harness.Navigation.IdleOwnsBody);
        Assert.Equal("default", harness.Navigation.CurrentIdle?.ID);
        Assert.Equal(windows + 1, harness.Windows.Count);
        Assert.True(harness.Navigation.DiscardedResults > discarded, "The cancelled slump result was not discarded.");
        Assert.Equal("", harness.Navigation.Failure);
    }

    /// <summary>
    /// TR20 (B1): during an X bridge, X → Y (pending) → X cancels Y; the X bridge plays on into X with no
    /// further event.
    /// </summary>
    [Fact]
    public async Task Redirect_DuringBridgeBackToItsTargetCancelsPendingTarget()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(20);
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => !harness.Navigation.IdleOwnsBody, 120, "slump bridge");
        await harness.PhysicsFramesAsync(12);
        int windows = harness.Windows.Count;
        harness.DelayNextGeneration(TimeSpan.FromMilliseconds(250));
        Assert.True(harness.Navigation.SetIdlePreference(null));
        await harness.WaitUntilAsync(() => harness.Windows.Count > windows, 30, "default submission");
        long other = harness.Windows[^1];
        Assert.False(harness.Navigation.IdleOwnsBody);
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody, 240, "slump");
        await harness.PhysicsFramesAsync(30);

        Assert.DoesNotContain(other, harness.Installed);
        Assert.Equal(["slump"], harness.Transitions.Select(t => t.Entry.ID));
        Assert.Equal("slump", harness.Navigation.CurrentIdle?.ID);
        Assert.Equal("settled-idle", harness.Navigation.Phase);
        Assert.Equal(windows + 1, harness.Windows.Count);
    }

    /// <summary>TR20 (B2): an idle bridge whose realised context aged past the limit is regenerated, never installed.</summary>
    [Fact]
    public async Task StaleContext_IdleBridgeIsRegeneratedNotInstalled()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(20);
        int stale = harness.Navigation.StaleBridgeRegenerations, windows = harness.Windows.Count;
        // The delay exceeds MaxBridgeContextAge (0.5 s) of physics time while the idle keeps playing.
        harness.DelayNextGeneration(TimeSpan.FromMilliseconds(900));
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => harness.Windows.Count > windows, 30, "slump submission");
        long first = harness.Windows[^1];
        await harness.WaitUntilAsync(() => harness.Navigation.StaleBridgeRegenerations > stale, 240, "stale rejection");
        Assert.True(harness.Navigation.IdleOwnsBody, "The body stopped playing the idle while generation was slow.");
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody && harness.Navigation.CurrentIdle?.ID == "slump" &&
            harness.Installed.Count > 0, 360, "regenerated slump");

        Assert.DoesNotContain(first, harness.Installed);
        Assert.Contains(harness.Installed, ticket => ticket > first);
        Assert.Equal(stale + 1, harness.Navigation.StaleBridgeRegenerations);
        Assert.Equal(["slump"], harness.Transitions.Select(t => t.Entry.ID));
    }

    /// <summary>
    /// TR20 (B2): a departure from an idle whose realised context aged past the limit is regenerated, never
    /// installed; the regenerated departure starts at its elapsed time and the move completes.
    /// </summary>
    [Fact]
    public async Task StaleContext_DepartureIsRegeneratedNotInstalled()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        await harness.PhysicsFramesAsync(20);
        int stale = harness.Navigation.StaleBridgeRegenerations, windows = harness.Windows.Count;
        harness.DelayNextGeneration(TimeSpan.FromMilliseconds(900));
        var destination = new Transform3D(Basis.Identity, harness.Actor.GlobalPosition + new Vector3(0, 0, -1.6f));
        Assert.Equal(0, harness.Scene.Call("_submit_destination", destination, Array.Empty<Vector3>()).AsInt32());
        await harness.WaitUntilAsync(() => harness.Windows.Count > windows, 60, "departure submission");
        long first = harness.Windows[^1];
        await harness.WaitUntilAsync(() => harness.Navigation.StaleBridgeRegenerations > stale, 240, "stale rejection");
        Assert.True(harness.Navigation.IdleOwnsBody, "The body stopped playing the idle while generation was slow.");
        await harness.WaitUntilAsync(() => !harness.Navigation.IdleOwnsBody, 240, "regenerated departure");

        Assert.DoesNotContain(first, harness.Installed);
        Assert.Equal(stale + 1, harness.Navigation.StaleBridgeRegenerations);
        Assert.Equal(new IdleBridgePlan(true, false, false, true, AnimationTransitionKind.IdleToLocomotion), harness.Navigation.ActiveBridgePlan);
        await harness.WaitUntilAsync(() => harness.Navigation.IdleOwnsBody && harness.Navigation.Phase == "settled-idle", 900, "arrival");
        Assert.Equal("", harness.Navigation.Failure);
        Assert.Equal([AnimationTransitionKind.IdleToLocomotion, AnimationTransitionKind.LocomotionToIdle], harness.Transitions.Select(t => t.Kind));
    }

    /// <summary>
    /// TR14, TR16: an idle target window is at least four consecutive 30 Hz SOMA frames from the idle start, unchanged
    /// apart from placement, and its first frame matches the realised reading of the idle at its start.
    /// </summary>
    [Fact]
    public async Task IdleTargetWindow_IsTheIdleStart()
    {
        await using IdleTransitionHarness harness = await IdleTransitionHarness.StartAsync();
        await harness.WarmUpAsync();
        SomaMotionData data = new(ProjectSettings.GlobalizePath("res://assets/animations/motionbricks/poses.json"));
        SomaTake take = AnimationCatalogue.RequireFor(harness.Actor).Idle.GetClip(data, "slump");
        int windows = harness.Windows.Count;
        Assert.True(harness.Navigation.SetIdlePreference("slump"));
        await harness.WaitUntilAsync(() => harness.Windows.Count > windows, 30, "slump submission");
        Transform3D[][] target = harness.Targets[harness.Windows[^1]];
        Transform3D[]? realised = null;
        double realisedAt = double.NaN;
        void Observed()
        {
            if (realised is null && harness.Navigation.IdleOwnsBody && harness.Navigation.CurrentIdle?.ID == "slump")
            {
                realised = harness.Navigation.RealisedFeedback.ToArray();
                realisedAt = harness.Navigation.IdleTime;
            }
        }

        harness.Navigation.PoseObserved += Observed;
        try
        {
            await harness.WaitUntilAsync(() => realised is not null, 360, "slump observation");
        }
        finally
        {
            harness.Navigation.PoseObserved -= Observed;
        }

        Assert.True(target.Length >= 4, $"Target window has {target.Length} frames.");
        double worst = 0;
        for (int f = 0; f < 4; f++)
        {
            for (int j = 1; j < data.Names.Length; j++)
            {
                worst = Math.Max(worst, PreciseAngle(take.Frame(f)[j].Basis.GetRotationQuaternion(), target[f][j].Basis.GetRotationQuaternion()));
            }
        }

        // The first frame equals the realised pose read at the idle start through the retargeter (independent reader path).
        string[] bones = ["Spine1", "Chest", "Neck1", "Head", "LeftArm", "RightArm", "LeftLeg", "RightLeg"];
        double start = bones.Select(bone => Array.IndexOf(data.Names, bone))
            .Max(soma => Mathf.RadToDeg(target[0][soma].Basis.GetRotationQuaternion().AngleTo(realised![soma].Basis.GetRotationQuaternion())));
        Note($"target window {target.Length} frames: non-root deviation from the take {worst:F4}°; frame 0 vs realised idle start at {realisedAt:F3}s {start:F4}°");
        Assert.True(worst < .01, $"Target window articulation differs from the idle start by {worst:F4}°.");
        Assert.True(realisedAt < 2.0 / 30, $"First idle observation was at {realisedAt:F3}s, not the idle start.");
        Assert.True(start < .5, $"Target frame 0 differs {start:F4}° from the realised idle start.");
    }

    /// <summary>Angle between rotations in degrees, via atan2 in double precision so sub-degree angles stay accurate.</summary>
    private static double PreciseAngle(Quaternion a, Quaternion b)
    {
        // Relative rotation r = a⁻¹ b, expanded in double.
        double ax = -a.X, ay = -a.Y, az = -a.Z, aw = a.W, bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        double x = (aw * bx) + (ax * bw) + (ay * bz) - (az * by);
        double y = (aw * by) - (ax * bz) + (ay * bw) + (az * bx);
        double z = (aw * bz) + (ax * by) - (ay * bx) + (az * bw);
        double w = (aw * bw) - (ax * bx) - (ay * by) - (az * bz);
        return 2 * Math.Atan2(Math.Sqrt((x * x) + (y * y) + (z * z)), Math.Abs(w)) * 180 / Math.PI;
    }

    internal static void AssertSeams(IReadOnlyList<Frame> frames, int expected)
    {
        List<int> seams = [.. Enumerable.Range(1, frames.Count - 1).Where(i => frames[i].Idle != frames[i - 1].Idle)];
        Assert.Equal(expected, seams.Count);
        double idle = Enumerable.Range(2, frames.Count - 2).Where(i => frames[i].Idle && frames[i - 2].Idle)
            .Select(i => IdleTransitionHarness.MaxRotationDelta(frames[i - 2], frames[i]).Degrees).DefaultIfEmpty().Max();
        foreach (int seam in seams)
        {
            Assert.True(seam >= 4 && seam + 3 < frames.Count, $"Seam {seam} lacks a surrounding observation window.");
            double pose = Enumerable.Range(seam, 2).Max(i => IdleTransitionHarness.MaxRotationDelta(frames[i - 2], frames[i]).Degrees);
            double acceleration = Enumerable.Range(seam, 3)
                .Max(i => IdleTransitionHarness.MaxAcceleration(frames[i - 4], frames[i - 2], frames[i]));
            Note($"seam at {frames[seam].Tick} ({(frames[seam].Idle ? "into idle" : "out of idle")}): pose {pose:F3}°/frame, acceleration {acceleration:F3}°/frame², settled idle max {idle:F3}°/frame");
            Assert.True(pose <= SeamPoseBound, $"Pose pop of {pose:F3}° per frame at the seam at tick {frames[seam].Tick}.");
            Assert.True(acceleration <= SeamAccelerationBound, $"Velocity kink of {acceleration:F3}°/frame² at the seam at tick {frames[seam].Tick}.");
        }
    }

    // TR19: bones outside the SOMA map stay with the AnimationTree and never snap at a seam. They may follow the body
    // (forearm twists track the arms), but never step at a seam or outpace the body.
    internal static void AssertUnmappedBlend(IReadOnlyList<Frame> frames)
    {
        double rotation = 0, position = 0, body = 0, seamRotation = 0, seamPosition = 0;
        for (int i = 2; i < frames.Count; i++)
        {
            (double r, double p) = IdleTransitionHarness.UnmappedDelta(frames[i - 2], frames[i]);
            rotation = Math.Max(rotation, r);
            position = Math.Max(position, p);
            body = Math.Max(body, IdleTransitionHarness.MaxRotationDelta(frames[i - 2], frames[i]).Degrees);
            bool seam = frames[i].Idle != frames[i - 1].Idle || (i + 1 < frames.Count && frames[i + 1].Idle != frames[i].Idle);
            if (seam)
            {
                seamRotation = Math.Max(seamRotation, r);
                seamPosition = Math.Max(seamPosition, p);
            }
        }

        Note($"unmapped bones max change per frame: {rotation:F3}° (body {body:F3}°), {position * 100:F3} cm; at seams {seamRotation:F3}°, {seamPosition * 100:F3} cm");
        Assert.True(seamRotation <= SeamPoseBound, $"Unmapped bone snapped by {seamRotation:F3}° at a seam.");
        Assert.True(seamPosition <= UnmappedSeamPositionBound, $"Unmapped bone snapped by {seamPosition * 100:F3} cm at a seam.");
        Assert.True(rotation <= body, $"Unmapped bone moved {rotation:F3}° per frame, faster than the body ({body:F3}°).");
    }

    private static void AssertHipsCarried(IReadOnlyList<Frame> frames)
    {
        // The hips keep their lateral offset from the actor through the bridge rather than being pinned above it.
        double[] offsets = [.. frames.Where(f => !f.Idle).Select(f => (double)new Vector2(f.HipsWorld.X - f.ActorWorld.X, f.HipsWorld.Z - f.ActorWorld.Z).Length())];
        double hipsStep = Enumerable.Range(2, frames.Count - 2).Max(i => frames[i].HipsWorld.DistanceTo(frames[i - 2].HipsWorld));
        Note($"bridge hips offset {offsets.Min() * 100:F2}–{offsets.Max() * 100:F2} cm, hips max step {hipsStep * 100:F3} cm/frame");
        Assert.True(offsets.Max() > .002, "Hips were pinned above the actor through the bridge.");
        Assert.True(hipsStep < .01, $"Hips jumped {hipsStep * 100:F3} cm in one frame.");
    }

    /// <summary>Appends diagnostic measurements to <c>res://temp/anim003-transitions/traces/measurements.log</c>.</summary>
    internal static void Note(string line)
    {
        if (!IdleTransitionHarness.WritesTraces)
        {
            return;
        }

        string directory = ProjectSettings.GlobalizePath("res://temp/anim003-transitions/traces/");
        _ = Directory.CreateDirectory(directory);
        File.AppendAllText(Path.Combine(directory, "measurements.log"), $"{DateTime.Now:O} {line}{System.Environment.NewLine}");
    }
}
