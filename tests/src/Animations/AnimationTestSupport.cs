using AlleyCat.Animations;
using Microsoft.Extensions.Logging;

namespace AlleyCat.Tests.Animations;

/// <summary>Captures formatted log messages for assertions.</summary>
internal sealed class CapturingLogger : ILogger
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    public IReadOnlyList<(LogLevel Level, string Message)> Entries => _entries;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
        => _entries.Add((logLevel, formatter(state, exception)));
}

/// <summary>Standalone animation entries for pure view and transition tests.</summary>
internal static class VariantTestEntries
{
    public static IReadOnlyList<AnimationEntry> Entries(params (AnimationCategory Category, string ID)[] entries)
        => [.. entries.Select(entry => Entry(entry.ID, entry.Category, ["tag"], $"{entry.ID} fixture"))];

    /// <summary>An entry supporting both body types with one take name per role.</summary>
    public static AnimationEntry Entry(string id, AnimationCategory category, IReadOnlyList<string> tags, string description,
        string owner = "default")
    {
        IReadOnlyDictionary<string, string> roles = category.Roles().ToDictionary(role => role, role => $"take_{id}_{role}");
        return new AnimationEntry(id, category, tags, description, owner, "res://assets/animations/animations.blend",
            new Dictionary<AnimationBody, IReadOnlyDictionary<string, string>>
            {
                [AnimationBody.Female] = roles,
                [AnimationBody.Male] = roles
            });
    }
}
