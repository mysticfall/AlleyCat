using AlleyCat.Core.Content;
using AlleyCat.Core.Logging;
using AlleyCat.Rigging.Installation;
using Godot;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AlleyCat.Animations;

/// <summary>
/// A character's animation catalogue: composes ordered <see cref="AnimationVariantLayer" /> nodes into per-category
/// views. The catalogue is built once before first use and stays fixed for the session.
/// </summary>
[GlobalClass]
public partial class AnimationCatalogue : Node
{
    private IdleAnimationView? _idle;
    private LocomotionAnimationView? _locomotion;
    private IReadOnlyList<AnimationEntry> _entries = [];
    private AnimationBody? _body;

    /// <summary>Template default idle id.</summary>
    [Export]
    public string DefaultIdle { get; set; } = string.Empty;

    /// <summary>Template default locomotion id.</summary>
    [Export]
    public string DefaultLocomotion { get; set; } = string.Empty;

    /// <summary>Whether the catalogue has been built.</summary>
    public bool IsBuilt => _idle is not null;

    /// <summary>
    /// Diagnostic and test view of all composed entries in catalogue order, before character compatibility
    /// filtering. Consumers must use <see cref="Idle" /> and <see cref="Locomotion" /> instead.
    /// </summary>
    internal IReadOnlyList<AnimationEntry> Entries => EnsureBuilt()._entries;

    /// <summary>The idle view.</summary>
    public IdleAnimationView Idle => EnsureBuilt()._idle!;

    /// <summary>The locomotion view.</summary>
    public LocomotionAnimationView Locomotion => EnsureBuilt()._locomotion!;

    /// <summary>
    /// Returns the single catalogue that is a direct child of a character.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when there is not exactly one catalogue.</exception>
    public static AnimationCatalogue RequireFor(Node character)
    {
        ArgumentNullException.ThrowIfNull(character);
        AnimationCatalogue[] catalogues = [.. character.GetChildren().OfType<AnimationCatalogue>()];
        return catalogues.Length == 1
            ? catalogues[0]
            : throw new InvalidOperationException(
                $"Character '{character.Name}' must have exactly one {nameof(AnimationCatalogue)} child, found {catalogues.Length}.");
    }

    /// <summary>
    /// Builds the catalogue for its character: the body type follows the character's SOMA motion model, and SOMA
    /// presentation requires the native skeleton under a retarget modifier (ANIM TR4). Later calls are no-ops.
    /// </summary>
    public void Build(Skeleton3D skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        if (!IsBuilt)
        {
            ContentContext active = Game.Instance.GetRequiredService<IContentResolver>().GetCurrentContentContext();
            PackedScene? template = null;
            AnimationBody? body = null;
            if (GetParent() is Character.Character character)
            {
                RigRoleTemplateSceneInstaller? installer = character.GetNodeOrNull<RigRoleTemplateSceneInstaller>("PlayerCharacterInstaller")
                    ?? character.GetNodeOrNull<RigRoleTemplateSceneInstaller>("NPCCharacterInstaller");
                template = installer?.Template;
                body = BodyOf(character);
            }

            Build(body, skeleton.GetParent() is RetargetModifier3D, active, GameLoggerResolver.ResolveRequired<AnimationCatalogue>(), template);
        }
    }

    /// <summary>The body type of a character's SOMA motion model, or <see langword="null" /> when it has none.</summary>
    public static AnimationBody? BodyOf(Character.Character character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return AnimationBodyNames.TryParse(character.MotionModel, out AnimationBody body) ? body : null;
    }

    /// <summary>
    /// Composes the layers and filters entries for a body type (ANIM-003 TR6–TR11). Throws without publishing a
    /// partial catalogue when composition fails.
    /// </summary>
    /// <param name="body">The character's body type, or <see langword="null" /> when it cannot present SOMA motion.</param>
    /// <param name="presentable">Whether the character has a SOMA presentation rig.</param>
    /// <param name="active">The active content context.</param>
    /// <param name="logger">Logger for exclusions and summary.</param>
    /// <param name="template">The installed character template, when installed through a template chain.</param>
    internal void Build(AnimationBody? body, bool presentable, ContentContext active, ILogger logger, PackedScene? template = null)
    {
        if (IsBuilt)
        {
            return;
        }

        AnimationVariantLayer[] variantLayers = [.. GetChildren().OfType<AnimationVariantLayer>()];
        if (template is not null)
        {
            AnimationProjectPaths.RequireTemplateOwners(template, active);
            variantLayers = AnimationVariantSelection.InTemplateOrder(template, variantLayers);
        }

        IReadOnlyList<AnimationEntry> entries = AnimationVariantSelection.Compose(variantLayers, active,
            path => AnimationProject.Load(path, active).Entries);

        List<AnimationEntry> idles = [];
        List<AnimationEntry> locomotion = [];
        foreach (AnimationEntry entry in entries)
        {
            string? reason = !presentable ? "the character has no SOMA presentation rig"
                : body is not { } type ? "the character has no SOMA body type"
                : !entry.Supports(type) ? $"it has no {type.ToName()} takes"
                : null;
            if (reason is not null)
            {
                logger.LogWarning("Animation catalogue: excluding {Entry}; {Reason}", entry, reason);
                continue;
            }

            (entry.Category == AnimationCategory.Idle ? idles : locomotion).Add(entry);
        }

        AnimationBody resolved = body ?? AnimationBody.Female;
        var locomotionView = new LocomotionAnimationView(locomotion.AsReadOnly(), resolved, DefaultLocomotion, logger);
        var idleView = new IdleAnimationView(idles.AsReadOnly(), resolved, DefaultIdle, logger);
        _entries = entries;
        _body = body;
        _locomotion = locomotionView;
        _idle = idleView;
        logger.LogInformation(
            "Animation catalogue {Catalogue} built from {LayerCount} layers for body {Body}: {IdleCount} idle and {LocomotionCount} locomotion entries compatible",
            Name, variantLayers.Length, body?.ToName() ?? "(none)", idles.Count, locomotion.Count);
    }

    /// <summary>The character's body type, once built; <see langword="null" /> when it cannot present SOMA motion.</summary>
    public AnimationBody? Body => EnsureBuilt()._body;

    private AnimationCatalogue EnsureBuilt()
    {
        if (!IsBuilt)
        {
            Node? parent = GetParent();
            Skeleton3D skeleton = parent is Character.Character character
                ? character.RequireMotionTarget()
                : throw new InvalidOperationException(
                    $"Animation catalogue '{Name}' is not under a character; call {nameof(Build)} with the body type.");
            Build(skeleton);
        }

        return this;
    }
}
