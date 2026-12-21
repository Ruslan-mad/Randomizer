using System.IO;

namespace Randomizer;

internal static class SoundWaves
{
    private const int Rate = 44100;
    private static readonly double[] Chord = [392.00, 493.88, 587.33, 783.99, 987.77, 1174.66];

    public static void Write(string path, string key)
    {
        int count = (int)(Rate * (key switch { "Countdown" => .42, "Spin" => 2, "Stop" => .18, _ => 2.1 }));
        var noise = new Random(73);
        double filtered = 0;
        string temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var writer = new BinaryWriter(File.Create(temp)))
            {
                writer.Write("RIFF"u8);
                writer.Write(36 + count * 2);
                writer.Write("WAVEfmt "u8);
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(Rate);
                writer.Write(Rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write("data"u8);
                writer.Write(count * 2);
                for (int i = 0; i < count; i++)
                {
                    double t = i / (double)Rate;
                    filtered = .68 * filtered + .32 * (noise.NextDouble() * 2 - 1);
                    double sample = key switch
                    {
                        "Countdown" => Envelope(t, .008, .087) * (.44 * Tone(t, 659.25) + .1 * Tone(t, 1318.51)),
                        "Spin" => Drum(t, filtered),
                        "Stop" => Envelope(t, .002, .025) * (.35 * Tone(t, 760) + .21 * Tone(t, 1180) + .24 * filtered),
                        _ => Arpeggio(t)
                    };
                    double fade = Math.Min(1, (count - 1 - i) / (.018 * Rate));
                    writer.Write((short)(Math.Clamp(sample, -.72, .72) * fade * short.MaxValue));
                }
            }
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    private static double Tone(double time, double frequency) => Math.Sin(Math.Tau * frequency * time);
    private static double Envelope(double time, double attack, double decay) =>
        Math.Min(1, time / attack) * Math.Exp(-time / decay);

    private static double Drum(double time, double noise)
    {
        int beat = (int)(time * 8);
        double t = time - beat / 8d;
        double accent = beat % 4 == 0 ? 1 : beat % 2 == 0 ? .7 : .48;
        double pitch = beat % 2 == 0 ? 155 : 193;
        double body = Math.Sin(Math.Tau * (pitch * t + 1.65 * (1 - Math.Exp(-85 * t))));
        return accent * Math.Min(1, (.125 - t) / .012) *
            (.46 * Envelope(t, .004, .039) * body + .34 * Envelope(t, .002, .023) * noise);
    }

    private static double Arpeggio(double time)
    {
        double value = 0;
        for (int i = 0; i < Chord.Length; i++)
        {
            double t = time - i * .125;
            if (t <= 0) break;
            double f = Chord[i];
            value += Envelope(t, .013, .36) * (.15 * Tone(t, f) + .052 * Tone(t, f * 2) + .06 * Tone(t, f / 2));
        }
        return value;
    }
}
