using AlleyCat.Core.Content;
using Godot;

namespace AlleyCat.Animations;

/// <summary>
/// Path resolution and ownership of animation projects and template declarations (ANIM-003 variant format, Path
/// Resolution). An owner has at most one project at a fixed location; ownership is resolved from the physical path,
/// not only its text prefix.
/// </summary>
internal static class AnimationProjectPaths
{
    /// <summary>The core game's animation project.</summary>
    public const string CoreProject = "res://assets/animations/animations.blend";

    /// <summary>A content owner's project location relative to its content root.</summary>
    public const string PackProject = "animations/animations.blend";

    /// <summary>The project location of an owner.</summary>
    public static string ProjectOf(ContentContext owner)
        => owner == ContentContext.Default ? CoreProject : owner.RootPath + PackProject;

    /// <summary>
    /// Resolves the owner of a project reference: the core project belongs to base content and the active pack's
    /// project to that pack. Any other path, including an inactive pack's project, is rejected.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the path is not an eligible owner's project.</exception>
    public static ContentContext RequireProjectOwner(string path, ContentContext active)
    {
        RequireCanonical(path, "Animation project reference");
        ContentContext owner = path == CoreProject
            ? ContentContext.Default
            : active != ContentContext.Default && path == ProjectOf(active)
                ? active
                : throw new InvalidOperationException(IsInside(path, ContentPaths.ContentRoot) || (active != ContentContext.Default && IsInside(path, active.RootPath))
                ? $"Animation project '{path}' is not the project of active content '{active.ContentID}' ({ProjectOf(active)})."
                : $"Animation project '{path}' is not an owner's project location; use '{CoreProject}' or '<pack root>/{PackProject}'.");

        RequirePhysicalOwner(ProjectSettings.GlobalizePath(path), owner, active);
        return owner;
    }

    /// <summary>
    /// Resolves the owner of a template declaration file: base content, or the active pack when the file lies under
    /// its root.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the file is not owned by eligible content.</exception>
    public static ContentContext RequireFileOwner(string path, ContentContext active)
    {
        RequireCanonical(path, "Animation variant declaration");
        ContentContext owner = ContentContext.Default;
        if (active != ContentContext.Default && IsInside(path, active.RootPath))
        {
            owner = active;
        }
        else if (IsInside(path, ContentPaths.ContentRoot))
        {
            throw new InvalidOperationException($"Animation variant declaration '{path}' is not owned by active content '{active.ContentID}'.");
        }

        RequirePhysicalOwner(ProjectSettings.GlobalizePath(path), owner, active);
        return owner;
    }

    /// <summary>Checks a template and its inherited scenes against the eligible owners.</summary>
    public static void RequireTemplateOwners(PackedScene template, ContentContext active)
    {
        _ = RequireFileOwner(template.ResourcePath, active);
        for (SceneState? state = template.GetState().GetBaseSceneState(); state is not null; state = state.GetBaseSceneState())
        {
            string inheritedPath = state.GetPath();
            if (inheritedPath.Length != 0)
            {
                _ = RequireFileOwner(inheritedPath, active);
            }
        }
    }

    private static void RequireCanonical(string path, string subject)
    {
        if (!path.StartsWith("res://", StringComparison.Ordinal) || !IsRelativeFile(path[6..]))
        {
            throw new InvalidOperationException($"{subject} requires a canonical res:// file path: '{path}'.");
        }
    }

    private static bool IsInside(string path, string root) => root.Length > 0 && path.StartsWith(root, StringComparison.Ordinal);

    private static void RequirePhysicalOwner(string path, ContentContext owner, ContentContext active)
    {
        string target = ResolvePhysicalPath(path);
        string root = ResolvePhysicalPath(ProjectSettings.GlobalizePath(owner.RootPath));
        bool outside = !IsWithin(root, target);
        if (owner == ContentContext.Default)
        {
            outside |= IsWithin(ResolvePhysicalPath(ProjectSettings.GlobalizePath(ContentPaths.ContentRoot)), target);
            if (active != ContentContext.Default)
            {
                outside |= IsWithin(ResolvePhysicalPath(ProjectSettings.GlobalizePath(active.RootPath)), target);
            }
        }

        if (outside)
        {
            throw new InvalidOperationException($"Animation file '{path}' resolves outside owner '{owner.ContentID}' ({owner.RootPath}).");
        }
    }

    private static bool IsWithin(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string ResolvePhysicalPath(string path, int remainingLinks = 40)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetPathRoot(full)!;
        string current = root;
        foreach (string segment in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
            if (info.LinkTarget is not null && info.ResolveLinkTarget(returnFinalTarget: false) is { } link)
            {
                current = remainingLinks > 0
                    ? ResolvePhysicalPath(link.FullName, remainingLinks - 1)
                    : throw new InvalidOperationException($"Animation path '{path}' contains too many symbolic links.");
            }
        }

        return current;
    }

    private static bool IsRelativeFile(string value)
        => !string.IsNullOrWhiteSpace(value) && !value.Contains('\\') && !value.Contains(':') && !value.Any(char.IsControl)
            && value.Split('/').All(part => part is not ("" or "." or ".."));
}
