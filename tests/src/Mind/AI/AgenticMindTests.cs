using AlleyCat.Character;
using AlleyCat.Core;
using AlleyCat.Mind.AI;
using AlleyCat.Mind.AI.Prompting;
using AlleyCat.Mind.Observation;
using AlleyCat.Scene;
using AlleyCat.Templating;
using AlleyCat.Vision;
using Godot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AlleyCat.Tests.Mind.AI;

/// <summary>
/// Unit coverage for observation contracts consumed by agentic minds.
/// </summary>
public sealed class AgenticMindTests
{
    /// <summary>
    /// Speech observations own their default scheduling significance without Mind-specific configuration.
    /// </summary>
    [Fact]
    public void ObservedSpeech_RecognisedSpeakerRetainsSemanticIdentity()
    {
        ObservedSpeech observation = new("char:speaker", "hello");

        Assert.Equal("char:speaker", observation.ActorId);
        Assert.Equal("hello", observation.Content);
    }

    /// <summary>
    /// Speech observations retain an unknown recognition result without leaking voice provenance.
    /// </summary>
    [Fact]
    public void ObservedSpeech_WhenUnrecognised_RetainsSemanticFallback()
    {
        ObservedSpeech observation = new(null, "hello");

        Assert.Null(observation.ActorId);
        Assert.Equal("hello", observation.Content);
    }

    /// <summary>
    /// Missing diagnostics configuration keeps sensitive AI request/response logging enabled by default while
    /// reasoning logging also stays default-enabled (it only fires at trace level).
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenSectionMissing_EnablesRequestResponseLoggingByDefault()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.True(settings.EnableRequestResponseLogging);
        Assert.True(settings.EnableReasoningLogging);
    }

    /// <summary>
    /// Diagnostics configuration with explicit true keeps sensitive AI request/response logging enabled while
    /// reasoning logging remains enabled by default.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenEnabledInConfiguration_EnablesRequestResponseLogging()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Diagnostics:AI:EnableRequestResponseLogging"] = "true",
            })
            .Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.True(settings.EnableRequestResponseLogging);
        Assert.True(settings.EnableReasoningLogging);
    }

    /// <summary>
    /// Diagnostics configuration should opt out of trace-level reasoning logging explicitly; disabling reasoning
    /// logging does not affect request/response logging, which remains enabled by default.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenReasoningLoggingDisabledInConfiguration_DisablesReasoningLogging()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Diagnostics:AI:EnableReasoningLogging"] = "false",
            })
            .Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.False(settings.EnableReasoningLogging);
        Assert.True(settings.EnableRequestResponseLogging);
    }

    /// <summary>
    /// Session transcript logging defaults to disabled in options and stays disabled when the diagnostics section is
    /// absent, independently of the default-enabled request/response payload logging.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenSectionMissing_DisablesSessionTranscriptLogging()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.False(new AIDiagnosticsOptions().EnableSessionTranscriptLogging);
        Assert.False(settings.EnableSessionTranscriptLogging);
        Assert.True(settings.EnableRequestResponseLogging);
    }

    /// <summary>
    /// Decision-payload dump logging defaults to disabled in options and stays disabled when the diagnostics
    /// section is absent, independently of every other diagnostics toggle.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenSectionMissing_DisablesDecisionPayloadLogging()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.False(new AIDiagnosticsOptions().EnableDecisionPayloadLogging);
        Assert.False(settings.EnableDecisionPayloadLogging);
    }

    /// <summary>
    /// Enabling decision-payload logging binds from <c>Diagnostics:AI</c> without enabling session transcripts.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenDecisionPayloadLoggingEnabled_LeavesSessionTranscriptsDisabled()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Diagnostics:AI:EnableDecisionPayloadLogging"] = "true",
                ["Diagnostics:AI:EnableSessionTranscriptLogging"] = "false",
            })
            .Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.True(settings.EnableDecisionPayloadLogging);
        Assert.False(settings.EnableSessionTranscriptLogging);
    }

    /// <summary>
    /// Without game configuration — for example in isolated tests — <c>LoadOrDefault</c> fails closed: decision
    /// payload logging stays disabled alongside session transcripts.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_LoadOrDefault_WithoutGameConfiguration_FailsClosedToDisabledDecisionPayloads()
    {
        var settings = AIDiagnosticsSettings.LoadOrDefault();

        Assert.False(settings.EnableDecisionPayloadLogging);
        Assert.False(settings.EnableSessionTranscriptLogging);
    }

    /// <summary>
    /// Enabling session transcript logging binds from <c>Diagnostics:AI</c> without enabling request/response
    /// payload logging.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenSessionTranscriptLoggingEnabled_KeepsRequestResponseLoggingDisabled()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Diagnostics:AI:EnableSessionTranscriptLogging"] = "true",
                ["Diagnostics:AI:EnableRequestResponseLogging"] = "false",
            })
            .Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.True(settings.EnableSessionTranscriptLogging);
        Assert.False(settings.EnableRequestResponseLogging);
    }

    /// <summary>
    /// Enabling request/response payload logging never enables session transcript logging.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_Load_WhenOnlyRequestResponseLoggingEnabled_KeepsSessionTranscriptsDisabled()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Diagnostics:AI:EnableRequestResponseLogging"] = "true",
            })
            .Build();

        var settings = AIDiagnosticsSettings.Load(configuration);

        Assert.True(settings.EnableRequestResponseLogging);
        Assert.False(settings.EnableSessionTranscriptLogging);
    }

    /// <summary>
    /// Without game configuration — for example in isolated tests — <c>LoadOrDefault</c> fails closed: session
    /// transcript logging stays disabled.
    /// </summary>
    [Fact]
    public void AIDiagnosticsSettings_LoadOrDefault_WithoutGameConfiguration_FailsClosedToDisabledTranscripts()
    {
        var settings = AIDiagnosticsSettings.LoadOrDefault();

        Assert.False(settings.EnableSessionTranscriptLogging);
        Assert.False(settings.EnableRequestResponseLogging);
        Assert.True(settings.EnableReasoningLogging);
    }

    /// <summary>
    /// A disabled toggle injects the null-object sink, which performs no file input or output.
    /// </summary>
    [Fact]
    public void CreateTranscriptSink_WhenDisabled_ReturnsTheNullObjectSink()
    {
        AIDiagnosticsSettings settings = new(EnableRequestResponseLogging: true, EnableReasoningLogging: true);

        IAgentSessionTranscriptSink sink = AgenticMind.CreateTranscriptSink(
            settings,
            "luna",
            () => throw new InvalidOperationException("The disabled path must never resolve the transcript root."),
            NullLogger.Instance);

        Assert.Same(NullAgentSessionTranscriptSink.Instance, sink);
        sink.Record(CreateTranscriptCycle());
    }

    /// <summary>
    /// An enabled toggle injects the filesystem recorder for the owning character.
    /// </summary>
    [Fact]
    public void CreateTranscriptSink_WhenEnabled_ReturnsTheFilesystemRecorder()
    {
        AIDiagnosticsSettings settings = new(
            EnableRequestResponseLogging: false,
            EnableReasoningLogging: true,
            EnableSessionTranscriptLogging: true);

        IAgentSessionTranscriptSink sink = AgenticMind.CreateTranscriptSink(
            settings,
            "luna",
            () => "unused-root",
            NullLogger.Instance);

        _ = Assert.IsType<MindSessionTranscriptRecorder>(sink);
    }

    private static MindSessionCycleTranscript CreateTranscriptCycle()
        => new()
        {
            CycleIndex = 1,
            StartedAt = DateTimeOffset.Now,
            Instructions = "<Identity>\nUnused.\n</Identity>\n",
            RequestMessages = [new ChatMessage(ChatRole.User, "Begin.")],
            RequestOptions = new MindTranscriptRequestOptions(null, "RequiredChatToolMode", []),
        };

    /// <summary>
    /// AgenticMind must pass the render context directly to system-instruction template rendering.
    /// </summary>
    [Fact]
    public async Task RenderSystemInstruction_PassesContextDictionaryToTemplate()
    {
        Dictionary<string, object?> context = new()
        {
            ["displayName"] = "Alley",
        };
        CapturingTemplate template = new();

        string result = await AgenticMind.RenderSystemInstruction(template, context);

        Assert.Equal("Hello Alley", result);
        Assert.Same(context, template.ReceivedContext);
    }

    /// <summary>
    /// AgenticMind exposes the raw owning and eligible characters in ordinal exact-ID order; their
    /// template surface is curated to <c>FullId</c> by the engine's member-access policy.
    /// </summary>
    [Fact]
    public void CreateRenderContext_BuildsDeterministicOwnerAndCharacterEntries()
    {
        FakeCharacter owner = new()
        {
            Id = "owner"
        };
        FakeCharacter last = new()
        {
            Id = "zulu"
        };
        FakeCharacter first = new()
        {
            Id = "alpha"
        };
        FakeCharacter player = new()
        {
            Id = "player"
        };
        ArbitrarySceneContext scene = new([last, owner, first, player])
        {
            PlayerCharacter = player,
        };

        IReadOnlyDictionary<string, object?> result = AgenticMind.CreateRenderContext(
            owner,
            scene,
            ["char:zulu", "char:alpha"]);
        IReadOnlyDictionary<string, object?> characters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            result["characters"]);

        Assert.Equal(["char:alpha", "char:owner", "char:zulu"], characters.Keys);
        Assert.Same(owner, result["character"]);
        Assert.Equal("char:alpha", Assert.IsAssignableFrom<ICharacter>(characters["char:alpha"]).FullId);
        Assert.Equal("char:zulu", Assert.IsAssignableFrom<ICharacter>(characters["char:zulu"]).FullId);
        // The owner appears in both locations as the exact same character instance.
        Assert.Same(result["character"], characters["char:owner"]);
        Assert.All(characters.Values, value => _ = Assert.IsAssignableFrom<ICharacter>(value));
        // Observations never enter the render dictionary: they reach the model exclusively through
        // Tool results and per-request event-timeline context.
        Assert.False(result.ContainsKey("observations"));
        // The player is not attention-eligible here, so 'characters' omits it while the unconditional 'player' key
        // carries the raw player character.
        Assert.Same(player, result["player"]);
        _ = Assert.Throws<NotSupportedException>(
            () => ((IDictionary<string, object?>)result).Add("mutation", null));
    }

    /// <summary>An owning character outside the scene snapshot is an invalid prompt context.</summary>
    [Fact]
    public void CreateRenderContext_WhenOwnerIsAbsent_FailsClearly()
    {
        FakeCharacter sceneCharacter = new()
        {
            Id = "scene_character"
        };
        FakeCharacter owner = new()
        {
            Id = "owner"
        };
        SceneContext scene = new([sceneCharacter]);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => AgenticMind.CreateRenderContext(owner, scene));

        Assert.Contains("absent", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Arbitrary scene contexts cannot bypass render-context identity validation.</summary>
    [Theory]
    [InlineData("invalid-type", "subject", null)]
    [InlineData("char", "invalid-id", null)]
    [InlineData("char", "subject", "malformed")]
    [InlineData("char", "subject", "char:other_subject")]
    public void CreateRenderContext_WithCustomSceneAndInvalidCharacterIdentity_FailsClearly(
        string type,
        string id,
        string? fullIdOverride)
    {
        FakeCharacter owner = new()
        {
            Id = "owner",
        };
        FakeCharacter invalidSubject = new()
        {
            Type = type,
            Id = id,
            FullIdOverride = fullIdOverride,
        };
        ArbitrarySceneContext scene = new([owner, invalidSubject]);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => AgenticMind.CreateRenderContext(owner, scene));

        Assert.Contains("invalid identity", exception.Message, StringComparison.OrdinalIgnoreCase);
        ArgumentException innerException = Assert.IsType<ArgumentException>(exception.InnerException);
        Assert.Equal("character", innerException.ParamName);
    }

    /// <summary>
    /// Valid identities from arbitrary scene-context implementations retain render-context semantics.
    /// </summary>
    [Fact]
    public void CreateRenderContext_WithCustomSceneAndValidCharacterIdentities_BuildsContext()
    {
        FakeCharacter owner = new()
        {
            Id = "owner",
        };
        FakeCharacter subject = new()
        {
            Id = "subject",
        };
        ArbitrarySceneContext scene = new([subject, owner])
        {
            PlayerCharacter = subject,
        };

        IReadOnlyDictionary<string, object?> result = AgenticMind.CreateRenderContext(
            owner,
            scene,
            attentionEligibleFullIDs: ["char:subject"]);
        IReadOnlyDictionary<string, object?> characters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            result["characters"]);

        Assert.Equal(["char:owner", "char:subject"], characters.Keys);
        Assert.Same(owner, result["character"]);
        Assert.Same(subject, characters["char:subject"]);
        // The attended player's entry is reused verbatim for the unconditional player key.
        Assert.Same(characters["char:subject"], result["player"]);
    }

    /// <summary>
    /// Foreground context always aliases the owner's exact instance and omits unresolved or non-character attention
    /// identities without mutating the supplied eligible set or resolving anything twice.
    /// </summary>
    [Fact]
    public void CreateRenderContext_WithAttentionEligibility_ResolvesCharactersOnlyOnceInOrdinalOrder()
    {
        FakeCharacter owner = new()
        {
            Id = "owner"
        };
        FakeCharacter alpha = new()
        {
            Id = "alpha"
        };
        FakeCharacter zulu = new()
        {
            Id = "zulu"
        };
        var nonCharacter = new FakeIdentifiable("object", "prop");
        CountingMappingSceneContext scene = new(
            [owner],
            new Dictionary<string, IIdentifiable>(StringComparer.Ordinal)
            {
                [owner.FullId] = owner,
                [alpha.FullId] = alpha,
                [zulu.FullId] = zulu,
                [nonCharacter.FullId] = nonCharacter,
            })
        {
            PlayerCharacter = alpha,
        };
        string[] eligibleIDs =
        [
            "char:zulu",
            "char:missing",
            "object:prop",
            "char:alpha",
        ];

        IReadOnlyDictionary<string, object?> result = AgenticMind.CreateRenderContext(
            owner,
            scene,
            attentionEligibleFullIDs: eligibleIDs);
        IReadOnlyDictionary<string, object?> characters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            result["characters"]);

        Assert.Equal(["char:alpha", "char:owner", "char:zulu"], characters.Keys);
        Assert.Same(result["character"], characters[owner.FullId]);
        Assert.Same(alpha, characters[alpha.FullId]);
        Assert.Same(zulu, characters[zulu.FullId]);
        Assert.Same(result["player"], characters[alpha.FullId]);
        Assert.Equal(new[] { "char:zulu", "char:missing", "object:prop", "char:alpha" }, eligibleIDs);
        // Exactly one scene lookup per identity (one presence check plus four eligible IDs): no second visual
        // survey and no hidden subject cache sit behind assembly.
        Assert.Equal(5, scene.FindCallCount);
    }

    /// <summary>Attention including the owner keeps one shared instance across both context locations.</summary>
    [Fact]
    public void CreateRenderContext_WhenAttentionIncludesTheOwner_PreservesSameInstanceInBothLocations()
    {
        FakeCharacter owner = new()
        {
            Id = "owner"
        };
        FakeCharacter alpha = new()
        {
            Id = "alpha"
        };
        ArbitrarySceneContext scene = new([owner, alpha])
        {
            PlayerCharacter = alpha,
        };

        IReadOnlyDictionary<string, object?> result = AgenticMind.CreateRenderContext(
            owner,
            scene,
            attentionEligibleFullIDs: ["char:owner"]);
        IReadOnlyDictionary<string, object?> characters = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            result["characters"]);

        Assert.Equal(["char:owner"], characters.Keys);
        Assert.Same(result["character"], characters[owner.FullId]);
    }

    /// <summary>Two distinct characters resolving to one exact FullId fail context assembly clearly.</summary>
    [Fact]
    public void CreateRenderContext_WhenDistinctInstancesShareAnExactFullId_FailsClearly()
    {
        FakeCharacter owner = new()
        {
            Id = "owner"
        };
        FactorySceneContext scene = new(owner);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => AgenticMind.CreateRenderContext(owner, scene, ["char:twin", "char:twin"]));

        Assert.Contains("duplicate exact FullId 'char:twin'", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Prompt build context exposes its required owning character without validating optional subsystem-specific identity.
    /// </summary>
    [Fact]
    public void PromptSectionBuildContext_ExposesOwningCharacterWithEmptyID()
    {
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        SceneContext scene = new([]);
        FakeCharacter character = new()
        {
            Id = string.Empty,
        };

        PromptSectionBuildContext context = new(services, scene, character);

        Assert.Same(character, context.Character);
        Assert.Same(scene, context.Scene);
        Assert.Same(services, context.Services);
        _ = Assert.Throws<ArgumentNullException>(() => new PromptSectionBuildContext(services, scene, null!));
    }

    private sealed class CapturingTemplate : ITemplate
    {
        public IReadOnlyDictionary<string, object?>? ReceivedContext
        {
            get; private set;
        }

        public ValueTask<string> RenderAsync(IReadOnlyDictionary<string, object?> context)
        {
            ReceivedContext = context;
            return ValueTask.FromResult($"Hello {context["displayName"]}");
        }
    }

    private sealed class FakeCharacter : ICharacter
    {
        public string Id { get; set; } = "fake-character";

        public string Type { get; set; } = "char";

        public string? FullIdOverride
        {
            get; set;
        }

        public string FullId => FullIdOverride ?? $"{Type}:{Id}";

        public IReadOnlyList<IComponent> Components { get; } = [];

        public IReadOnlyList<VisualCue> VisualCues { get; } = [];

        public Transform3D GlobalTransform { get; set; } = Transform3D.Identity;
    }

    private sealed record ArbitrarySceneContext(IReadOnlyCollection<ICharacter> Characters) : ISceneContext
    {
        public ICharacter? PlayerCharacter
        {
            get; init;
        }

        public AlleyCat.Core.Content.ContentContext Content => AlleyCat.Core.Content.ContentContext.Default;

        public ICharacter Player => PlayerCharacter
            ?? throw new InvalidOperationException(
                "Scene context contains no player character. Scene authoring guarantees the player is present.");

        public IIdentifiable? Find(string fullId)
        {
            IdentityValidator.ValidateFullId(fullId, nameof(fullId));
            return Characters.FirstOrDefault(character => string.Equals(character.FullId, fullId, StringComparison.Ordinal));
        }

        public IIdentifiable Resolve(string fullId)
            => Find(fullId) ?? throw new InvalidOperationException($"Current scene does not contain identifiable object '{fullId}'.");
    }

    private sealed class CountingMappingSceneContext(
        IReadOnlyCollection<ICharacter> characters,
        IReadOnlyDictionary<string, IIdentifiable> mappings) : ISceneContext
    {
        public ICharacter? PlayerCharacter
        {
            get; init;
        }

        public int FindCallCount
        {
            get; private set;
        }

        public IReadOnlyCollection<ICharacter> Characters => characters;

        public AlleyCat.Core.Content.ContentContext Content => AlleyCat.Core.Content.ContentContext.Default;

        public ICharacter Player => PlayerCharacter
            ?? throw new InvalidOperationException(
                "Scene context contains no player character. Scene authoring guarantees the player is present.");

        public IIdentifiable? Find(string fullId)
        {
            IdentityValidator.ValidateFullId(fullId, nameof(fullId));
            FindCallCount++;
            return mappings.GetValueOrDefault(fullId);
        }

        public IIdentifiable Resolve(string fullId)
            => Find(fullId) ?? throw new InvalidOperationException($"Current scene does not contain identifiable object '{fullId}'.");
    }

    /// <summary>
    /// Yields a freshly created character per <c>char:twin</c> lookup so two resolutions of one exact FullId return
    /// genuinely distinct instances.
    /// </summary>
    private sealed class FactorySceneContext(FakeCharacter owner) : ISceneContext
    {
        public IReadOnlyCollection<ICharacter> Characters => [owner];

        public AlleyCat.Core.Content.ContentContext Content => AlleyCat.Core.Content.ContentContext.Default;

        public ICharacter Player => throw new InvalidOperationException(
            "Scene context contains no player character. Scene authoring guarantees the player is present.");

        public IIdentifiable? Find(string fullId)
        {
            IdentityValidator.ValidateFullId(fullId, nameof(fullId));
            return string.Equals(fullId, owner.FullId, StringComparison.Ordinal)
                ? owner
                : string.Equals(fullId, "char:twin", StringComparison.Ordinal)
                    ? new FakeCharacter
                    {
                        Id = "twin",
                    }
                    : null;
        }

        public IIdentifiable Resolve(string fullId)
            => Find(fullId) ?? throw new InvalidOperationException($"Current scene does not contain identifiable object '{fullId}'.");
    }

    private sealed class FakeIdentifiable(string type, string id) : IIdentifiable
    {
        public string Type { get; set; } = type;

        public string Id { get; set; } = id;

        public string FullId => $"{Type}:{Id}";
    }
}
