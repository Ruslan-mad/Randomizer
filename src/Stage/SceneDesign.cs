using System.Windows;
using System.Windows.Media;

namespace Randomizer.Stage;

public enum Backdrop { Theme, Solid, Gradient, Image, Video }

public sealed record StageStyle(SceneTheme Theme, Backdrop Background = Backdrop.Theme,
    string Color = "#080A10", string EndColor = "#243D75", string? File = null,
    double Dim = 0, bool Cover = true, bool Loop = true, double Volume = 0,
    bool Visible = true, bool Locked = false, double OffsetX = 0, double OffsetY = 0)
{
    internal bool CanMoveBackdrop => Visible && !Locked && File is { Length: > 0 } &&
        Background is Backdrop.Image or Backdrop.Video;

    internal StageStyle WithBackdropOffset(double x, double y)
    {
        x = double.IsFinite(x) ? Math.Clamp(x, -StageArt.Board.Width * .45, StageArt.Board.Width * .45) : 0;
        y = double.IsFinite(y) ? Math.Clamp(y, -StageArt.Board.Height * .45, StageArt.Board.Height * .45) : 0;
        return OffsetX == x && OffsetY == y ? this : this with { OffsetX = x, OffsetY = y };
    }
}

public sealed record StageLayer(Guid Id, string Name, string Kind, string Text, double X, double Y,
    double Width, double Height, string FontFamily = "Segoe UI", double FontSize = 96,
    string Color = "#FFFFFF", double Opacity = 1, bool Visible = true, bool Locked = false,
    bool Proportional = true, bool Bold = false, bool Italic = false, double Tracking = 0,
    double LineHeight = 1.15, bool Gold = false, string? EndColor = null, double Stroke = 0,
    string StrokeColor = "#000000", double Shadow = 0, string ShadowColor = "#000000",
    double Glow = 0, string GlowColor = "#00DFFF", double ShadowBlur = 0, int Align = 0)
{
    internal Rect Bounds => new(X - Width / 2, Y - Height / 2, Width, Height);
    internal StageLayer Contained()
    {
        var w = Math.Clamp(Width, 20, 1920);
        var h = Math.Clamp(Height, 20, 1080);
        return this with { Width = w, Height = h, X = Math.Clamp(X, w / 2, 1920 - w / 2),
            Y = Math.Clamp(Y, h / 2, 1080 - h / 2), FontSize = Math.Clamp(FontSize, 8, 1600),
            Visible = Kind == "Number" || Visible, Opacity = Math.Clamp(Opacity, Kind == "Number" ? .3 : 0, 1) };
    }
}

public sealed record SceneDesign(StageStyle Style, StageLayer[] Layers)
{
    internal const string Heading = "ВЫИГРЫШНЫЙ НОМЕР";
    internal const string GoldFont = "Классика";
    internal const string NeonFont = "Неон";
    internal static readonly string[] Names = ["Минимализм", "Чёрное золото", "Неон", "Праздник"];
    internal static readonly string[] Inks = ["#03163B", "#FFE397", "#FFFFFF", "#38074F"];

    internal SceneDesign WithUniqueLayerIds(StageScene scene, SceneDesign? backup = null)
    {
        var seen = new Dictionary<Guid, int>();
        StageLayer[]? repaired = null;
        for (int index = 0; index < Layers.Length; index++)
        {
            var layer = Layers[index];
            if (seen.TryAdd(layer.Id, index)) continue;
            repaired ??= (StageLayer[])Layers.Clone();
            int firstIndex = seen[layer.Id];
            var first = repaired[firstIndex];
            if (scene == StageScene.Intro && first is { Kind: "Text", Name: "Заголовок" } &&
                layer is { Kind: "Text", Name: "Заголовок" } &&
                Layers.Count(l => l.Id == layer.Id) == 2 &&
                !repaired.Any(l => l.Kind == "Text" && l.Name == "Подзаголовок"))
            {
                var defaults = BuiltIn(scene, Style.Theme).Layers;
                var original = defaults[1] with { Id = layer.Id };
                // The old editor wrote the changed title over the subtitle and kept the original title.
                if (first == original || layer == original)
                {
                    var subtitle = defaults[0];
                    if (backup?.Style?.Theme == Style.Theme && backup.Layers != null)
                    {
                        var pair = backup.Layers.Where(l => l?.Id == layer.Id).ToArray();
                        if (pair.Length == 2 && pair.Count(l => l is { Name: "Заголовок", Kind: "Text" }) == 1 &&
                            pair.FirstOrDefault(l => l is { Name: "Подзаголовок", Kind: "Text" }) is { } saved &&
                            saved.Text != null && !string.IsNullOrEmpty(saved.FontFamily) && saved == saved.Contained())
                            subtitle = saved with { Id = subtitle.Id };
                    }
                    repaired[firstIndex] = subtitle;
                    repaired[index] = layer == original ? first : layer;
                    seen[layer.Id] = index;
                    continue;
                }
            }
            repaired[index] = layer with { Id = Guid.NewGuid() };
        }
        return repaired == null ? this : this with { Layers = repaired };
    }

    public static SceneDesign BuiltIn(StageScene scene, SceneTheme theme)
    {
        var ink = Inks[(int)theme];
        bool premium = theme == SceneTheme.Premium, party = theme == SceneTheme.Party,
            minimal = theme == SceneTheme.Minimal, neon = theme == SceneTheme.Neon;
        string titleFont = party || minimal ? "Arial Black" : "Segoe UI";
        var title = new StageLayer(Guid.NewGuid(), "Заголовок", "Text", Heading, 960,
            premium ? 157 : minimal ? 188 : neon ? 246 : 208,
            party ? 1430 : 1510, 123, titleFont, party ? 110 : premium ? 85 : 65, ink,
            Bold: true, Tracking: party ? 0 : minimal ? 23 : neon ? 29 : 18, Gold: premium);
        if (scene == StageScene.Intro)
        {
            return new(new(theme), [
                title with { Id = Guid.NewGuid(), Name = "Подзаголовок", Text = "РОЗЫГРЫШ ПРИЗОВ", Y = 665, FontSize = 74, Tracking = 22 },
                title with { Text = "Зимний вечер", Y = 455, Height = 290, Width = 1600,
                    Tracking = 0, FontFamily = premium ? "Times New Roman" : titleFont, FontSize = 265 },
                new(Guid.NewGuid(), "Логотип", "Logo", "", 960, 192, 212, 212, Color: ink, Gold: premium)
            ]);
        }
        var number = new StageLayer(Guid.NewGuid(), "Номер", "Number", "", 960,
            minimal ? 678 : premium ? 554 : 603, minimal ? 1440 : premium ? 1335 : neon ? 1660 : 1510,
            minimal ? 590 : premium ? 558 : neon ? 475 : 602,
            premium ? GoldFont : neon ? NeonFont : "Arial Black", 770, ink,
            Bold: minimal || party, Gold: premium, Shadow: party ? 32 : 0, ShadowColor: "#FF494A",
            Glow: neon ? 28 : 0);
        if (scene == StageScene.Summary)
        {
            var area = SummaryLayout.DisplayArea(null);
            title = title with { Text = "ИТОГИ СЕССИИ" };
            number = number with { X = area.X + area.Width / 2, Y = area.Y + area.Height / 2,
                Width = area.Width, Height = area.Height };
        }
        return new(new(theme), [title, number]);
    }
}

public sealed record SceneTemplate(Guid Id, string Name, StageScene Scene, SceneDesign Design);
