using AlleyCat.Motion;
using AlleyCat.Navigation;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

public sealed partial class PlayerMotionBricksIntegrationTests
{
    /// <summary>Two source cycles service four actual endpoints before the one final idle connection.</summary>
    [Headless]
    [Fact]
    public Task FiniteNAVTurn_ServicesAllCuesBeforeFiniteArrival() => RunFixedFiniteTurnAsync(false);

    /// <summary>Cancelling with a successor pending reports acquired actor yaw rather than contrary generated hips.</summary>
    [Headless]
    [Fact]
    public Task FiniteNAVTurn_CancelPendingSuccessorReportsHeldActor() => RunFixedFiniteTurnAsync(true);

    private static async Task RunFixedFiniteTurnAsync(bool cancel)
    {
        Vector3 start = new(.5f, 0, -1.5f);
        await using NavigationFixedStepFixture fixture = await NavigationFixedStepFixture.CreateAsync(start, 0);
        MotionBricksNavigation nav = fixture.Navigation;
        const float requestedYaw = 2.8f; // Between one 120° source allocation and the 180° shortest-turn limit.
        var submitted = new List<long>();
        var endpoints = new List<long>();
        var played = new HashSet<long>();
        var targets = new List<Transform3D[][]>();
        float priorYaw = 0;
        fixture.Provider.Frames = 30;
        fixture.Provider.Response = (context, target, count) =>
        {
            var pose = (Transform3D[])target[0].Clone();
            pose[0].Origin = context[3][0].Origin;
            pose[0].Basis = new Basis(Vector3.Up, -.8f); // Deliberately disagrees with game-owned actor yaw.
            return [.. Enumerable.Repeat(pose, count)];
        };
        nav.WindowSubmitted += (ticket, _, target) =>
        {
            submitted.Add(ticket);
            targets.Add(target);
        };
        double? firstCuePlaybackFraction = null;
        nav.PlaybackObserved = (ticket, frames, frame) =>
        {
            if (frames is null)
            {
                return;
            }
            _ = played.Add(ticket);
            firstCuePlaybackFraction = ticket == submitted[0] ? frame / (frames.Length - 1) : null;
            if (frame >= frames.Length - 1)
            {
                endpoints.Add(ticket);
            }
        };
        double initialHeading = nav.RecordingAnatomicalHeading!.Value - Math.PI;
        Assert.Equal(NavigationDestinationResult.Accepted, nav.SetDestination(new(new Basis(Vector3.Up, requestedYaw), start), []));
        int released = 0;
        int firstCueSteps = 0;
        for (int tick = 0; tick <= 866; tick++)
        {
            await fixture.StepAsync();
            if (firstCuePlaybackFraction is { } fraction)
            {
                // The measured first-landmark progress of the left take, mapped onto the 120° allocation.
                double expected = initialHeading + (fraction * FirstLeftLiftMapping());
                Assert.InRange(Math.Abs(Math.IEEERemainder(fixture.Actor.GlobalRotation.Y - expected, Math.Tau)), 0, .0001);
                firstCueSteps++;
            }
            if (released == submitted.Count)
            {
                continue;
            }
            long ticket = submitted[released];
            if (cancel && released == 1)
            {
                Assert.Equal(submitted[0], Assert.Single(endpoints));
                await fixture.Provider.WaitForStartAsync(); // Pending successor.
                await fixture.StepAsync(); // Observe held actor while second cue is in flight.
                float actual = fixture.Actor.GlobalRotation.Y;
                Assert.True(actual > Mathf.DegToRad(nav.FacingToleranceDegrees));
                Assert.InRange(Math.Abs(Math.IEEERemainder(nav.RecordingMeasuredTransform.Basis.GetEuler().Y - actual, Math.Tau)), 0, .00001);
                nav.ClearDestination();
                await fixture.ReleaseAsync(ticket, expectDiscard: true, alreadyStarted: true);
                await fixture.StepAsync();
                NavigationTerminalOutcomeRecord outcome = Assert.Single(nav.TerminalOutcomes);
                Assert.Equal(NavigationTerminalReason.Cancellation, outcome.Reason);
                Assert.InRange(Math.Abs(Math.IEEERemainder(outcome.FinalTransform.YawRadians - actual, Math.Tau)), 0, .00001);
                Assert.DoesNotContain(ticket, played);
                return;
            }
            Assert.Equal(released, endpoints.Count);
            if (released > 0)
            {
                float actorYaw = fixture.Actor.GlobalRotation.Y;
                Assert.True(actorYaw > priorYaw);
                priorYaw = actorYaw;
            }
            await fixture.ReleaseAsync(ticket);
            released++;
        }
        Assert.False(cancel, "A played first cue must submit its pending successor.");
        Assert.True(firstCueSteps >= 50);
        Assert.Equal(5, submitted.Count);
        Assert.Equal(submitted, endpoints);
        SomaMotionData data = ProjectLocomotionFixture.Calibration();
        SomaTake take = ProjectLocomotionFixture.Take(data, "left_turn");
        StationaryTurnReference reference = ProjectLocomotionFixture.Sampler(data).TurnReference("left_turn");
        // The unchanged left take has two authored primary landmarks, repeated for the second allocation.
        int[] authoredCues = [reference.Feet[0].Frame, reference.Feet[1].Frame, reference.Feet[0].Frame, reference.Feet[1].Frame];
        double sourceSpan = reference.SignedSpan;
        const double fullCycle = 2 * Math.PI / 3; // ANIM-002: 120° maximum per cycle.
        double requestedArc = Math.IEEERemainder(requestedYaw - initialHeading, Math.Tau);
        Assert.True(requestedArc is > fullCycle and < Math.PI);
        for (int cue = 0; cue < authoredCues.Length; cue++)
        {
            double anchor = cue < 2 ? initialHeading : initialHeading + fullCycle;
            double allocation = cue < 2 ? fullCycle : requestedArc - fullCycle;
            Assert.Equal(4, targets[cue].Length);
            for (int row = 0; row < 4; row++)
            {
                int frame = authoredCues[cue] + row;
                ReadOnlySpan<Transform3D> authored = take.Frame(frame);
                double expectedYaw = anchor + (allocation * Progress(frame) / sourceSpan);
                // The leg-axis facing of the target root: its hips yaw plus the source frame's leg-to-hips offset.
                double actualYaw = SourceCycle.HipsHeading(targets[cue][row][0]) + take.LegHeadingAt(frame) - SourceCycle.HipsHeading(authored[0]);
                double yawError = Math.Abs(Math.IEEERemainder(actualYaw - expectedYaw, Math.Tau));
                Assert.True(yawError <= .0001, $"Cue {cue + 1}, row {row + 1}: root yaw error {yawError:R} rad.");
                for (int joint = 1; joint < targets[cue][row].Length; joint++)
                {
                    Assert.True(authored[joint].IsEqualApprox(targets[cue][row][joint]));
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

        NavigationTerminalOutcomeRecord completed = Assert.Single(nav.TerminalOutcomes);
        Assert.Equal(NavigationTerminalReason.ArrivalSequenceCompleted, completed.Reason);
        Assert.InRange(Math.Abs(Math.IEEERemainder(completed.FinalTransform.YawRadians - requestedYaw, Math.Tau)), 0, .00001);
        Assert.InRange(Math.Abs(Math.IEEERemainder(fixture.Actor.GlobalRotation.Y - requestedYaw, Math.Tau)), 0, .00001);
        Assert.Equal("settled-idle", nav.Phase);
    }
}
