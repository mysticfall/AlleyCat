using AlleyCat.Control;
using AlleyCat.IntegrationTests.Support;
using AlleyCat.Motion;
using AlleyCat.Navigation;
using AlleyCat.TestFramework;
using Godot;
using Xunit;

namespace AlleyCat.IntegrationTests.Motion;

public sealed partial class PlayerMotionBricksIntegrationTests
{
    /// <summary>Normal installers require no source flags; both controllers bind the template-selected project takes.</summary>
    [Headless]
    [Fact]
    public async Task ProjectSet_NormalCTRLAndNAVUseSharedTakesWithoutActivationFlags()
    {
        string[] flags = ["PLAYER_REVIEWED_ROLES", "PLAYER_METADATA_TURN_TRIAL", "PLAYER_REVIEWED_FORWARD",
            "PLAYER_VIRTUAL_TARGET", "PLAYER_CONTINUOUS_WALK", "PLAYER_STABLE_INPUT_CHAINING",
            "NAV_REVIEWED_ROLES", "NAV_REVIEWED_FACING", "NAV_SOURCE_RATE_CURVE"];
        string?[] previous = [.. flags.Select(System.Environment.GetEnvironmentVariable)];
        foreach (string flag in flags)
        {
            System.Environment.SetEnvironmentVariable(flag, null);
        }
        try
        {
            await using (ClosureFixture player = await ClosureFixture.CreateAsync(null, motion => motion.SessionFactory = () => new TargetEndpointSession(true)))
            {
                WalkingExperimentDriver driver = Assert.IsType<WalkingExperimentDriver>(player.Motion.ContinuousDriver);
                Assert.Null(driver.Completion);
                AlleyCat.Animations.AnimationEntry entry = ProjectLocomotionFixture.DefaultEntry();
                Assert.Equal(entry.Take(AlleyCat.Animations.AnimationBody.Female, "right_cross"), driver.ReviewedRoles.RoleSource("right_cross"));
                player.Motion.SetStick(false, new Vector2(-1, 0));
                Assert.Equal("left_turn", driver.MetadataTurn!.Reference.Role);
                Assert.Equal(2, driver.MetadataTurn.Reference.Feet.Count);
                Assert.Equal(0, driver.MetadataTurn.Cycle);
                player.Motion.ClearInput();
                Assert.Null(driver.MetadataTurn);
            }
            SceneTree tree = TestUtils.GetSceneTree();
            var root = new ProbeGame();
            Node scene = GD.Load<PackedScene>("res://assets/testing/navigation/navigation_test.tscn").Instantiate();
            MotionBricksNavigation? nav = null;
            void Configure(Node node)
            {
                if (node is MotionBricksNavigation n)
                {
                    nav = n;
                    n.SessionFactory = () => new TargetEndpointSession(true);
                }
            }
            tree.NodeAdded += Configure;
            root.AddChild(scene);
            tree.Root.AddChild(root);
            try
            {
                await TestUtils.WaitForPhysicsFramesAsync(tree, 40);
                Assert.NotNull(nav);
                Assert.Equal("", nav.Failure);
                var sampler = (LocomotionRoleSampler)typeof(MotionBricksNavigation).GetField("_reviewed",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(nav)!;
                Assert.Equal(ProjectLocomotionFixture.DefaultEntry().Take(AlleyCat.Animations.AnimationBody.Female, "left_turn"), sampler.RoleSource("left_turn"));
                Assert.Equal(ProjectLocomotionFixture.Sampler(ProjectLocomotionFixture.Calibration()).TurnReference("right_turn").Feet.Select(e => e.Frame),
                    sampler.TurnReference("right_turn").Feet.Select(e => e.Frame));
            }
            finally
            {
                tree.NodeAdded -= Configure;
                Task? completion = nav?.WorkerCompletion;
                root.QueueFree();
                await TestUtils.WaitForPhysicsFramesAsync(tree, 2);
                if (completion is not null)
                {
                    await completion.WaitAsync(TimeSpan.FromSeconds(30));
                }
            }
        }
        finally
        {
            for (int i = 0; i < flags.Length; i++)
            {
                System.Environment.SetEnvironmentVariable(flags[i], previous[i]);
            }
        }
    }

    /// <summary>
    /// The locomotion view binds every role of the selected variant to its own take and measurements: gait periods
    /// equal their looping takes, turn episodes keep their end pose, and only root placement differs from the take.
    /// </summary>
    [Headless]
    [Fact]
    public void ProjectSet_BindsEveryRoleToItsTakeAndMeasurements()
    {
        SomaMotionData data = ProjectLocomotionFixture.Calibration();
        foreach (AlleyCat.Animations.AnimationBody body in new[] { AlleyCat.Animations.AnimationBody.Female, AlleyCat.Animations.AnimationBody.Male })
        {
            LocomotionRoleSampler sampler = ProjectLocomotionFixture.Sampler(data, body);
            AlleyCat.Animations.AnimationEntry entry = ProjectLocomotionFixture.DefaultEntry();
            foreach (string role in AlleyCat.Animations.AnimationCategoryNames.LocomotionRoles)
            {
                SomaTake take = ProjectLocomotionFixture.Take(data, role, body);
                Assert.Equal(entry.Take(body, role), sampler.RoleSource(role));
                Assert.Equal(role, take.Role);
                bool turn = role.EndsWith("_turn", StringComparison.Ordinal);
                Assert.Equal(!turn, take.Loops);
                if (turn)
                {
                    TurnMeasurement record = take.TurnReference;
                    Assert.Equal(take.FrameCount - 1, sampler.TurnReference(role).Period);
                    Assert.Equal(record.SignedSpanRadians, sampler.TurnReference(role).SignedSpan);
                    Assert.Equal(role == "left_turn" ? 1 : -1, Math.Sign(record.SignedSpanRadians));
                }
                else
                {
                    Assert.Equal(take.GaitCycle.Period, take.FrameCount);
                }

                // Only root placement may differ from the unpositioned take, for every installed role.
                _ = sampler.SetIntent(role, 0);
                Transform3D[][] target = sampler.Targets(0, 0, Basis.Identity, Vector3.Zero);
                for (int frame = 0; frame < 4; frame++)
                {
                    Assert.Equal(take.Frame(frame)[1..].ToArray(), target[frame][1..]);
                }
            }

            _ = sampler.SetIntent("right_cross", 0);
            Assert.Equal((float)ProjectLocomotionFixture.Take(data, "right_cross", body).GaitCycle.Speed, sampler.ReferenceSpeed);
        }
    }
}
