using AlleyCat.Character;
using AlleyCat.Core;
using AlleyCat.Scene;
using AlleyCat.Vision;
using Godot;
using Xunit;

namespace AlleyCat.Tests.SceneSystem;

/// <summary>
/// Unit coverage for scene identity registration boundaries.
/// </summary>
public sealed class SceneContextTests
{
    /// <summary>No NFC merging, while exact duplicate registration still fails.</summary>
    [Fact]
    public void Constructor_UnicodeIdentitiesRemainOrdinallyDistinctAndExactDuplicatesFail()
    {
        var composed = new FakeCharacter("é");
        var decomposed = new FakeCharacter("e\u0301");
        var duplicate = new FakeCharacter("é");
        var context = new SceneContext([composed, decomposed]);
        Assert.Same(composed, context.Resolve("char:é"));
        Assert.Same(decomposed, context.Resolve("char:e\u0301"));
        ArgumentException error = Assert.Throws<ArgumentException>(() => new SceneContext([composed, duplicate]));
        Assert.Contains("duplicate exact character identity", error.Message);
    }

    /// <summary>Valid lower snake_case character IDs are registered with their canonical FullId.</summary>
    [Fact]
    public void Constructor_AcceptsCharacterLowerSnakeCaseIdAndExposesFullId()
    {
        var character = new FakeCharacter("ally");

        SceneContext context = new([character]);

        Assert.Same(character, Assert.Single(context.Characters));
        Assert.Equal("char:ally", character.FullId);
    }

    /// <summary>Invalid character IDs are rejected before scene exposure.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("Ally")]
    [InlineData("ally-name")]
    public void Constructor_RejectsInvalidCharacterId(string id)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new SceneContext([new FakeCharacter(id)]));

        Assert.Contains("invalid identity", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Unicode letter", exception.Message);
    }

    /// <summary>Invalid character types are rejected before scene exposure.</summary>
    [Fact]
    public void Constructor_RejectsInvalidCharacterType()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new SceneContext([new FakeCharacter("ally", "Character")]));

        Assert.Contains("invalid identity", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Type", exception.Message);
    }

    /// <summary>Custom character implementations cannot register a canonical-looking but inconsistent FullId.</summary>
    [Fact]
    public void Constructor_RejectsCanonicalLookingFullIdThatDoesNotMatchTypeAndId()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new SceneContext([new FakeCharacter("ally", fullIdOverride: "char:other_character")]));

        Assert.Contains("invalid identity", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("exactly match", exception.Message);
        _ = Assert.IsType<ArgumentException>(exception.InnerException);
    }

    /// <summary>Exact duplicate character identities remain invalid.</summary>
    [Fact]
    public void Constructor_RetainsDuplicateIdentityValidation()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new SceneContext([new FakeCharacter("ally"), new FakeCharacter("ally")]));

        Assert.Contains("duplicate", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("char:ally", exception.Message);
    }

    /// <summary>Canonical character FullIds resolve to their live snapshot members using ordinal matching.</summary>
    [Fact]
    public void FindAndResolve_WhenCanonicalCharacterFullIdMatches_ReturnLiveCharacter()
    {
        var character = new FakeCharacter("ally");
        SceneContext context = new([character]);

        Assert.Same(character, context.Find("char:ally"));
        Assert.Same(character, context.Resolve("char:ally"));
        Assert.Null(context.Find("char:other_ally"));
    }

    /// <summary>
    /// Snapshots whose members are all non-node characters construct successfully but fail player access clearly.
    /// </summary>
    /// <remarks>
    /// Non-node <see cref="ICharacter"/> implementations never resolve as the player; node-group resolution and
    /// multiple-player authoring failures are covered by the Godot-running scene context integration tests.
    /// </remarks>
    [Fact]
    public void Player_WhenNoNodeCharacterIsInThePlayerGroup_ThrowsOnAccess()
    {
        SceneContext context = new([new FakeCharacter("ally"), new FakeCharacter("friend")]);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => context.Player);

        Assert.Contains("no player", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lookup membership is fixed while a member's identity remains live.</summary>
    [Fact]
    public void Find_PreservesSnapshotMembershipWithLiveIdentity()
    {
        var character = new FakeCharacter("ally");
        SceneContext context = new([character]);

        character.Id = "renamed_ally";

        Assert.Null(context.Find("char:ally"));
        Assert.Same(character, context.Find("char:renamed_ally"));
    }

    /// <summary>Unmapped and absent canonical types are not scene members.</summary>
    [Fact]
    public void FindAndResolve_WhenIdentityIsAbsentOrTypeIsUnmapped_ReturnsNullOrThrows()
    {
        SceneContext context = new([new FakeCharacter("ally")]);

        Assert.Null(context.Find("char:missing"));
        Assert.Null(context.Find("loc:interrogation_room"));
        _ = Assert.Throws<InvalidOperationException>(() => context.Resolve("char:missing"));
        _ = Assert.Throws<InvalidOperationException>(() => context.Resolve("loc:interrogation_room"));
    }

    /// <summary>Lookup only accepts canonical FullId input.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("ally")]
    [InlineData("char:Ally")]
    public void FindAndResolve_WhenFullIdIsNotCanonical_ThrowsArgumentException(string fullId)
    {
        SceneContext context = new([new FakeCharacter("ally")]);

        _ = Assert.Throws<ArgumentException>(() => context.Find(fullId));
        _ = Assert.Throws<ArgumentException>(() => context.Resolve(fullId));
    }

    private sealed class FakeCharacter(string id, string type = "char", string? fullIdOverride = null) : ICharacter
    {
        public string Id { get; set; } = id;

        string IIdentifiable.Type => type;

        public string FullId => fullIdOverride ?? $"{type}:{Id}";

        public IReadOnlyList<IComponent> Components { get; } = [];

        public IReadOnlyList<VisualCue> VisualCues { get; } = [];

        public Transform3D GlobalTransform { get; set; } = Transform3D.Identity;
    }
}
