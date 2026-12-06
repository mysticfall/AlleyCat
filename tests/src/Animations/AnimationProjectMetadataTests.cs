using AlleyCat.Animations;
using Xunit;

namespace AlleyCat.Tests.Animations;

/// <summary>
/// ANIM-003 variant format validator item 2: entries come from the imported project's attached metadata, keyed by
/// (category, id), with a take per role for each supported body; malformed metadata is rejected with a diagnostic.
/// </summary>
public sealed class AnimationProjectMetadataTests
{
    private const string Project = "res://assets/animations/animations.blend";

    /// <summary>Entries keep project order, carry per-body takes and may reuse an id across categories.</summary>
    [Fact]
    public void Parse_ReadsEntriesInProjectOrderWithPerBodyTakes()
    {
        IReadOnlyList<AnimationEntry> entries = AnimationProjectMetadata.Parse(
            Meta(Idle("default", ["female", "male"], body => $"take_idle_{body}"), Gait("default", ["female"]), Idle("slump", ["male"], _ => "take_slump")),
            Project, "default", _ => true);

        Assert.Equal(["idle/default", "locomotion/default", "idle/slump"], entries.Select(entry => $"{entry.Category.ToName()}/{entry.ID}"));
        AnimationEntry idle = entries[0];
        Assert.Equal(("take_idle_female", "take_idle_male"), (idle.Take(AnimationBody.Female, "loop"), idle.Take(AnimationBody.Male, "loop")));
        Assert.Equal((Project, "default"), (idle.ProjectPath, idle.OwnerID));
        Assert.True(entries[1].Supports(AnimationBody.Female));
        Assert.False(entries[1].Supports(AnimationBody.Male));
        Assert.Equal("take_gait_right_turn", entries[1].Take(AnimationBody.Female, "right_turn"));
        _ = Assert.Throws<KeyNotFoundException>(() => entries[1].Take(AnimationBody.Male, "forward"));
    }

    /// <summary>Each malformed field fails with a diagnostic naming the project and field.</summary>
    [Theory]
    [InlineData("category", "sitting", "category")]
    [InlineData("id", "Default", "id")]
    [InlineData("tags", "empty", "tags")]
    [InlineData("tags", "Calm", "tags")]
    [InlineData("description", " ", "description")]
    [InlineData("bodies", "none", "bodies")]
    [InlineData("bodies", "both", "bodies")]
    [InlineData("unknown", "x", "unknown")]
    public void Parse_RejectsMalformedVariantFields(string field, string value, string diagnostic)
    {
        Dictionary<string, object?> variant = Idle("default", ["female"], _ => "take");
        variant[field] = field switch
        {
            "tags" => value == "empty" ? List() : List(value),
            "bodies" => value == "none" ? List() : List(value),
            _ => value
        };

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => AnimationProjectMetadata.Parse(Meta(variant), Project, "default", _ => true));
        Assert.Contains(Project, error.Message, StringComparison.Ordinal);
        Assert.Contains(diagnostic, error.Message, StringComparison.Ordinal);
    }

    /// <summary>Repeated keys, incomplete roles and missing take Animations are rejected.</summary>
    [Fact]
    public void Parse_RejectsDuplicateKeysIncompleteRolesAndMissingAnimations()
    {
        _ = Assert.Throws<InvalidOperationException>(() => AnimationProjectMetadata.Parse(
            Meta(Idle("default", ["female"], _ => "a"), Idle("default", ["male"], _ => "b")), Project, "default", _ => true));
        Dictionary<string, object?> gait = Gait("default", ["female"]);
        Dictionary<string, object?> roles = new((IReadOnlyDictionary<string, object?>)gait["roles"]!);
        _ = roles.Remove("left_turn");
        gait["roles"] = roles.AsReadOnly();
        _ = Assert.Throws<InvalidOperationException>(() => AnimationProjectMetadata.Parse(Meta(gait), Project, "default", _ => true));
        _ = Assert.Throws<InvalidOperationException>(() => AnimationProjectMetadata.Parse(
            Meta(Idle("default", ["female", "male"], body => body == "male" ? "missing" : "take")), Project, "default", name => name != "missing"));
        _ = Assert.Throws<InvalidOperationException>(() => AnimationProjectMetadata.Parse(null, Project, "default", _ => true));
    }

    private static IReadOnlyDictionary<string, object?> Meta(params Dictionary<string, object?>[] variants)
        => new Dictionary<string, object?>
        {
            ["owner"] = "the core game",
            ["variants"] = variants.Select(variant => (object?)variant.AsReadOnly()).ToList().AsReadOnly()
        }.AsReadOnly();

    private static Dictionary<string, object?> Idle(string id, string[] bodies, Func<string, string> take)
        => Variant("idle", id, bodies, AnimationCategory.Idle.Roles(), (_, body) => take(body));

    private static Dictionary<string, object?> Gait(string id, string[] bodies)
        => Variant("locomotion", id, bodies, AnimationCategory.Locomotion.Roles(), (role, _) => $"take_gait_{role}");

    private static Dictionary<string, object?> Variant(string category, string id, string[] bodies, IReadOnlyList<string> roles,
        Func<string, string, string> take)
        => new()
        {
            ["category"] = category,
            ["id"] = id,
            ["tags"] = List("calm"),
            ["description"] = "stands calmly",
            ["bodies"] = List(bodies),
            ["roles"] = roles.ToDictionary(role => role, role => (object?)bodies.ToDictionary(body => body, body => (object?)take(role, body)).AsReadOnly())
                .AsReadOnly()
        };

    private static IReadOnlyList<object?> List(params string[] values) => values.Cast<object?>().ToList().AsReadOnly();
}
