using System.Text.Json;
using AlleyCat.IntegrationTests.Support;
using AlleyCat.Motion;
using AlleyCat.Navigation;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

public sealed partial class PlayerMotionBricksIntegrationTests
{
    /// <summary>
    /// Source-coordinate control across the negative-angle cycle boundary; no provider. Expected facing comes from the
    /// take's own leg-axis facing under the turn record convention, unwrapped from the episode start.
    /// </summary>
    [Headless]
    [Fact]
    public void FiniteNAVTurn_RightCyclesPreserveAllFourSourceRowsAndPlacement()
    {
        SomaMotionData data = ProjectLocomotionFixture.Calibration();
        LocomotionRoleSampler sampler = ProjectLocomotionFixture.Sampler(data);
        SomaTake take = ProjectLocomotionFixture.Take(data, "right_turn");
        StationaryTurnReference reference = sampler.TurnReference("right_turn");
        var plan = new FiniteTerminalTurnPlan(reference, .4, -Math.PI);
        double span = reference.SignedSpan;
        Vector3 ground = new(2, 0, 3);
        foreach (FiniteTerminalTurnPlan.Cue cue in plan.Cues)
        {
            Transform3D[][] target = sampler.FiniteTurnTargets("right_turn", cue.Index, cue.VirtualFrame, cue.LocalPhase, cue.CycleStart - Math.PI, cue.Scale, ground);
            Assert.Equal(cue.VirtualFrame, sampler.Selection.WindowStart);
            Transform3D first = take.Frame(cue.Frame)[0];
            double firstMapped = cue.CycleStart - Math.PI + (cue.Allocation * Progress(cue.Frame) / span);
            var placement = new Basis(Vector3.Up, (float)(firstMapped - take.LegHeadingAt(cue.Frame)));
            for (int f = 0; f < 4; f++)
            {
                ReadOnlySpan<Transform3D> raw = take.Frame(cue.Frame + f);
                double expected = cue.CycleStart - Math.PI + (cue.Allocation * Progress(cue.Frame + f) / span);
                // The leg-axis facing of the placed root: its hips yaw plus the source frame's leg-to-hips offset.
                double observed = SourceCycle.HipsHeading(target[f][0]) + take.LegHeadingAt(cue.Frame + f) - SourceCycle.HipsHeading(raw[0]);
                Assert.InRange(Math.Abs(Math.IEEERemainder(expected - observed, Math.Tau)), 0, 1e-4);
                Assert.Equal(raw[0].Origin.Y, target[f][0].Origin.Y, 5);
                for (int j = 1; j < data.Names.Length; j++)
                {
                    Assert.True(raw[j].IsEqualApprox(target[f][j]));
                }

                Vector3 expectedPosition = ground + (placement * new Vector3(raw[0].Origin.X - first.Origin.X, 0, raw[0].Origin.Z - first.Origin.Z));
                Assert.InRange(Math.Abs(target[f][0].Origin.X - expectedPosition.X), 0, 1e-4);
                Assert.InRange(Math.Abs(target[f][0].Origin.Z - expectedPosition.Z), 0, 1e-4);
            }
            Assert.InRange(target[0][0].Origin.X - ground.X, -1e-5f, 1e-5f);
            Assert.InRange(target[0][0].Origin.Z - ground.Z, -1e-5f, 1e-5f);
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

    private sealed class GatedFiniteTurnSession : SomaInferenceWorker.ISession
    {
        internal readonly ManualResetEventSlim Release = new(false);
        internal int Calls;
        internal bool Disposed;
        public Transform3D[][] Generate(Transform3D[][] context, Transform3D[][] target)
        {
            return Interlocked.Increment(ref Calls) == 1 && !Release.Wait(TimeSpan.FromSeconds(10))
                ? throw new TimeoutException("Synthetic worker gate not released.")
                : [.. Enumerable.Range(0, 30).Select(f => context[3].Select((p, j) => SomaMotionData.Blend(p, target[0][j], f / 29f)).ToArray())];
        }
        public void Dispose()
        {
            Disposed = true;
            Release.Dispose();
        }
    }

    /// <summary>Pending old-owner synthetic work cannot service a cancelled or replacement plan.</summary>
    [Headless]
    [Fact]
    public async Task FiniteNAVTurn_CancelAndReplacementInvalidatePendingCueWithoutService()
    {
        SceneTree tree = TestUtils.GetSceneTree();
        var root = new ProbeGame();
        var session = new GatedFiniteTurnSession();
        MotionBricksNavigation? nav = null;
        void Configure(Node node)
        {
            if (node is MotionBricksNavigation n)
            {
                nav = n;
                n.SessionFactory = () => session;
            }
        }
        tree.NodeAdded += Configure;
        Node scene = GD.Load<PackedScene>("res://assets/testing/navigation/navigation_test.tscn").Instantiate();
        AlleyCat.Character.Character actor = scene.GetNode<AlleyCat.Character.Character>("NavigationTestNpc");
        root.AddChild(scene);
        tree.Root.AddChild(root);
        try
        {
            await TestUtils.WaitForPhysicsFramesAsync(tree, 40);
            Assert.NotNull(nav);
            nav.SetPhysicsProcess(false);
            Assert.Equal((int)NavigationDestinationResult.Accepted, nav.SelectDestination(new Transform3D(new Basis(Vector3.Up, 2), actor.GlobalPosition), []));
            nav.SetPhysicsProcess(false);
            nav._PhysicsProcess(1d / 60);
            using var first = JsonDocument.Parse(JsonSerializer.Serialize(nav.TerminalTurnSnapshot));
            long revision = first.RootElement.GetProperty("revision").GetInt64();
            for (int wait = 0; wait < 120 && Volatile.Read(ref session.Calls) == 0; wait++)
            {
                await TestUtils.WaitForPhysicsFramesAsync(tree, 1);
            }
            Assert.Equal(1, Volatile.Read(ref session.Calls));
            nav.ClearDestination();
            using var cancelled = JsonDocument.Parse(JsonSerializer.Serialize(nav.TerminalTurnSnapshot));
            Assert.Equal("interrupted", cancelled.RootElement.GetProperty("disposition").GetString());
            Assert.Equal(0, cancelled.RootElement.GetProperty("Served").GetInt32());
            Assert.Equal((int)NavigationDestinationResult.Accepted, nav.SelectDestination(new Transform3D(new Basis(Vector3.Up, -1), actor.GlobalPosition), []));
            nav.SetPhysicsProcess(false);
            nav._PhysicsProcess(1d / 60);
            using var replacement = JsonDocument.Parse(JsonSerializer.Serialize(nav.TerminalTurnSnapshot));
            Assert.True(replacement.RootElement.GetProperty("revision").GetInt64() > revision);
            session.Release.Set();
            for (int tick = 0; tick < 12; tick++)
            {
                await TestUtils.WaitForPhysicsFramesAsync(tree, 1);
                nav._PhysicsProcess(1d / 60);
            }
            using var current = JsonDocument.Parse(JsonSerializer.Serialize(nav.TerminalTurnSnapshot));
            Assert.Equal(0, current.RootElement.GetProperty("Served").GetInt32());
            Assert.NotEqual("failed", nav.Phase);
            Assert.True(nav.DiscardedResults >= 1);
            _ = Assert.Single(nav.TerminalOutcomes); // Only cancelled owner; no false endpoint service/completion.
        }
        finally
        {
            session.Release.Set();
            tree.NodeAdded -= Configure;
            Task? completion = nav?.WorkerCompletion;
            root.QueueFree();
            await TestUtils.WaitForPhysicsFramesAsync(tree, 2);
            if (completion is not null)
            {
                await completion.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
        Assert.True(session.Disposed);
    }
}
