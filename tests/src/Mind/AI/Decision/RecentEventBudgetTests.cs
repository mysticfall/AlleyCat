using AlleyCat.Mind.AI.Decision;
using Xunit;

namespace AlleyCat.Tests.Mind.AI.Decision;

/// <summary>The recent-events character budget in scene decision prompts is a hard cap.</summary>
public sealed class RecentEventBudgetTests
{
    /// <summary>Lines within the budget pass through untouched.</summary>
    [Fact]
    public void UnderBudgetLinesAreUnchanged()
    {
        List<string> lines = SubjectSceneDecisions.BoundRecentEventLines("first\nsecond\nthird", 20);

        Assert.Equal(["first", "second", "third"], lines);
    }

    /// <summary>Whole oldest lines are dropped before any line is shortened.</summary>
    [Fact]
    public void OldestWholeLinesAreDroppedFirst()
    {
        List<string> lines = SubjectSceneDecisions.BoundRecentEventLines("aaaaa\nbbbbb\nccccc", 10);

        Assert.Equal(["bbbbb", "ccccc"], lines);
    }

    /// <summary>A single line over the budget is cut at a word boundary and marked with an ellipsis.</summary>
    [Fact]
    public void SingleOverlongLineIsCutAtLastSpaceWithEllipsis()
    {
        string line = string.Join(' ', Enumerable.Repeat("word", 600));

        List<string> lines = SubjectSceneDecisions.BoundRecentEventLines($"older line\n{line}", 2000);

        string bounded = Assert.Single(lines);
        Assert.EndsWith("word…", bounded, StringComparison.Ordinal);
        Assert.True(bounded.Length <= 2001, $"Length {bounded.Length} exceeds the budget plus the ellipsis.");
        Assert.StartsWith(bounded[..^1], line, StringComparison.Ordinal);
    }

    /// <summary>A single over-budget line without spaces is cut exactly at the budget.</summary>
    [Fact]
    public void SingleOverlongLineWithoutSpacesIsHardCutAtBudget()
    {
        List<string> lines = SubjectSceneDecisions.BoundRecentEventLines(new string('x', 30), 10);

        Assert.Equal([$"{new string('x', 10)}…"], lines);
    }
}
