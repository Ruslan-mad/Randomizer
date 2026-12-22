using System.Windows;

namespace Randomizer.Stage;

public readonly record struct SummaryPageSlice(int Start, int Count);

public sealed record SummaryPlan(int Columns, IReadOnlyList<SummaryPageSlice> Pages);

public static class SummaryLayout
{
    private const double MinimumFont = 18;
    private const double MaximumFont = 72;
    private const double CharacterWidth = .58;
    private const double LineHeight = 1.25;
    private const int MaximumTextItemsPerPage = 100;
    private const int MaximumPhotoItemsPerPage = 30;
    private const int MaximumNumberItemsPerPage = 200;

    public static Rect DisplayArea(StageLayer? layer)
    {
        if (layer is null || IsStandardNumberLayer(layer)) return new(45, 310, 1830, 681);
        return new(layer.X - layer.Width / 2, layer.Y - layer.Height / 2, layer.Width, layer.Height);
    }

    public static bool IsStandardNumberLayer(StageLayer layer) =>
        layer is { Kind: "Number", X: 960, Y: 554, Width: 1335, Height: 558 } or
            { Kind: "Number", X: 960, Y: 678, Width: 1440, Height: 590 } or
            { Kind: "Number", X: 960, Y: 603, Width: 1660, Height: 475 } or
            { Kind: "Number", X: 960, Y: 603, Width: 1510, Height: 602 };

    public static int NumberPageCapacity(int digits, StageLayer? layer)
    {
        digits = Math.Clamp(digits, 1, 9);
        var area = DisplayArea(layer);
        var style = layer ?? SceneDesign.BuiltIn(StageScene.Summary, SceneTheme.Premium).Layers
            .First(candidate => candidate.Kind == "Number");
        double ratio = style.FontFamily == SceneDesign.GoldFont ? .78 :
            style.FontFamily == SceneDesign.NeonFont ? 1.19 : .84;
        double gap = Math.Clamp(style.Tracking / Math.Max(1, style.FontSize), -.02, .5);
        int capacity = 100;
        for (int count = 100; count <= MaximumNumberItemsPerPage; count++)
        {
            var (columns, rows) = SceneControl.Layout(count, digits, true, area);
            double cellWidth = area.Width / columns;
            double cellHeight = area.Height / rows;
            double font = Math.Min(style.FontSize * .713, Math.Min(cellHeight * .78,
                cellWidth * .80 / (digits * (ratio + gap))));
            if (font < 24) break;
            capacity = count;
        }
        return capacity;
    }

    public static SummaryPageSlice[] BalancedPages(int total, int capacity)
    {
        if (total <= 0) return [];
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        int pageCount = (total + capacity - 1) / capacity;
        int baseSize = total / pageCount;
        int largerPages = total % pageCount;
        var pages = new SummaryPageSlice[pageCount];
        int start = 0;
        for (int i = 0; i < pageCount; i++)
        {
            int count = baseSize + (i < largerPages ? 1 : 0);
            pages[i] = new(start, count);
            start += count;
        }
        return pages;
    }

    public static SummaryPlan Plan(IReadOnlyList<SceneItem> items, double width, double height,
        bool photos = false, bool showPhotoNames = true)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0) return new(1, []);
        width = Math.Max(1, width);
        height = Math.Max(1, height);

        int columns;
        int capacity;
        if (photos)
        {
            int maxColumns = Math.Max(1, (int)(width / 230));
            int maxRows = Math.Max(1, (int)(height / (showPhotoNames ? 125 : 115)));
            capacity = Math.Min(MaximumPhotoItemsPerPage, maxColumns * maxRows);
            var pages = BalancedPages(items.Count, capacity);
            int pageSize = pages.Max(page => page.Count);
            columns = PhotoColumns(pageSize, maxColumns, maxRows, width, height, showPhotoNames);
            return new(columns, pages);
        }
        else
        {
            int characters = Math.Max(1, items.Max(item => Math.Max(item.Label.Length, item.Group?.Length ?? 0)));
            int lines = items.Any(item => !string.IsNullOrWhiteSpace(item.Group)) ? 2 : 1;
            int maxColumns = Math.Clamp((int)(width / (MinimumFont * characters * CharacterWidth)), 1, Math.Min(items.Count, 20));
            int maxRows = Math.Max(1, (int)(height / (MinimumFont * lines * LineHeight)));
            capacity = Math.Min(MaximumTextItemsPerPage, maxColumns * maxRows);
            var pages = BalancedPages(items.Count, capacity);
            int pageSize = pages.Max(page => page.Count);
            double bestFont = 0;
            columns = 1;
            for (int candidate = 1; candidate <= Math.Min(maxColumns, pageSize); candidate++)
            {
                int rows = (pageSize + candidate - 1) / candidate;
                double font = Math.Min(MaximumFont, Math.Min(
                    width / candidate / (characters * CharacterWidth),
                    height / rows / (lines * LineHeight)));
                if (font < MinimumFont || font <= bestFont) continue;
                bestFont = font;
                columns = candidate;
            }
            return new(columns, pages);
        }
    }

    private static int PhotoColumns(int count, int maxColumns, int maxRows,
        double width, double height, bool showPhotoNames)
    {
        double targetAspect = showPhotoNames ? 1.65 : 1.5;
        int minColumns = Math.Max(1, (count + maxRows - 1) / maxRows);
        int best = Math.Clamp(minColumns, 1, maxColumns);
        double bestDistance = double.PositiveInfinity;
        for (int columns = minColumns; columns <= Math.Min(maxColumns, count); columns++)
        {
            int rows = (count + columns - 1) / columns;
            if (rows > maxRows) continue;
            double aspect = (width / columns) / (height / rows);
            double distance = Math.Abs(Math.Log(aspect / targetAspect));
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = columns;
        }
        return best;
    }
}
