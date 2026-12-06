using AlleyCat.Animations;
using AlleyCat.Core.Content;
using AlleyCat.IntegrationTests.Support;
using AlleyCat.Motion;
using AlleyCat.TestFramework;
using Godot;
using Microsoft.Extensions.Logging;
using Xunit;
using static AlleyCat.IntegrationTests.Animations.AnimationFixtureVariants;

namespace AlleyCat.IntegrationTests.Animations;

/// <summary>
/// Catalogue composition, views and defaults against the imported core project and the repository-owned fixture pack
/// project: explicit project selection and ownership, layering, defaults, body-type compatibility and view resolution.
/// </summary>
public sealed class AnimationCatalogueIntegrationTests
{
    /// <summary>The core project's entries resolve inside the base owner; installed pack entries are never discovered.</summary>
    [Fact]
    [Headless]
    public void BaseCatalogue_SelectsOnlyTheDeclaredProject()
    {
        var logger = new CapturingLogger();
        AnimationCatalogue catalogue = Catalogue(Add(CoreProject));
        try
        {
            catalogue.Build(AnimationBody.Female, true, ContentContext.Default, logger);
            Assert.Contains(catalogue.Entries, entry => (entry.Category, entry.ID) == (AnimationCategory.Idle, "default"));
            Assert.Contains(catalogue.Entries, entry => (entry.Category, entry.ID) == (AnimationCategory.Locomotion, "default"));
            Assert.All(catalogue.Entries, entry => Assert.Equal(("default", CoreProject), (entry.OwnerID, entry.ProjectPath)));
            Assert.Null(catalogue.Idle.Find("slump"));
            Assert.Null(catalogue.Locomotion.Find("stroll"));
        }
        finally
        {
            catalogue.Free();
        }
    }

    /// <summary>
    /// Filtered pack adds append in project order, replacement appends the pack entry in the replacing layer's order,
    /// remove keeps the others' order, and (category, id) rather than id alone is the key.
    /// </summary>
    [Fact]
    [Headless]
    public void Layers_ApplyOperationsInOrderAndKeepCategoryKeysDistinct()
    {
        var logger = new CapturingLogger();
        AnimationCatalogue catalogue = Catalogue(Add(CoreProject));
        try
        {
            catalogue.AddChild(Layer("Derived",
                Add(PackProject, "idle", "slump", PackDeclaration),
                Operation(AnimationVariantOperation.Action.Replace, "idle", "default", PackProject, PackDeclaration),
                Add(PackProject, "locomotion", declaration: PackDeclaration)));
            catalogue.AddChild(Layer("Later", Operation(AnimationVariantOperation.Action.Remove, "idle", "slump", declaration: PackDeclaration)));
            catalogue.Build(AnimationBody.Female, true, Pack, logger);

            Assert.Equal(["locomotion/default", "idle/default", "locomotion/stroll"],
                catalogue.Entries.Select(entry => $"{entry.Category.ToName()}/{entry.ID}"));
            AnimationEntry replacement = catalogue.Idle.Find("default")!;
            Assert.Equal((Pack.ContentID, PackProject), (replacement.OwnerID, replacement.ProjectPath));
            Assert.Equal(CoreProject, catalogue.Locomotion.Find("default")!.ProjectPath);
            SomaMotionData data = Calibration();
            Assert.Equal(replacement.Take(AnimationBody.Female, "loop"), catalogue.Idle.GetClip(data).Name);
            Assert.Equal("default/female", catalogue.Locomotion.CreateSampler(data).Identity);
            Assert.Equal("stroll/female", catalogue.Locomotion.CreateSampler(data, "stroll").Identity);
        }
        finally
        {
            catalogue.Free();
        }
    }

    /// <summary>Every conflict or ineligible reference fails construction with its declaration, publishing nothing.</summary>
    [Fact]
    [Headless]
    public void Layers_RejectConflictsAndIneligibleProjectsWithoutPublishing()
    {
        ContentContext missing = new("anim_missing_pack", "res://tests/animation/catalogue/missing_pack/");
        (ContentContext Active, AnimationVariantOperation[] Operations, string Expected)[] cases =
        [
            (Pack, [Add(PackProject, "idle", declaration: PackDeclaration)], "cannot add existing idle/default"),
            (Pack, [Operation(AnimationVariantOperation.Action.Remove, "idle", "default"), Add(CoreProject, "idle", "default")],
                "multiple operations on idle/default"),
            (Pack, [Operation(AnimationVariantOperation.Action.Remove, "idle", "missing")], "no inherited idle/missing"),
            (Pack, [Operation(AnimationVariantOperation.Action.Replace, "idle", "missing", PackProject)], "replacement project has no idle/missing"),
            (Pack, [Operation(AnimationVariantOperation.Action.Replace, "idle", "slump", PackProject)], "no inherited idle/slump"),
            (Pack, [Add(PackProject, "idle", "nothing")], "project has no entry matching idle/nothing"),
            (Pack, [Add(PackProject, "sitting")], "invalid category 'sitting'"),
            (Pack, [Add(PackProject, "idle", "Slump")], "invalid id 'Slump'"),
            (Pack, [Operation(AnimationVariantOperation.Action.Add, "idle", "slump")], "add requires a project"),
            (Pack, [Operation(AnimationVariantOperation.Action.Remove, "idle", "default", CoreProject)], "cannot name a project"),
            (ContentContext.Default, [Add(PackProject, "idle", "slump")], "is not an owner's project location"),
            (ContentContext.Default, [Add("res://content/fixture/animations/animations.blend")], "is not the project of active content 'default'"),
            (Pack, [Add("res://content/anim_fixture_pack/animations/animations.blend")], "is not the project of active content"),
            (Pack, [Add("res://assets/animations/other.blend")], "is not an owner's project location"),
            (Pack, [Add("res://assets/../assets/animations/animations.blend")], "canonical res:// file path"),
            (Pack, [Add("/assets/animations/animations.blend")], "canonical res:// file path"),
            (missing, [Add(missing.RootPath + "animations/animations.blend", declaration: missing.RootPath + "template.tscn")], "missing or not imported")
        ];
        foreach ((ContentContext active, AnimationVariantOperation[] operations, string expected) in cases)
        {
            AnimationCatalogue catalogue = Catalogue(Add(CoreProject));
            try
            {
                catalogue.AddChild(Layer("Derived", operations));
                InvalidOperationException error = Assert.Throws<InvalidOperationException>(
                    () => catalogue.Build(AnimationBody.Female, true, active, new CapturingLogger()));
                Assert.Contains(expected, error.Message, StringComparison.Ordinal);
                Assert.Contains("Derived[", error.Message, StringComparison.Ordinal);
                Assert.False(catalogue.IsBuilt);
            }
            finally
            {
                catalogue.Free();
            }
        }
    }

    /// <summary>
    /// Preference beats the template default, then the fallback; unknown preferences and a default whose entry was
    /// removed are ignored with a log message, and selecting an entry does not set a default.
    /// </summary>
    [Fact]
    [Headless]
    public void Views_ResolveDefaultsInOrder()
    {
        var logger = new CapturingLogger();
        AnimationCatalogue catalogue = Catalogue(Add(CoreProject),
            Add(PackProject, "locomotion", "stroll", PackDeclaration), Add(PackProject, "idle", "slump", PackDeclaration));
        catalogue.AddChild(Layer("Derived", Operation(AnimationVariantOperation.Action.Remove, "idle", "slump", declaration: PackDeclaration)));
        catalogue.DefaultLocomotion = "stroll";
        catalogue.DefaultIdle = "slump";
        try
        {
            catalogue.Build(AnimationBody.Female, true, Pack, logger);
            LocomotionAnimationView view = catalogue.Locomotion;
            Assert.Equal("stroll", view.Effective.ID);
            view.Preference = "default";
            Assert.Equal("default", view.Effective.ID);
            view.Preference = "sprint";
            Assert.Equal("stroll", view.Effective.ID);
            Assert.Contains(logger.Messages, message => message.Contains("agent preference 'sprint'", StringComparison.Ordinal));
            Assert.Equal(["stroll"], view.FindByTag("leisurely").Select(entry => entry.ID));

            Assert.Equal("default", catalogue.Idle.Effective.ID);
            Assert.Contains(logger.Messages, message => message.Contains("template default 'slump'", StringComparison.Ordinal));
        }
        finally
        {
            catalogue.Free();
        }
    }

    /// <summary>
    /// Takes follow the body type. Per-body entries resolve each body's own take, shared takes serve both, and
    /// an entry lacking a take for the character's body is excluded with one log message.
    /// </summary>
    [Fact]
    [Headless]
    public void BodyType_SelectsTakesAndExcludesUnsupportedEntries()
    {
        SomaMotionData data = Calibration();
        Dictionary<AnimationBody, (IdleAnimationView Idle, CapturingLogger Logger, AnimationCatalogue Catalogue)> built = [];
        foreach (AnimationBody body in new[] { AnimationBody.Female, AnimationBody.Male })
        {
            var logger = new CapturingLogger();
            AnimationCatalogue catalogue = Catalogue(Add(CoreProject),
                Add(PackProject, "idle", "slump", PackDeclaration), Add(PackProject, "idle", "brood", PackDeclaration));
            catalogue.Build(body, true, Pack, logger);
            built[body] = (catalogue.Idle, logger, catalogue);
        }

        try
        {
            (IdleAnimationView female, CapturingLogger femaleLog, _) = built[AnimationBody.Female];
            (IdleAnimationView male, CapturingLogger maleLog, _) = built[AnimationBody.Male];
            Assert.Equal(["default", "slump"], female.Entries.Select(entry => entry.ID));
            Assert.Equal(["default", "slump", "brood"], male.Entries.Select(entry => entry.ID));
            _ = Assert.Single(femaleLog.Messages, message => message.Contains("excluding idle/brood", StringComparison.Ordinal)
                && message.Contains("no female takes", StringComparison.Ordinal));
            Assert.DoesNotContain(maleLog.Messages, message => message.Contains("excluding", StringComparison.Ordinal));
            Assert.NotEqual(female.GetClip(data, "default").Name, male.GetClip(data, "default").Name);
            Assert.Equal(female.GetClip(data, "slump").Name, male.GetClip(data, "slump").Name);
            Assert.Equal(AnimationCategoryNames.IdleLoop, male.GetClip(data, "brood").Role);
        }
        finally
        {
            foreach ((_, _, AnimationCatalogue catalogue) in built.Values)
            {
                catalogue.Free();
            }
        }
    }

    /// <summary>A character without a SOMA body type or presentation rig has no compatible entry; views fail clearly.</summary>
    [Fact]
    [Headless]
    public void NoSomaPresentation_ExcludesEveryEntry()
    {
        foreach ((AnimationBody? body, bool presentable, string reason) in new (AnimationBody?, bool, string)[]
                 { (null, true, "no SOMA body type"), (AnimationBody.Female, false, "no SOMA presentation rig") })
        {
            var logger = new CapturingLogger();
            AnimationCatalogue catalogue = Catalogue(Add(CoreProject));
            try
            {
                catalogue.Build(body, presentable, ContentContext.Default, logger);
                Assert.Empty(catalogue.Idle.Entries);
                Assert.Empty(catalogue.Locomotion.Entries);
                Assert.Equal(catalogue.Entries.Count, logger.Messages.Count(message => message.Contains(reason, StringComparison.Ordinal)));
                _ = Assert.Throws<InvalidOperationException>(() => catalogue.Idle.Effective);
            }
            finally
            {
                catalogue.Free();
            }
        }
    }

    /// <summary>The locomotion view yields a complete locomotion set for each body: eight role takes and both turn references.</summary>
    [Fact]
    [Headless]
    public void LocomotionView_YieldsCompleteSetsForBothBodies()
    {
        SomaMotionData data = Calibration();
        foreach (AnimationBody body in new[] { AnimationBody.Female, AnimationBody.Male })
        {
            AnimationCatalogue catalogue = Catalogue(Add(CoreProject));
            try
            {
                catalogue.Build(body, true, ContentContext.Default, new CapturingLogger());
                LocomotionRoleSampler sampler = catalogue.Locomotion.CreateSampler(data);
                AnimationEntry entry = catalogue.Locomotion.Effective;
                foreach (string role in AnimationCategoryNames.LocomotionRoles)
                {
                    Assert.Equal(entry.Take(body, role), sampler.RoleSource(role));
                }

                Assert.True(sampler.TurnReferenceAngularVelocity(true) > 0);
                Assert.True(sampler.TurnReferenceAngularVelocity(false) < 0);
                Assert.True(sampler.ForwardReferenceSpeed > 0);
            }
            finally
            {
                catalogue.Free();
            }
        }
    }

    /// <summary>Templates select the core project with both defaults <c>default</c>; NPC and player roles inherit them.</summary>
    [Fact]
    [Headless]
    public void Templates_DeclareCatalogueDefaults()
    {
        string[] scenes =
        [
            "res://assets/characters/templates/reference_female/reference_female_npc.tscn",
            "res://assets/characters/templates/reference_male/reference_male_npc.tscn",
            "res://assets/characters/templates/reference_female/reference_female_player.tscn"
        ];
        foreach (string scene in scenes)
        {
            Node root = TestUtils.LoadPackedScene(scene).Instantiate();
            try
            {
                var catalogue = AnimationCatalogue.RequireFor(root);
                Assert.Equal(("default", "default"), (catalogue.DefaultIdle, catalogue.DefaultLocomotion));
                AnimationVariantLayer layer = Assert.Single(catalogue.GetChildren().OfType<AnimationVariantLayer>());
                AnimationVariantOperation operation = Assert.Single(layer.Operations);
                Assert.Equal((AnimationVariantOperation.Action.Add, CoreProject, "", ""),
                    (operation.Kind, operation.Project, operation.Category, operation.EntryID));
            }
            finally
            {
                root.Free();
            }
        }
    }

    private static SomaMotionData Calibration() => new(ProjectSettings.GlobalizePath("res://assets/animations/motionbricks/poses.json"));

    private static AnimationCatalogue Catalogue(params AnimationVariantOperation[] operations)
    {
        var catalogue = new AnimationCatalogue();
        catalogue.AddChild(Layer("Base", operations));
        return catalogue;
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages => _messages;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => _messages.Add(formatter(state, exception));
    }
}
