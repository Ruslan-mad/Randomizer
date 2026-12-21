using System.Windows;
using System.Windows.Media;

namespace Randomizer.Stage;

public sealed partial class SceneControl
{
    private readonly record struct Flake(double Start, double Speed, double Spread, double Phase,
        double Size, int Tint, int Shape);

    private const int ConfettiAngles = 12;
    private static readonly Flake[] Flakes = CreateFlakes();
    private static readonly Dictionary<SceneTheme, DrawingImage[,,]> ConfettiSprites = [];

    private static Flake[] CreateFlakes()
    {
        var random = new Random(4302);
        var flakes = new Flake[260];
        for (int i = 0; i < flakes.Length; i++)
            flakes[i] = new(random.NextDouble(), random.NextDouble(), random.NextDouble(),
                random.NextDouble() * Math.Tau, 20 + 40 * random.NextDouble(), random.Next(5), random.Next(4));
        return flakes;
    }

    private static DrawingImage[,,] CreateConfettiSprites(SceneTheme theme)
    {
        string[] colors = theme switch
        {
            SceneTheme.Premium => ["#FFF4C7", "#FFDC67", "#FFAA37", "#E68C69", "#FFFDF1"],
            SceneTheme.Neon => ["#00F6FF", "#FF56ED", "#AA91FF", "#77FFB9", "#FEFA86"],
            SceneTheme.Party => ["#E2196E", "#2B37EF", "#007F8A", "#FF653C", "#922CA7"],
            _ => ["#144ED9", "#E52A65", "#008C84", "#F38725", "#783BC3"]
        };
        Geometry[] shapes = [
            Geometry.Parse("M -11,-4 L 10,-4 8,4 -12,4 Z"),
            Geometry.Parse("M -14,-5 Q -7,-9 0,-3 T 14,-2 L 13,3 Q 6,7 -1,1 T -13,1 Z"),
            Geometry.Parse("M 0,-12 Q 1,-2 10,0 Q 2,1 0,12 Q -1,2 -10,0 Q -2,-1 0,-12 Z"),
            new EllipseGeometry(new Point(), 6, 6)
        ];
        foreach (var shape in shapes) shape.Freeze();
        var backdrop = new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(-16, -16, 32, 32)));
        backdrop.Freeze();
        var glint = Geometry.Parse("M -8,-3 L 6,-3 2,-1 -8,-1 Z");
        glint.Freeze();
        var sprites = new DrawingImage[colors.Length, shapes.Length, ConfettiAngles];
        for (int tint = 0; tint < colors.Length; tint++)
        for (int shape = 0; shape < shapes.Length; shape++)
        for (int angle = 0; angle < ConfettiAngles; angle++)
        {
            var foil = new DrawingGroup { Transform = new RotateTransform(angle * 180d / ConfettiAngles) };
            foil.Children.Add(new GeometryDrawing(StageArt.Ink(colors[tint]), null, shapes[shape]));
            if (shape == 0) foil.Children.Add(new GeometryDrawing(StageArt.Ink("#CBFFFFFF"), null, glint));
            var group = new DrawingGroup();
            group.Children.Add(backdrop);
            group.Children.Add(foil);
            var image = new DrawingImage(group);
            image.Freeze();
            sprites[tint, shape, angle] = image;
        }
        return sprites;
    }

    private static void Confetti(DrawingContext dc, SceneTheme theme, double seconds)
    {
        if (!ConfettiSprites.TryGetValue(theme, out var sprites))
            ConfettiSprites[theme] = sprites = CreateConfettiSprites(theme);
        dc.PushOpacity(Math.Min(1, 3 - seconds));
        for (int i = 0; i < Flakes.Length; i++)
        {
            var p = Flakes[i];
            double x, y;
            if (i < 140)
            {
                // Curtains of falling foil frame the text in the middle.
                double drop = (p.Start + seconds * (.15 + .18 * p.Speed)) % 1;
                x = 440 * p.Spread + 30 * Math.Sin(p.Phase + seconds * 2.8);
                if ((i & 1) != 0) x = 1920 - x;
                y = 1160 * drop - 40;
            }
            else if (i < 214)
            {
                // Mirrored fountains rise from the lower corners and fall under gravity.
                double t = (p.Start + seconds * (.39 + .12 * p.Speed)) % 1;
                x = -24 + t * (320 + 650 * p.Spread);
                if ((i & 1) != 0) x = 1920 - x;
                y = 1100 - 4 * (330 + 430 * p.Speed) * t * (1 - t);
            }
            else
            {
                x = p.Spread * 1920 + 34 * Math.Sin(p.Phase + seconds * 2);
                // Across the title and footer use short, separate bands.
                double drift = (p.Start + seconds * (.38 + .22 * p.Speed)) % 1;
                y = (i & 1) == 0 ? -30 + 165 * drift : 952 + 160 * drift;
            }
            double spin = seconds * (1.4 + 2.6 * p.Speed) + p.Phase;
            int angle = (int)(spin * ConfettiAngles / Math.PI) % ConfettiAngles;
            double size = p.Size, width = size * (.56 + .44 * Math.Abs(Math.Cos(spin)));
            dc.DrawImage(sprites[p.Tint, p.Shape, angle], new Rect(x - width / 2, y - size / 2, width, size));
        }
        dc.Pop();
    }
}
