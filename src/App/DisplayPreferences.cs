using System.IO;
using System.Text.Json;

namespace Randomizer;

internal sealed record DisplayPreferences(string? Screen = null, bool AutoOpen = false, bool IntroOnOpen = true,
    bool HideCursor = true, bool PreventSleep = true)
{
    public static DisplayPreferences Read(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<DisplayPreferences>(File.ReadAllText(path)) ?? new() : new();

    public static DisplayPreferences From(Preferences preferences) =>
        new(preferences.Screen, preferences.AutoOpen, preferences.IntroOnOpen, preferences.HideCursor, preferences.PreventSleep);

    public void Apply(Preferences preferences)
    {
        preferences.Screen = Screen;
        preferences.AutoOpen = AutoOpen;
        preferences.IntroOnOpen = IntroOnOpen;
        preferences.HideCursor = HideCursor;
        preferences.PreventSleep = PreventSleep;
    }

    public void Save(string path)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(this);
        if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(json)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
