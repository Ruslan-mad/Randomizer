using System.IO;
using System.Text.Json.Nodes;
using Randomizer;

namespace Smoke;

internal static partial class Program
{
    private static void CheckAudio(string root)
    {
        string folder = Path.Combine(root, "AudioTest");
        var errors = new List<string>();
        using (var sound = new SoundController(folder, errors.Add))
        {
            var waves = Directory.GetFiles(Path.Combine(folder, "Sounds"), "*.wav");
            Check(waves.Length == 4 && waves.All(ValidWave), "Четыре непустых встроенных PCM WAV без перегрузки.");
            sound.Volume = 36;
            sound.Enabled = false;
            sound.Countdown();
            sound.Spin();
            sound.Stop();
            sound.Win();
            Check(errors.Count == 0, "Отключённый звук не обращается к проигрывателям.");
        }
        string json = Path.Combine(folder, "sound.json");
        File.WriteAllText(json, "{bad");
        using (var sound = new SoundController(folder, errors.Add, _ => true))
        {
            Check(!sound.Enabled && sound.Volume == 36 && Directory.GetFiles(folder, "sound.json.corrupt-*").Length == 1,
                "Настройки звука восстановлены из копии. Исходный файл сохранён.");
        }
        var config = JsonNode.Parse(File.ReadAllText(json))!;
        config["Enabled"] = true;
        config["Volume"] = 0;
        config["Events"]!["Countdown"]!["File"] = "Audio/no-file.wav";
        File.WriteAllText(json, config.ToJsonString());
        using var invalid = new SoundController(folder, errors.Add);
        invalid.Countdown();
        Check(errors.Any(e => e.Contains("no-file.wav")), "Отсутствующий звук вызывает предупреждение.");
        invalid.Spin();
        invalid.Stop();
        invalid.Win();
        invalid.Silence();
    }

    private static bool ValidWave(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (!bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8) ||
            BitConverter.ToInt32(bytes, 40) != bytes.Length - 44 || BitConverter.ToInt32(bytes, 24) != 44100)
            return false;
        int maximum = 0;
        for (int i = 44; i < bytes.Length; i += 2)
            maximum = Math.Max(maximum, Math.Abs((int)BitConverter.ToInt16(bytes, i)));
        return maximum is > 1000 and < 24000 && BitConverter.ToInt16(bytes, bytes.Length - 2) == 0;
    }
}
