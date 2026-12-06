using AlleyCat.Animations;
using AlleyCat.Core.Content;
using AlleyCat.TestFramework;
using Godot;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AlleyCat.IntegrationTests.Animations.AnimationFixtureVariants;

namespace AlleyCat.IntegrationTests.Animations;

/// <summary>
/// ANIM-003 VAR-AC-001: the shared validator accepts shipped and fixture projects and composed templates, and each
/// rejection class fails with a diagnostic naming the project or template.
/// </summary>
public sealed class AnimationVariantValidationIntegrationTests
{
    private const string Invalid = "res://tests/animation/catalogue/fixture/invalid/";
    private const string Female = "res://assets/characters/templates/reference_female/reference_female_npc.tscn";
    private const string Male = "res://assets/characters/templates/reference_male/reference_male_npc.tscn";

    /// <summary>The core project validates with every take sampled and both bodies' locomotion sets bound.</summary>
    [Fact]
    [Headless]
    public void Validator_AcceptsTheCoreProject()
    {
        (AnimationVariantValidationReport? report, string? usage) = AnimationVariantValidationCommand.Execute([$"--project={CoreProject}"]);
        Assert.Null(usage);
        Assert.NotNull(report);
        Assert.True(report.IsValid, string.Join(System.Environment.NewLine, report.Errors));
        Assert.Contains(report.Findings, line => line.StartsWith("idle/default (owner 'default'", StringComparison.Ordinal)
            && line.EndsWith("supports female, male.", StringComparison.Ordinal));
        Assert.Contains(report.Findings, line => line.StartsWith("locomotion/default (owner 'default'", StringComparison.Ordinal)
            && line.EndsWith("supports female, male.", StringComparison.Ordinal));
    }

    /// <summary>The fixture pack project loads as its own owner when active and is rejected when it is not.</summary>
    [Fact]
    [Headless]
    public void FixturePackProject_IsEligibleOnlyWhenActive()
    {
        var project = AnimationProject.Load(PackProject, Pack);
        Assert.Equal(["idle/slump", "idle/default", "idle/brood", "locomotion/stroll"],
            project.Entries.Select(entry => $"{entry.Category.ToName()}/{entry.ID}"));
        Assert.All(project.Entries, entry => Assert.Equal(Pack.ContentID, entry.OwnerID));
        Assert.Equal([AnimationBody.Male], project.Entries.Single(entry => entry.ID == "brood").Takes.Keys);

        (AnimationVariantValidationReport? report, string? usage) = AnimationVariantValidationCommand.Execute([$"--project={PackProject}"]);
        Assert.Null(usage);
        Assert.NotNull(report);
        Assert.False(report.IsValid);
        string error = Assert.Single(report.Errors);
        Assert.Contains(PackProject, error, StringComparison.Ordinal);
        Assert.Contains("owner's project location", error, StringComparison.Ordinal);
    }

    /// <summary>Remove then add in two nodes of one authored template cannot implement an implicit replacement.</summary>
    [Fact]
    [Headless]
    public void Template_RejectsSameSceneSplitReplacementWithoutPublishing()
    {
        const string path = Invalid + "split_replacement.tscn";
        PackedScene template = ResourceLoader.Load<PackedScene>(path);
        Node root = template.Instantiate();
        try
        {
            var catalogue = AnimationCatalogue.RequireFor(root);
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                catalogue.Build(AnimationBody.Female, true, ContentContext.Default, NullLogger.Instance, template));
            Assert.False(catalogue.IsBuilt);
            Assert.Contains(path, error.Message, StringComparison.Ordinal);
            Assert.Contains("multiple layers", error.Message, StringComparison.Ordinal);
            Assert.Contains("AnimationCatalogue/Removal", error.Message, StringComparison.Ordinal);
            Assert.Contains("AnimationCatalogue/Addition", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            root.Free();
        }

        (AnimationVariantValidationReport? report, string? usage) = AnimationVariantValidationCommand.Execute([$"--template={path}"]);
        Assert.Null(usage);
        Assert.NotNull(report);
        Assert.False(report.IsValid);
        Assert.Empty(report.Findings);
        Assert.Contains("multiple layers", Assert.Single(report.Errors), StringComparison.Ordinal);
    }

    /// <summary>Unknown arguments and missing inputs are usage errors, not validation results.</summary>
    [Fact]
    [Headless]
    public void Validator_RejectsBadArguments()
    {
        Assert.Null(AnimationVariantValidationCommand.Execute([]).Report);
        Assert.Null(AnimationVariantValidationCommand.Execute(["--variant=res://x.json"]).Report);
        Assert.Null(AnimationVariantValidationCommand.Execute(["--project="]).Report);
    }

    /// <summary>
    /// Composed templates report bindings, invalid defaults and incompatibility separately; only malformed content
    /// and invalid operations make the report invalid.
    /// </summary>
    [Fact]
    [Headless]
    public void Validator_ReportsCompositionAndCompatibility()
    {
        const string incompatible = Invalid + "incompatible_template.tscn";
        (AnimationVariantValidationReport? report, string? usage) = AnimationVariantValidationCommand.Execute(
            [$"--template={Female}", $"--template={Male}", $"--template={incompatible}"]);
        Assert.Null(usage);
        Assert.NotNull(report);
        Assert.True(report.IsValid, string.Join(System.Environment.NewLine, report.Errors));
        Assert.Equal(2, report.IncompatibleEntries.Count);
        Assert.All(report.IncompatibleEntries, line => Assert.Contains(incompatible, line, StringComparison.Ordinal));
        Assert.Contains("idle/missing", Assert.Single(report.InvalidDefaults), StringComparison.Ordinal);
        foreach ((string template, string body) in new[] { (Female, "female"), (Male, "male") })
        {
            Assert.Contains(report.Findings, line => line.StartsWith($"Template '{template}': idle/default (owner 'default'", StringComparison.Ordinal)
                && line.EndsWith($"binds its {body} takes.", StringComparison.Ordinal));
            Assert.Contains(report.Findings, line => line.StartsWith($"Template '{template}': locomotion/default (owner 'default'", StringComparison.Ordinal)
                && line.EndsWith($"binds its {body} takes.", StringComparison.Ordinal));
        }
    }
}
