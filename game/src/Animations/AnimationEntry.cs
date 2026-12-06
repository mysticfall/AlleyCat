namespace AlleyCat.Animations;

/// <summary>
/// One catalogue entry: a variant of an animation project, with its take Animation per role for each body type it
/// supports (ANIM-003 TR3, TR5).
/// </summary>
/// <param name="ID">Lowercase entry identifier, unique per category in a catalogue.</param>
/// <param name="Category">The entry category; identity is the pair (<see cref="Category" />, <see cref="ID" />).</param>
/// <param name="Tags">Non-empty lowercase tags for agents; never shown to observers.</param>
/// <param name="Description">External, visible account of the motion shown to observers.</param>
/// <param name="OwnerID">Identifier of the owning CORE-008 content.</param>
/// <param name="ProjectPath">Canonical <c>res://</c> path of the owning animation project's <c>.blend</c>.</param>
/// <param name="Takes">For each supported body type, the imported take Animation name of every role.</param>
public sealed record AnimationEntry(
    string ID,
    AnimationCategory Category,
    IReadOnlyList<string> Tags,
    string Description,
    string OwnerID,
    string ProjectPath,
    IReadOnlyDictionary<AnimationBody, IReadOnlyDictionary<string, string>> Takes)
{
    /// <summary>Whether the entry has a usable take for every role for a body type.</summary>
    public bool Supports(AnimationBody body) => Takes.ContainsKey(body);

    /// <summary>The imported take Animation name of a role for a body type.</summary>
    /// <exception cref="KeyNotFoundException">Thrown when the entry does not support the body or role.</exception>
    public string Take(AnimationBody body, string role) => Takes.TryGetValue(body, out IReadOnlyDictionary<string, string>? roles)
        && roles.TryGetValue(role, out string? take)
            ? take
            : throw new KeyNotFoundException($"{this} has no {body.ToName()} take for role '{role}'.");

    /// <summary>Human-readable identity used in diagnostics.</summary>
    public override string ToString() => $"{Category.ToName()}/{ID} (owner '{OwnerID}', project '{ProjectPath}')";
}
