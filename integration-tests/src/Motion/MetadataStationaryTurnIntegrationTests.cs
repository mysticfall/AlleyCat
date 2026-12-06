using AlleyCat.Control;
using AlleyCat.Motion;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

public sealed partial class PlayerMotionBricksIntegrationTests
{
    private sealed class ContraryTurnSession : SomaInferenceWorker.ISession
    {
        public Transform3D[][] Generate(Transform3D[][] context, Transform3D[][] target)
        {
            Transform3D[][] frames = [.. Enumerable.Range(0, 31).Select(_ => (Transform3D[])context[3].Clone())];
            foreach (Transform3D[] frame in frames)
            {
                frame[0].Basis = new Basis(Vector3.Up, -.8f);
            }
            return frames;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Contrary generated hips stay in the world pose; the actor follows the first mapped lift instead.</summary>
    [Headless]
    [Fact]
    public async Task PlannedCTRLTurn_ContraryHipsDoNotSteerActor()
    {
        await using ClosureFixture fixture = await ClosureFixture.CreateAsync(.75f);
        fixture.Player.ProcessMode = Node.ProcessModeEnum.Disabled;
        WalkingExperimentDriver driver = fixture.Motion.ContinuousDriver!;
        SomaInferenceWorker worker = fixture.Root.MotionWorkers.Create(() => new ContraryTurnSession());
        ExhaustionField("_worker").SetValue(driver, worker);
        Skeleton3D source = fixture.Skeleton.GetParent().GetParent<Skeleton3D>();
        double entry = fixture.Player.GlobalRotation.Y;
        fixture.Motion.SetStick(false, new Vector2(-1, 0));
        int checkedFrames = 0;
        for (int i = 0; i < 300; i++)
        {
            driver.Advance(1.0 / 120, Vector2.Zero, Basis.Identity, fixture.Motion.TurnIntent);
            driver.Observe();
            if (driver.RecordingPending && !driver.IsPlaying)
            {
                await WaitForMotionPublicationAsync(fixture.Tree, worker);
            }
            if (!driver.RecordingAdvanced)
            {
                continue;
            }
            // The first left lift is exactly one source-frame interval from entry.
            double expected = entry + (driver.RecordingFrame / 30 * FirstLeftLiftMapping());
            Assert.InRange(Math.Abs(fixture.Player.GlobalRotation.Y - expected), 0, .0001);
            Basis world = source.GlobalBasis * source.GetBoneGlobalPose(0).Basis;
            Basis generated = SomaMotionData.ModelToWorld * new Basis(Vector3.Up, -.8f);
            Assert.True(world.IsEqualApprox(generated));
            checkedFrames++;
            if (driver.RecordingFrame == 30)
            {
                break;
            }
        }
        Assert.True(checkedFrames >= 120);
        Assert.Equal(30, driver.RecordingFrame);
        double held = fixture.Player.GlobalRotation.Y;
        fixture.Motion.SetStick(false, Vector2.Zero);
        // The player is manually stepped; evaluate its tree to supply the release destination.
        fixture.Player.GetNode<AnimationTree>("AnimationTree").Advance(1.0 / 120);
        for (int i = 0; i < 180; i++)
        {
            driver.Advance(1.0 / 120, Vector2.Zero, Basis.Identity, 0);
            driver.Observe();
            if (driver.RecordingPending)
            {
                await WaitForMotionPublicationAsync(fixture.Tree, worker);
            }
            if (driver.RecordingAdvanced && driver.Phase == "settling")
            {
                Assert.Equal(0, driver.RecordingFrame);
                Assert.InRange(Math.Abs(fixture.Player.GlobalRotation.Y - held), 0, .00001);
                Basis world = source.GlobalBasis * source.GetBoneGlobalPose(0).Basis;
                Assert.True(world.IsEqualApprox(SomaMotionData.ModelToWorld * new Basis(Vector3.Up, -.8f)));
                return;
            }
        }
        Assert.Fail("No settling frame zero was consumed.");
    }

    /// <summary>Native-free endpoint fixture; not generated movement or visual acceptance.</summary>
    [Headless]
    [Fact]
    public async Task MetadataTurn_ProductionFirstPairUsesMeasuredCuesAndAngles()
    {
        {
            await using StationaryTurnFixture fixture = await StationaryTurnFixture.CreateAsync();
            WalkingExperimentDriver driver = fixture.Driver;
            SomaInferenceWorker worker = fixture.UseSession(new MetadataTurnEndpointSession());
            SomaMotionData data = ProjectLocomotionFixture.Calibration();
            SomaTake take = ProjectLocomotionFixture.Take(data, "left_turn");
            StationaryTurnReference reference = ProjectLocomotionFixture.Sampler(data).TurnReference("left_turn");
            var targets = new List<(int Frame, float Angle)>();
            driver.WindowSubmitted += (_, _, target) =>
            {
                int frame = driver.LastReviewedRequest!.Value.WindowStart % reference.Period;
                // Leg-axis facing of the placed root: its hips yaw plus the source frame's leg-to-hips offset.
                targets.Add((driver.LastReviewedRequest!.Value.WindowStart, Mathf.RadToDeg((float)(SourceCycle.HipsHeading(target[0][0])
                    + take.LegHeadingAt(frame) - SourceCycle.HipsHeading(take.Frame(frame)[0])))));
            };
            fixture.Motion.SetStick(false, new Vector2(-1, 0));
            for (int i = 0; i < 600 && targets.Count < 2; i++)
            {
                await fixture.TickThroughPublicationAsync(worker);
            }
            Assert.True(targets.Count >= 2);
            // 120 degrees per cycle, mapped at each primary lift's measured angular progress.
            for (int cue = 0; cue < 2; cue++)
            {
                Assert.Equal(reference.Feet[cue].Frame, targets[cue].Frame);
                double expected = 120 * reference.Feet[cue].Angle / Math.Abs(reference.SignedSpan);
                Assert.InRange(Math.Abs(targets[cue].Angle - expected), 0, .01);
            }
        }
    }

    /// <summary>Production scheduling with synthetic endpoints exercises prospective input and immutable cycle ownership.</summary>
    [Headless]
    [Fact]
    public async Task MetadataTurn_InputSnapshotsRetirementAndLagStayCoordinated()
    {
        {
            await using StationaryTurnFixture fixture = await StationaryTurnFixture.CreateAsync();
            WalkingExperimentDriver driver = fixture.Driver;
            SomaInferenceWorker worker = fixture.UseSession(new MetadataTurnEndpointSession());
            var submissions = new List<MetadataStationaryTurn.Snapshot>();
            long submittedTicket = 0;
            driver.WindowSubmitted += (ticket, _, _) =>
            {
                submittedTicket = ticket;
                if (driver.MetadataTurn is not null)
                {
                    submissions.Add(driver.LastMetadataTurnRequest!);
                }
            };
            fixture.Motion.SetStick(false, new Vector2(-1, 0));
            MetadataStationaryTurn state = driver.MetadataTurn!;
            async Task NextSubmissionAsync()
            {
                int previous = driver.Requests;
                for (int tick = 0; tick < 210 && driver.Requests == previous; tick++)
                {
                    await fixture.TickThroughPublicationAsync(worker);
                }
                Assert.Equal(previous + 1, driver.Requests);
            }
            await NextSubmissionAsync();
            MetadataStationaryTurn.Snapshot first = state.Owner!;
            long epoch = CompatibleTurnEpoch(fixture.Motion);
            long ticket = submittedTicket;
            fixture.Motion.SetStick(false, new Vector2(-.5f, 0));
            Assert.Same(first, state.Owner);
            Assert.Equal(ticket, submittedTicket);
            await NextSubmissionAsync();
            Assert.Equal(ticket, driver.LastAppliedRequest);
            Assert.Equal(1, state.Owner!.Magnitude);
            Assert.False(state.Complete(first));
            await NextSubmissionAsync();
            MetadataStationaryTurn.Snapshot partial = state.Owner!;
            Assert.Equal(.5, partial.Magnitude);
            ticket = submittedTicket;
            fixture.Motion.SetStick(false, new Vector2(-.75f, 0));
            Assert.Same(partial, state.Owner);
            Assert.Equal(ticket, submittedTicket);
            Assert.Equal(-.5f, driver.SubmittedTurnIntent);
            await NextSubmissionAsync();
            Assert.Equal(ticket, driver.LastAppliedRequest);
            Assert.Equal(-.5f, driver.SubmittedTurnIntent);
            await NextSubmissionAsync();
            Assert.Equal(-.75f, driver.SubmittedTurnIntent);
            Assert.Equal(epoch, CompatibleTurnEpoch(fixture.Motion));
            Assert.Equal(["LeftFoot", "RightFoot", "LeftFoot", "RightFoot", "LeftFoot"], submissions.Select(s => s.Foot));
            fixture.Motion.SetStick(false, Vector2.Zero);
            MetadataStationaryTurn.Snapshot retiredOnRelease = driver.LastMetadataTurnRequest!;
            Assert.Null(state.Owner);
            Assert.False(state.Complete(retiredOnRelease));
            Assert.Null(driver.MetadataTurn);
            Assert.False(driver.IsPlaying);
            Assert.False(driver.RecordingPending);
            fixture.Motion.SetStick(false, new Vector2(1, 0));
            Assert.NotSame(state, driver.MetadataTurn);
            Assert.Equal("right_turn", driver.MetadataTurn!.Reference.Role);
            Assert.Equal(0, driver.MetadataTurn.Cycle);
            await fixture.TickThroughPublicationAsync(worker);
            StationaryTurnReference right = ProjectLocomotionFixture.Sampler(ProjectLocomotionFixture.Calibration()).TurnReference("right_turn");
            Assert.Equal(right.Feet[0].Frame, driver.LastMetadataTurnRequest!.WindowStart);
            Assert.Equal(right.Feet[0].Foot, driver.LastMetadataTurnRequest.Foot);
            Assert.Equal("", fixture.Motion.Failure);
        }
    }

    /// <summary>Explicit windows retain raw articulation, uneven30Hz yaw variation and source order across the boundary.</summary>
    [Headless]
    [Fact]
    public void MetadataTurn_ExplicitWindowsPreserveDerivativesAndRawWrap()
    {
        SomaMotionData data = ProjectLocomotionFixture.Calibration();
        LocomotionRoleSampler sampler = ProjectLocomotionFixture.Sampler(data);
        SomaTake take = ProjectLocomotionFixture.Take(data, "left_turn");
        int period = take.FrameCount - 1;
        Assert.True(sampler.SetIntent("left_turn", 0));
        // The turn record's measured span, as the runtime mapping uses it; not recomputed from the samples.
        double span = take.TurnReference.SignedSpanRadians;
        (int Start, int[] Originals, int[] Cycles)[] windows = [
            (period / 2, [period / 2, (period / 2) + 1, (period / 2) + 2, (period / 2) + 3], [0, 0, 0, 0]),
            (period - 2, [period - 2, period - 1, 0, 1], [0, 0, 1, 1])];
        foreach ((int start, int[] originals, int[] cycles) in windows)
        {
            double[] expectedYaw = [.. originals.Select((f, i) => .5 * (Progress(f) + (cycles[i] * span)))];
            Transform3D[][] placed = sampler.FiniteTurnTargets("left_turn", 0, start, start, 0, .5, Vector3.Zero);
            Assert.Equal(start, sampler.Selection.WindowStart);
            double[] yaws = new double[4];
            for (int i = 0; i < 4; i++)
            {
                SourceCycle.Sample sample = SourceCycle.Locate(0, period, start + i);
                Assert.Equal(originals[i], sample.OriginalFrame);
                Assert.Equal(cycles[i], sample.CycleIndex);
                ReadOnlySpan<Transform3D> raw = take.Frame(originals[i]);
                for (int joint = 1; joint < data.Names.Length; joint++)
                {
                    Assert.Equal(raw[joint], placed[i][joint]);
                }
                // Leg-axis facing of the placed root: its hips yaw plus the source frame's leg-to-hips offset.
                yaws[i] = SourceCycle.HipsHeading(placed[i][0]) + take.LegHeadingAt(originals[i]) - SourceCycle.HipsHeading(raw[0]);
                Assert.InRange(Math.Abs(Math.IEEERemainder(yaws[i] - expectedYaw[i], Math.Tau)), 0, 1e-4);
                if (i > 0)
                {
                    double observedRate = Math.IEEERemainder(yaws[i] - yaws[i - 1], Math.Tau) * 30;
                    Assert.InRange(Math.Abs(observedRate - ((expectedYaw[i] - expectedYaw[i - 1]) * 30)), 0, 1e-2);
                }
            }
        }

        double Progress(int frame)
        {
            double total = 0;
            for (int i = 1; i <= frame; i++)
            {
                total += Math.IEEERemainder(take.LegHeadingAt(i) - take.LegHeadingAt(i - 1), Math.Tau);
            }
            return total;
        }
    }

    // The left take's first primary lift, mapped onto a full 120° allocation from its measured angular progress.
    private static double FirstLeftLiftMapping()
    {
        StationaryTurnReference left = ProjectLocomotionFixture.Sampler(ProjectLocomotionFixture.Calibration()).TurnReference("left_turn");
        return AngularTurnCycle.Maximum * left.Feet[0].Angle / Math.Abs(left.SignedSpan);
    }

    private sealed class MetadataTurnEndpointSession : SomaInferenceWorker.ISession
    {
        private int _calls;
        public Transform3D[][] Generate(Transform3D[][] context, Transform3D[][] target)
        {
            int count = ++_calls % 2 == 1 ? 30 : 50;
            return [.. Enumerable.Range(0, count).Select(i => context[3].Select((t, j) =>
                t.InterpolateWith(target[0][j], (float)i / (count - 1))).ToArray())];
        }
        public void Dispose()
        {
        }
    }
}
