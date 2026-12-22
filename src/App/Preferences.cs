using System.IO;
using System.Text.Json;
using System.Windows.Input;
using Randomizer.Core;

namespace Randomizer;

internal sealed record Preferences
{
    public int From { get; set; } = 1;
    public int To { get; set; } = 100;
    public int Count { get; set; } = 1;
    public bool NoRepeats { get; set; } = true;
    public int Digits { get; set; } = 3;
    public int Seconds { get; set; } = 8;
    public bool Timed { get; set; } = true;
    public bool Countdown { get; set; } = true;
    public int CountdownSeconds { get; set; } = 3;
    public string Animation { get; set; } = "Барабаны";
    public string TextAnimation { get; set; } = "Лента имён";
    public int TextSpeed { get; set; } = 5;
    public bool ShowPhotoNames { get; set; } = true;
    public int? KindIndex { get; set; }
    public Dictionary<string, string> EntriesByKind { get; set; } = new();
    public string Participant { get; set; } = "";
    public int TeamCount { get; set; } = 2;
    public string[] TeamNames { get; set; } = [];
    public bool Grid { get; set; }
    public bool Celebrate { get; set; } = true;
    public bool Restore { get; set; } = true;
    public bool AutoOpen { get; set; }
    public bool IntroOnOpen { get; set; } = true;
    public bool HideCursor { get; set; } = true;
    public bool PreventSleep { get; set; } = true;
    public string? Screen { get; set; }
    public Key[] Keys { get; set; } = DefaultKeys();
    public static Key[] DefaultKeys() => [Key.Space, Key.F5, Key.F6, Key.F11, Key.F9];

    public static Preferences Read(string file)
    {
        var p = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file));
        if (p == null || p.From < 0 || p.To > 999999999 || p.From > p.To || p.Count is < 1 or > 100 ||
            p.Digits is < 1 or > 9 || p.Seconds is < 1 or > 86400 || p.CountdownSeconds is < 1 or > 3600 ||
            !DrawAnimations.Numeric.Contains(p.Animation, StringComparer.Ordinal) || !DrawAnimations.Text.Contains(p.TextAnimation, StringComparer.Ordinal) || p.TextSpeed is < 1 or > 12 || p.KindIndex is < 0 or > 7 || p.TeamCount is < 2 or > 10 || p.TeamNames == null || p.TeamNames.Length > 10 || p.TeamNames.Any(x => x == null || x.Length > 32 || x.Contains('\r') || x.Contains('\n')) || p.EntriesByKind == null || p.EntriesByKind.Count > 8 || p.EntriesByKind.Any(x => !int.TryParse(x.Key, out var i) || i is < 2 or > 7 || x.Value is null || x.Value.Length > 30000) ||
            p.Keys == null || p.Keys.Length != DefaultKeys().Length || p.Keys.Distinct().Count() != p.Keys.Length ||
            p.Keys.Any(k => !Enum.IsDefined(k) || k == Key.None))
            throw new InvalidDataException("Проверьте формат настроек пульта.");
        return p;
    }

    public static Preferences Load(string file)
    {
        if (!File.Exists(file) && !File.Exists(file + ".bak")) return new();
        try { return Read(file); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            var backup = File.Exists(file + ".bak");
            if (!Dialog.Show(null, "Повреждены настройки пульта",
                $"Не удалось прочитать {file}. Исходный файл будет сохранён.\n\n" +
                (backup ? "Восстановить резервную копию?" : "Создать стандартные настройки?"),
                backup ? "Восстановить" : "Создать"))
                throw new InvalidDataException("Восстановление отменено. Файлы не изменены.");
            var restored = backup ? Read(file + ".bak") : new Preferences();
            if (File.Exists(file)) File.Move(file, file + $".corrupt-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}");
            restored.Save(file);
            return restored;
        }
    }

    public bool Save(string file, bool includeDisplay = true)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        var document = JsonSerializer.SerializeToNode(this)!.AsObject();
        if (!includeDisplay)
        {
            foreach (var key in new[] { nameof(Screen), nameof(AutoOpen), nameof(IntroOnOpen), nameof(HideCursor),
                nameof(PreventSleep), nameof(Restore) })
                document.Remove(key);
        }
        var json = JsonSerializer.SerializeToUtf8Bytes(document, options);
        if (File.Exists(file) && File.ReadAllBytes(file).AsSpan().SequenceEqual(json))
        {
            if (!File.Exists(file + ".bak")) File.Copy(file, file + ".bak");
            return false;
        }
        var temporary = file + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(json);
            stream.Flush(flushToDisk: true);
        }
        if (File.Exists(file)) File.Replace(temporary, file, file + ".bak");
        else
        {
            File.Move(temporary, file);
            if (!File.Exists(file + ".bak")) File.Copy(file, file + ".bak");
        }
        return true;
    }
}
