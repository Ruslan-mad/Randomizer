using System.Globalization;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Core.Tests")]

namespace Randomizer.Core;

public enum DrawMode { Manual, Timed }
public enum DrawKind { Numbers, Names, Photos, Tickets, Teams, Prizes, Weighted }
public enum DrawPhase { Idle, Running, SaveFailed, Completed }

public sealed record DrawEntry(string Label, string? ImagePath = null, int Weight = 1);
public sealed record DrawItem(string Label, string? ImagePath = null, string? Group = null);

public sealed record DrawOptions(
    int From, int To, int Count = 1, bool NoRepeats = false,
    int Digits = 3, string Animation = "Перебор",
    DrawMode Mode = DrawMode.Manual, TimeSpan? Duration = null,
    bool Rehearsal = false, IReadOnlyList<int>? ManualNumbers = null,
    DrawKind Kind = DrawKind.Numbers, IReadOnlyList<DrawEntry>? Entries = null,
    int TeamCount = 2, string? Participant = null,
    IReadOnlyList<string>? TeamNames = null);

public sealed record DrawResult(
    Guid Id, Guid SessionId, DateTimeOffset CreatedAt, IReadOnlyList<int> Numbers,
    bool Rehearsal, string Animation, int From = 0, int To = 0,
    int Digits = 3, TimeSpan? Duration = null, int DrawNumber = 1, bool Revealed = false,
    DrawKind Kind = DrawKind.Numbers, IReadOnlyList<DrawItem>? Items = null)
{
    public string Format(int number) => number.ToString(CultureInfo.InvariantCulture);
}

public sealed record EngineSnapshot(
    Guid SessionId, DrawPhase Phase, DrawOptions? Options,
    DrawResult? Current, string? Error, bool Revealed = false);

public interface IResultStore
{
    Guid? ActiveSessionId { get; }
    bool Interrupted { get; }
    IReadOnlyList<DrawResult> History(Guid sessionId);
    IReadOnlyList<DrawResult> AllHistory();
    void CheckWritable();
    void BeginAttempt(Guid sessionId, Guid drawId);
    void CancelAttempt(Guid drawId);
    void Save(DrawResult result);
    void BeginSession(Guid sessionId);
    void MarkRevealed(Guid drawId);
    void RenameTeams(Guid drawId, Guid sessionId, IReadOnlyList<DrawItem> items);
    void EndSession(Guid sessionId);
    void DeleteCompletedSessions(Guid activeSessionId);
}

internal static class TeamNameRules
{
    public static IReadOnlyList<string> Normalize(int count, IReadOnlyList<string>? names)
    {
        if (names != null && names.Count != count)
            throw new ArgumentException("Количество названий должно совпадать с количеством команд.");

        var normalized = new string[count];
        for (int i = 0; i < count; i++)
        {
            var name = names?[i]?.Trim();
            if (string.IsNullOrEmpty(name)) name = $"Команда {i + 1}";
            if (name.Length > 32 || name.Contains('\r') || name.Contains('\n'))
                throw new ArgumentException("Название команды — до 32 символов без перевода строки.");
            normalized[i] = name;
        }

        if (normalized.Distinct(StringComparer.OrdinalIgnoreCase).Count() != count)
            throw new ArgumentException("Названия команд не должны повторяться.");
        return Array.AsReadOnly(normalized);
    }
}
