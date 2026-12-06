using AlleyCat.Core.Content;
using AlleyCat.Motion;
using Godot;

namespace AlleyCat.Animations;

/// <summary>
/// An imported animation project (ANIM-003 TR3): its variant entries, read from the metadata the import step
/// attaches, and its take Animations on the project's SOMA skeleton. Projects are immutable imported resources and
/// are loaded once per process.
/// </summary>
public sealed class AnimationProject
{
    private static readonly Dictionary<string, AnimationProject> _projects = new(StringComparer.Ordinal);
    private static readonly Lock _lock = new();

    private readonly Dictionary<string, Animation> _animations;
    private readonly Dictionary<string, SomaTake> _takes = new(StringComparer.Ordinal);
    private readonly SomaProjectSkeleton _skeleton;

    private AnimationProject(string path, ContentContext owner)
    {
        Path = path;
        Owner = owner;
        if (!ResourceLoader.Exists(path))
        {
            throw new InvalidOperationException($"Animation project '{path}' (owner '{owner.ContentID}') is missing or not imported.");
        }

        PackedScene scene = ResourceLoader.Load<PackedScene>(path)
            ?? throw new InvalidOperationException($"Animation project '{path}' (owner '{owner.ContentID}') is not an imported scene.");
        Node root = scene.Instantiate();
        try
        {
            if (root.HasMeta(AnimationProjectMetadata.ErrorMeta))
            {
                throw new InvalidOperationException(
                    $"Animation project '{path}' (owner '{owner.ContentID}') failed to import: {root.GetMeta(AnimationProjectMetadata.ErrorMeta).AsString()}");
            }

            if (!root.HasMeta(AnimationProjectMetadata.ProjectMeta))
            {
                throw new InvalidOperationException(
                    $"Animation project '{path}' (owner '{owner.ContentID}') has no '{AnimationProjectMetadata.ProjectMeta}' metadata; it was not imported as an animation project.");
            }

            Skeleton3D[] skeletons = [.. root.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>()];
            AnimationPlayer[] players = [.. root.FindChildren("*", nameof(AnimationPlayer), true, false).OfType<AnimationPlayer>()];
            if (skeletons.Length != 1 || players.Length != 1)
            {
                throw new InvalidOperationException(
                    $"Animation project '{path}' (owner '{owner.ContentID}') must hold one SOMA skeleton and one AnimationPlayer.");
            }

            _skeleton = new SomaProjectSkeleton(skeletons[0]);
            _animations = new Dictionary<string, Animation>(StringComparer.Ordinal);
            if (players[0].HasAnimationLibrary(""))
            {
                AnimationLibrary library = players[0].GetAnimationLibrary("");
                foreach (StringName name in library.GetAnimationList())
                {
                    _animations[name] = library.GetAnimation(name);
                }
            }

            object? meta;
            try
            {
                meta = PlainVariant.From(root.GetMeta(AnimationProjectMetadata.ProjectMeta));
            }
            catch (InvalidDataException error)
            {
                throw new InvalidOperationException($"Animation project '{path}' (owner '{owner.ContentID}') has malformed metadata: {error.Message}", error);
            }

            Entries = AnimationProjectMetadata.Parse(meta, path, owner.ContentID, _animations.ContainsKey);
        }
        finally
        {
            root.Free();
        }
    }

    /// <summary>Canonical <c>res://</c> path of the project's <c>.blend</c>.</summary>
    public string Path
    {
        get;
    }

    /// <summary>The owning content.</summary>
    public ContentContext Owner
    {
        get;
    }

    /// <summary>The project's variants as catalogue entries, in project order.</summary>
    public IReadOnlyList<AnimationEntry> Entries
    {
        get;
    }

    /// <summary>
    /// Loads a project reference after checking its owner is eligible (ANIM-003 variant format, Path Resolution).
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the reference is ineligible, missing or malformed.</exception>
    public static AnimationProject Load(string path, ContentContext active)
    {
        ContentContext owner = AnimationProjectPaths.RequireProjectOwner(path, active);
        lock (_lock)
        {
            if (!_projects.TryGetValue(path, out AnimationProject? project))
            {
                project = new AnimationProject(path, owner);
                _projects.Add(path, project);
            }

            return project;
        }
    }

    /// <summary>Loads the project that owns an entry; the entry's owner was checked when it was selected.</summary>
    public static AnimationProject Of(AnimationEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_lock)
        {
            return _projects.TryGetValue(entry.ProjectPath, out AnimationProject? project)
                ? project
                : throw new InvalidOperationException($"{entry} was not selected from a loaded project.");
        }
    }

    /// <summary>A take Animation by its imported name.</summary>
    /// <exception cref="KeyNotFoundException">Thrown when the project has no such Animation.</exception>
    public Animation Animation(string name)
        => _animations.TryGetValue(name, out Animation? animation)
            ? animation
            : throw new KeyNotFoundException($"Animation project '{Path}' has no take Animation '{name}'.");

    /// <summary>A take sampled onto canonical SOMA poses; sampled once per process.</summary>
    /// <exception cref="InvalidDataException">Thrown when the take does not match the SOMA layout or rate.</exception>
    public SomaTake Take(string name, SomaMotionData calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        lock (_takes)
        {
            if (!_takes.TryGetValue(name, out SomaTake? take))
            {
                take = new SomaTake(name, Animation(name), _skeleton, calibration);
                _takes.Add(name, take);
            }

            return take;
        }
    }
}
