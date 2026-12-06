using System.Globalization;
using System.Text.RegularExpressions;
using AlleyCat.IntegrationTests.Motion;
using AlleyCat.Mind.AI;
using AlleyCat.Scene.MiniMap;
using Godot;
using Xunit;
using static AlleyCat.IntegrationTests.Support.TestUtils;
using CharacterHub = AlleyCat.Character.Character;

namespace AlleyCat.IntegrationTests.Scene;

/// <summary>
/// Visual-context identity-label coverage on the runtime-installed NPC path. The actor marker reaches the live tree only
/// through <see cref="AlleyCat.Rigging.Installation.RigRoleTemplateSceneInstaller" /> subtree installation (the NPC
/// scene assigns its template to an installer node instead of instancing it), so code-built marker fixtures cannot
/// reproduce the ancestry that decides the marker's identity. The fixture uses the in-repo reference NPCs, one with a
/// Hangul identifier, placed so the neighbour's label would sit on the subject's marker unless displaced.
/// </summary>
public sealed partial class MiniMapInstalledNpcIdentityIntegrationTests : IDisposable
{
    // Nothing here depends on generated motion: keep every MotionBricks node in this fixture native-free.
    private readonly NativeFreeMotion _nativeFreeMotion = NativeFreeMotion.Install(GetSceneTree());

    /// <inheritdoc />
    public void Dispose() => _nativeFreeMotion.Dispose();

    private const string SubjectScenePath = "res://assets/characters/reference/ally_npc.tscn";
    private const string NeighbourScenePath = "res://assets/characters/reference/vadim_npc.tscn";
    private const string SubjectFullId = "char:ally";
    private const string NeighbourId = "홍길동";
    private const string NeighbourFullId = "char:" + NeighbourId;
    private const string ArtefactDirectory = "res://temp/minimap-installed-npc";

    /// <summary>
    /// Installs two reference NPCs 0.35 m apart and renders once centred on the subject with the exact visual-context
    /// composed settings (0.25 m margin, 512×1024 portrait, gold <c>*You*</c> keyed by the subject's FullId). Each
    /// installed actor marker must resolve its owning character's identity; the neighbour's Hangul identity label
    /// must render as glyph paths with no <c>MissingIdentity</c> or <c>UnsupportedGlyph</c>; and — label shape
    /// clearance — its label ink box must intersect no shape of the gold subject marker.
    /// </summary>
    [Fact]
    public async Task CoLocatedInstalledNpcs_RenderTheirIdentityLabelsClearOfTheSubject()
    {
        SceneTree sceneTree = GetSceneTree();
        int groupBaseline = sceneTree.GetNodesInGroup(MiniMapMarker.GroupName).Count;

        CharacterHub subject = LoadPackedScene(SubjectScenePath).Instantiate<CharacterHub>();
        CharacterHub neighbour = LoadPackedScene(NeighbourScenePath).Instantiate<CharacterHub>();
        neighbour.Id = NeighbourId;
        // Just north of the subject, so the neighbour's label anchor below its marker falls on the gold subject circle.
        neighbour.Position = new Vector3(0f, 0f, -0.35f);

        Node fixtureRoot = new()
        {
            Name = "MinimapInstalledNpcIdentityRoot"
        };
        fixtureRoot.AddChild(subject);
        fixtureRoot.AddChild(neighbour);
        await MiniMapTestHarness.AddToTreeAsync(sceneTree, fixtureRoot);

        try
        {
            int installFrames = await WaitForMarkersAsync(sceneTree, fixtureRoot, subject, neighbour);
            MiniMapCaptureContext rawContext = new(ScopeRoot: fixtureRoot, EditorToolContext: false);
            MiniMapMarker subjectMarker = Assert.Single(DiscoverMarkers(fixtureRoot), subject.IsAncestorOf);
            MiniMapMarker neighbourMarker = Assert.Single(DiscoverMarkers(fixtureRoot), neighbour.IsAncestorOf);
            Assert.True(installFrames < 300, "Both NPC installers must contribute their actor markers.");
            Assert.Equal(SubjectFullId, subjectMarker.ResolveIdentity(rawContext).FullId);
            Assert.Equal(NeighbourFullId, neighbourMarker.ResolveIdentity(rawContext).FullId);

            Vector2 centre = new(subject.GlobalPosition.X, subject.GlobalPosition.Z);
            MiniMapRenderResult result = new MiniMapRenderer(fixtureRoot, fixtureRoot)
                .Render(centre, VisualContextCapture.ComposeMinimapSettings(SubjectFullId));
            Assert.Equal(MiniMapRenderStatus.Ready, result.Status);

            string svg = MiniMapTestHarness.Svg(result);
            await PersistAsync(svg, result);

            Assert.Contains($"aria-label=\"{NeighbourFullId}\"", svg, StringComparison.Ordinal);
            Assert.Contains("fill=\"#ffd700\" aria-label=\"*You*\"", svg, StringComparison.Ordinal);
            Assert.DoesNotContain("<text", svg, StringComparison.Ordinal);
            Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code is "MissingIdentity" or "UnsupportedGlyph");

            MiniMapLabel neighbourLabel = Assert.Single(neighbourMarker.Primitives.OfType<MiniMapLabel>());
            AssertNeighbourLabelClearOfGoldShapes(svg, neighbourLabel.TextSize);
        }
        finally
        {
            await MiniMapTestHarness.RemoveFromTreeAsync(sceneTree, fixtureRoot);
            Assert.Equal(groupBaseline, sceneTree.GetNodesInGroup(MiniMapMarker.GroupName).Count);
        }
    }

    /// <summary>
    /// AutoInstallOnReady installs deferred on tree entry; poll process frames until both characters contribute a
    /// marker, then let physics-driven installers settle before sampling.
    /// </summary>
    private static async Task<int> WaitForMarkersAsync(SceneTree sceneTree, Node fixtureRoot, Node subject, Node neighbour)
    {
        int installFrames = 0;
        for (; installFrames < 300; installFrames++)
        {
            IReadOnlyList<MiniMapMarker> markers = DiscoverMarkers(fixtureRoot);
            if (markers.Any(subject.IsAncestorOf) && markers.Any(neighbour.IsAncestorOf))
            {
                break;
            }

            await WaitForFramesAsync(sceneTree, 1);
        }

        await WaitForPhysicsFramesAsync(sceneTree, 10);
        await WaitForFramesAsync(sceneTree, 2);
        return installFrames;
    }

    private static IReadOnlyList<MiniMapMarker> DiscoverMarkers(Node fixtureRoot) =>
    [
        .. fixtureRoot.GetTree().GetNodesInGroup(MiniMapMarker.GroupName)
            .OfType<MiniMapMarker>()
            .Where(marker => GodotObject.IsInstanceValid(marker) && fixtureRoot.IsAncestorOf(marker))
    ];

    private static async Task PersistAsync(string svg, MiniMapRenderResult result)
    {
        string directory = ProjectSettings.GlobalizePath(ArtefactDirectory);
        _ = Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "co_located_minimap.svg"), svg);
        Assert.Equal(Error.Ok, MiniMapTestHarness.Image(result).SavePng(Path.Combine(directory, "co_located_minimap.png")));
    }

    /// <summary>
    /// Reconstructs the neighbour's label ink box from the render — its glyph group's pen translate plus the glyph
    /// pipeline's ink bounds at the authored size — and asserts it intersects no projected shape box of the
    /// gold-overridden subject marker.
    /// </summary>
    private static void AssertNeighbourLabelClearOfGoldShapes(string svg, int labelSize)
    {
        Match pen = NeighbourLabelPenRegex().Match(svg);
        Assert.True(pen.Success, $"The render must carry {NeighbourFullId}'s glyph group with a pen translate.");
        Rect2 ink = MiniMapGlyphs.InkBounds(NeighbourFullId, labelSize);
        Rect2 inkBox = new(
            new Vector2(
                float.Parse(pen.Groups["x"].Value, CultureInfo.InvariantCulture) + ink.Position.X,
                float.Parse(pen.Groups["y"].Value, CultureInfo.InvariantCulture) + ink.Position.Y),
            ink.Size);

        List<Rect2> goldBoxes = [];
        foreach ((string _, Vector2[] points) in MiniMapTestHarness.Polygons(svg).Where(polygon => polygon.Fill == "#ffd700"))
        {
            (Vector2 minimum, Vector2 maximum) = MiniMapTestHarness.Bounds(points);
            goldBoxes.Add(new Rect2(minimum, maximum - minimum));
        }

        Assert.NotEmpty(goldBoxes);
        foreach (Rect2 gold in goldBoxes)
        {
            Assert.False(inkBox.Intersects(gold),
                $"{NeighbourFullId}'s label ink box {DescribeBox(inkBox)} must clear the gold subject shape box "
                    + $"{DescribeBox(gold)}.");
        }
    }

    private static string DescribeBox(Rect2 box) =>
        $"[{box.Position.X.ToString("0.##", CultureInfo.InvariantCulture)}, {box.Position.Y.ToString("0.##", CultureInfo.InvariantCulture)}]"
            + $" × [{box.End.X.ToString("0.##", CultureInfo.InvariantCulture)}, {box.End.Y.ToString("0.##", CultureInfo.InvariantCulture)}]";

    [GeneratedRegex(
        @"<g fill=""#[0-9a-fA-F]{6}"" aria-label=""char:홍길동"">.*?<path transform=""translate\((?<x>-?[0-9.]+) (?<y>-?[0-9.]+)\)""",
        RegexOptions.CultureInvariant)]
    private static partial Regex NeighbourLabelPenRegex();
}
