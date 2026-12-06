using AlleyCat.Control;
using AlleyCat.Motion;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

public sealed partial class PlayerMotionBricksIntegrationTests
{
    /// <summary>Half-input source order through real input/submission wiring; synthetic endpoints, never native inference.</summary>
    [Headless]
    [Fact]
    public Task MappedTurn_HalfInputUsesBothPrimaryLifts() => CheckPrimaryGroupAsync(.5f);

    /// <summary>Full input uses the same source poses with wider angular separation.</summary>
    [Headless]
    [Fact]
    public Task MappedTurn_FullInputUsesBothPrimaryLifts() => CheckPrimaryGroupAsync(1);

    private static async Task CheckPrimaryGroupAsync(float magnitude)
    {
        var observations = new List<(int[] Frames, float[] Angles, bool RawNonRoots)>();
        foreach (int sign in new[] { -1, 1 })
        {
            await using StationaryTurnFixture fixture = await StationaryTurnFixture.CreateAsync();
            WalkingExperimentDriver driver = fixture.Driver;
            SomaInferenceWorker worker = fixture.UseSession(new MetadataTurnEndpointSession());
            var starts = new List<int>();
            var angles = new List<float>();
            bool rawNonRoots = true;
            SomaMotionData data = ProjectLocomotionFixture.Calibration();
            string role = sign < 0 ? "left_turn" : "right_turn";
            SomaTake take = ProjectLocomotionFixture.Take(data, role);
            int period = take.FrameCount - 1;
            driver.WindowSubmitted += (_, _, target) =>
            {
                int start = driver.LastReviewedRequest!.Value.WindowStart;
                starts.Add(start);
                int frame = SourceCycle.Locate(0, period, start).OriginalFrame;
                // Leg-axis facing of the placed root: its hips yaw plus the source frame's leg-to-hips offset.
                angles.Add(Mathf.RadToDeg((float)(SourceCycle.HipsHeading(target[0][0]) + take.LegHeadingAt(frame)
                    - SourceCycle.HipsHeading(take.Frame(frame)[0]))));
                for (int i = 0; i < 4; i++)
                {
                    ReadOnlySpan<Transform3D> raw = take.Frame(SourceCycle.Locate(0, period, start + i).OriginalFrame);
                    for (int joint = 1; joint < 77; joint++)
                    {
                        rawNonRoots &= raw[joint] == target[i][joint];
                    }
                }
            };
            fixture.Motion.SetStick(false, new Vector2(sign * magnitude, 0));
            for (int tick = 0; tick < 1600 && starts.Count < 5; tick++)
            {
                await fixture.TickThroughPublicationAsync(worker);
            }
            observations.Add(([.. starts], [.. angles], rawNonRoots));
            Assert.Equal("", fixture.Motion.Failure);
        }
        SomaMotionData calibration = ProjectLocomotionFixture.Calibration();
        LocomotionRoleSampler sampler = ProjectLocomotionFixture.Sampler(calibration);
        string[] roles = ["left_turn", "right_turn"];
        for (int role = 0; role < 2; role++)
        {
            StationaryTurnReference reference = sampler.TurnReference(roles[role]);
            int[] lifts = [reference.Feet[0].Frame, reference.Feet[1].Frame];
            Assert.Equal([.. Enumerable.Range(0, 5).Select(i => lifts[i % 2] + (i / 2 * reference.Period))], observations[role].Frames);
            Assert.True(observations[role].RawNonRoots);
            for (int i = 0; i < 5; i++)
            {
                // Absolute primary-lift facing for 120 degrees per cycle from the take's measured angular progress.
                double progress = Math.Abs(reference.Feet[i % 2].Angle) / Math.Abs(reference.SignedSpan);
                double expected = reference.Sign * magnitude * 120 * ((i / 2) + progress);
                Assert.InRange(Math.Abs(Math.IEEERemainder(observations[role].Angles[i] - expected, 360)), 0, .01);
            }
        }
    }
}
