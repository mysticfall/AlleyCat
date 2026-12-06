using System.Text.Json;
using AlleyCat.Core.Content;
using AlleyCat.Motion;
using Godot;
using Microsoft.Extensions.Logging.Abstractions;

namespace AlleyCat.Animations;

/// <summary>Read-only animation project and template validation, exposed to the authoring tool's validation command.</summary>
[GlobalClass]
public partial class AnimationVariantValidationCommand : RefCounted
{
    /// <summary>Runs the validator protocol and returns the process exit code.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static",
        Justification = "The external GDScript command calls this on a script instance.")]
    public int Run(string[] arguments)
    {
        (AnimationVariantValidationReport? report, string? usage) = Execute(arguments);
        if (report is null)
        {
            GD.PrintErr($"ANIMATION_VARIANT_VALIDATION_ERROR: {usage}");
            return 2;
        }

        foreach (string line in report.Findings)
        {
            GD.Print(line);
        }

        foreach (string error in report.Errors)
        {
            GD.PrintErr($"ANIMATION_VARIANT_VALIDATION_ERROR: {error}");
        }

        bool passed = report.IsValid && (!arguments.Contains("--require-compatible")
            || (report.IncompatibleEntries.Count == 0 && report.InvalidDefaults.Count == 0));
        GD.Print("ANIMATION_VARIANT_VALIDATION_JSON=" + JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["valid"] = report.IsValid,
            ["passed"] = passed,
            ["errors"] = report.Errors,
            ["incompatible"] = report.IncompatibleEntries,
            ["invalid_defaults"] = report.InvalidDefaults
        }));
        return passed ? 0 : 1;
    }

    internal static (AnimationVariantValidationReport? Report, string? Usage) Execute(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        List<string> projects = [];
        List<string> templates = [];
        foreach (string argument in arguments)
        {
            if (argument.StartsWith("--project=", StringComparison.Ordinal) && argument.Length > 10)
            {
                projects.Add(argument[10..]);
            }
            else if (argument.StartsWith("--template=", StringComparison.Ordinal) && argument.Length > 11)
            {
                templates.Add(argument[11..]);
            }
            else if (argument != "--require-compatible")
            {
                return (null, $"unknown or blank argument '{argument}'");
            }
        }

        if (projects.Count == 0 && templates.Count == 0)
        {
            return (null, "at least one --project=res://... or --template=res://... is required");
        }

        List<string> errors = [];
        List<string> findings = [];
        List<string> incompatible = [];
        List<string> defaults = [];
        var resolver = new ContentResolver();
        ContentContext active;
        try
        {
            active = resolver.GetCurrentContentContext();
        }
        catch (InvalidOperationException error)
        {
            return (new AnimationVariantValidationReport([error.Message], [], [], []), null);
        }

        foreach (string path in projects)
        {
            try
            {
                ValidateProject(path, active, findings);
            }
            catch (Exception error) when (IsValidationError(error))
            {
                errors.Add($"Project '{path}': {error.Message}");
            }
        }

        foreach (string path in templates)
        {
            try
            {
                ValidateTemplate(path, active, findings, incompatible, defaults);
            }
            catch (Exception error) when (IsValidationError(error))
            {
                errors.Add($"Template '{path}': {error.Message}");
            }
        }

        return (new AnimationVariantValidationReport(errors.AsReadOnly(), findings.AsReadOnly(), incompatible.AsReadOnly(), defaults.AsReadOnly()), null);
    }

    private static bool IsValidationError(Exception error)
        => error is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or KeyNotFoundException;

    // Loads the project as the catalogue does, then samples every take of every entry onto the SOMA layout and binds
    // each locomotion set with its measurement records.
    private static void ValidateProject(string path, ContentContext active, List<string> findings)
    {
        var project = AnimationProject.Load(path, active);
        SomaMotionData calibration = Calibration();
        foreach (AnimationEntry entry in project.Entries)
        {
            foreach ((AnimationBody body, IReadOnlyDictionary<string, string> roles) in entry.Takes)
            {
                var takes = roles.ToDictionary(role => role.Key, role => project.Take(role.Value, calibration));
                if (entry.Category == AnimationCategory.Locomotion)
                {
                    _ = new LocomotionRoleSampler($"{entry.ID}/{body.ToName()}", takes, calibration);
                }
            }

            findings.Add($"{entry}: supports {string.Join(", ", entry.Takes.Keys.Select(body => body.ToName()))}.");
        }
    }

    private static SomaMotionData Calibration() => new(ProjectSettings.GlobalizePath("res://assets/animations/motionbricks/poses.json"));

    private static void ValidateTemplate(string path, ContentContext active, List<string> findings, List<string> incompatible, List<string> defaults)
    {
        _ = AnimationProjectPaths.RequireFileOwner(path, active);
        PackedScene template = ResourceLoader.Load<PackedScene>(path)
            ?? throw new InvalidOperationException("not a loadable character template");
        AnimationProjectPaths.RequireTemplateOwners(template, active);
        Node root = template.Instantiate();
        try
        {
            var catalogue = AnimationCatalogue.RequireFor(root);
            Skeleton3D[] skeletons = [.. root.FindChildren("*", nameof(Skeleton3D), true, false).OfType<Skeleton3D>()];
            if (skeletons.Length != 1)
            {
                throw new InvalidOperationException($"expected one native template skeleton, found {skeletons.Length}");
            }

            Skeleton3D skeleton = skeletons[0];
            AnimationBody? body = null;
            if (root is Character.Character { MotionModel.Length: > 0 } actor)
            {
                // Use the same presentation mount as installed characters, without entering the tree or starting models.
                using GodotObject mount = GD.Load<GDScript>("res://src/Motion/native_soma_mount.gd").New().AsGodotObject();
                if (!mount.Call("install", actor, skeleton, actor.MotionModel, actor is Character.PlayerCharacter).AsBool())
                {
                    throw new InvalidOperationException("could not mount the template's MotionBricks presentation rig");
                }

                body = AnimationCatalogue.BodyOf(actor);
            }

            catalogue.Build(body, skeleton.GetParent() is RetargetModifier3D, active, NullLogger.Instance, template);
            foreach (AnimationEntry entry in catalogue.Entries)
            {
                AnimationCategoryView view = entry.Category == AnimationCategory.Idle ? catalogue.Idle : catalogue.Locomotion;
                if (view.Find(entry.ID) is null)
                {
                    string failure = $"Template '{path}': {entry} is incompatible with body {body?.ToName() ?? "(none)"}.";
                    incompatible.Add(failure);
                    findings.Add(failure);
                }
                else
                {
                    findings.Add($"Template '{path}': {entry} binds its {body!.Value.ToName()} takes.");
                }
            }

            CheckDefault(catalogue.Idle);
            CheckDefault(catalogue.Locomotion);

            void CheckDefault(AnimationCategoryView view)
            {
                if (view.TemplateDefault is { } id && view.Find(id) is null)
                {
                    string failure = $"Template '{path}': default {view.Category.ToName()}/{id} is unknown or incompatible; uses compatible fallback.";
                    defaults.Add(failure);
                    findings.Add(failure);
                }
            }
        }
        finally
        {
            root.Free();
        }
    }
}

internal sealed record AnimationVariantValidationReport(IReadOnlyList<string> Errors, IReadOnlyList<string> Findings,
    IReadOnlyList<string> IncompatibleEntries, IReadOnlyList<string> InvalidDefaults)
{
    public bool IsValid => Errors.Count == 0;
}
