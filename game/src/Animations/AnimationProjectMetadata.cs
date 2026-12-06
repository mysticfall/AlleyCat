using System.Text.RegularExpressions;

namespace AlleyCat.Animations;

/// <summary>
/// Reads the variant metadata the project import step attaches to an imported animation project (ANIM-003 variant
/// format, validator item 2). Input is the plain object graph of the <c>animation_project</c> metadata: dictionaries
/// keyed by field name, lists and strings. Malformed metadata is rejected with a diagnostic naming the field.
/// </summary>
public static partial class AnimationProjectMetadata
{
    /// <summary>Root metadata key holding the project's variants.</summary>
    public const string ProjectMeta = "animation_project";

    /// <summary>Root metadata key holding the import diagnostic of a malformed manifest.</summary>
    public const string ErrorMeta = "animation_project_error";

    [GeneratedRegex(@"\A[a-z][a-z0-9_]*\z")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\A[a-z][a-z0-9_-]*\z")]
    private static partial Regex TagPattern();

    /// <summary>Whether a value is a lowercase variant identifier.</summary>
    public static bool IsIdentifier(string? id) => id is not null && IdentifierPattern().IsMatch(id);

    /// <summary>Parses the project's variants into catalogue entries in project order.</summary>
    /// <param name="meta">The <c>animation_project</c> metadata.</param>
    /// <param name="projectPath">Canonical project path, for diagnostics and entry ownership.</param>
    /// <param name="ownerID">Identifier of the owning content.</param>
    /// <param name="hasAnimation">Whether the imported project holds an Animation with the given name.</param>
    /// <exception cref="InvalidOperationException">Thrown when the metadata is malformed.</exception>
    public static IReadOnlyList<AnimationEntry> Parse(object? meta, string projectPath, string ownerID, Func<string, bool> hasAnimation)
    {
        ArgumentNullException.ThrowIfNull(hasAnimation);
        if (meta is not IReadOnlyDictionary<string, object?> root || root.GetValueOrDefault("variants") is not IReadOnlyList<object?> variants)
        {
            throw Invalid("variants", "must be a list in an object");
        }

        List<AnimationEntry> entries = [];
        HashSet<(AnimationCategory, string)> keys = [];
        for (int index = 0; index < variants.Count; index++)
        {
            string path = $"variants[{index}]";
            if (variants[index] is not IReadOnlyDictionary<string, object?> variant)
            {
                throw Invalid(path, "must be an object");
            }

            foreach (string field in variant.Keys)
            {
                if (field is not ("category" or "id" or "tags" or "description" or "bodies" or "roles"))
                {
                    throw Invalid($"{path}.{field}", "is not a known field");
                }
            }

            if (!AnimationCategoryNames.TryParse(variant.GetValueOrDefault("category") as string, out AnimationCategory category))
            {
                throw Invalid($"{path}.category", "must be idle or locomotion");
            }

            string? id = variant.GetValueOrDefault("id") as string;
            if (!IsIdentifier(id))
            {
                throw Invalid($"{path}.id", "must be a lowercase identifier");
            }

            path = $"{category.ToName()}/{id}";
            if (!keys.Add((category, id!)))
            {
                throw Invalid(path, "repeats a category/id key");
            }

            List<string> tags = [.. Strings(variant.GetValueOrDefault("tags"), $"{path}.tags")];
            if (tags.Count == 0 || tags.Any(tag => !TagPattern().IsMatch(tag)))
            {
                throw Invalid($"{path}.tags", "must be a non-empty list of lowercase words");
            }

            if (variant.GetValueOrDefault("description") is not string description || string.IsNullOrWhiteSpace(description))
            {
                throw Invalid($"{path}.description", "must be non-empty text");
            }

            List<AnimationBody> bodies = [];
            foreach (string name in Strings(variant.GetValueOrDefault("bodies"), $"{path}.bodies"))
            {
                if (!AnimationBodyNames.TryParse(name, out AnimationBody body) || name != body.ToName() || bodies.Contains(body))
                {
                    throw Invalid($"{path}.bodies", $"'{name}' is not a distinct body type");
                }

                bodies.Add(body);
            }

            if (bodies.Count == 0)
            {
                throw Invalid($"{path}.bodies", "must name at least one body type");
            }

            if (variant.GetValueOrDefault("roles") is not IReadOnlyDictionary<string, object?> roles
                || !roles.Keys.Order(StringComparer.Ordinal).SequenceEqual(category.Roles().Order(StringComparer.Ordinal)))
            {
                throw Invalid($"{path}.roles", $"must map exactly the roles of {category.ToName()}: {string.Join(", ", category.Roles())}");
            }

            var takes = bodies.ToDictionary(body => body, _ => new Dictionary<string, string>());
            foreach (string role in category.Roles())
            {
                if (roles[role] is not IReadOnlyDictionary<string, object?> map
                    || !map.Keys.Order(StringComparer.Ordinal).SequenceEqual(bodies.Select(body => body.ToName()).Order(StringComparer.Ordinal)))
                {
                    throw Invalid($"{path}.roles.{role}", "must map exactly the supported bodies to takes");
                }

                foreach (AnimationBody body in bodies)
                {
                    if (map[body.ToName()] is not string take || take.Length == 0 || !hasAnimation(take))
                    {
                        throw Invalid($"{path}.roles.{role}.{body.ToName()}", "must name an imported take Animation");
                    }

                    takes[body][role] = take;
                }
            }

            entries.Add(new AnimationEntry(id!, category, tags.AsReadOnly(), description, ownerID, projectPath,
                takes.ToDictionary(pair => pair.Key, pair => (IReadOnlyDictionary<string, string>)pair.Value.AsReadOnly()).AsReadOnly()));
        }

        return entries.AsReadOnly();

        InvalidOperationException Invalid(string field, string reason)
        {
            return new($"Animation project '{projectPath}' (owner '{ownerID}') has malformed metadata: '{field}' {reason}.");
        }
    }

    private static IEnumerable<string> Strings(object? value, string field)
    {
        if (value is not IReadOnlyList<object?> list)
        {
            throw new InvalidOperationException($"Animation project metadata '{field}' must be a list of text.");
        }

        foreach (object? item in list)
        {
            yield return item as string ?? throw new InvalidOperationException($"Animation project metadata '{field}' must be a list of text.");
        }
    }
}
