using System.Globalization;

namespace Randomizer.Stage;

// Stores four neighbouring animation rows shared by the console and TV.
internal sealed class NumberAnimation
{
    private sealed record RowData(long Step, string[] Labels);
    private readonly RowData?[] _rows = new RowData?[4];
    private int _seed = Random.Shared.Next();
    private int _from = 1, _size = 100;
    public int Digits { get; private set; } = 3;

    public void Start(int from, int to)
    {
        if (from < 0 || from > to || to > 999_999_999) throw new ArgumentOutOfRangeException(nameof(to));
        _from = from;
        _size = to - from + 1;
        Digits = to.ToString(CultureInfo.InvariantCulture).Length;
        _seed = Random.Shared.Next();
        Array.Clear(_rows);
    }

    public string[] Row(long step, int count)
    {
        int slot = (int)(step & 3);
        if (_rows[slot] is { } saved && saved.Step == step && saved.Labels.Length == count) return saved.Labels;
        var random = new Random(HashCode.Combine(_seed, step));
        var labels = new string[count];
        int unique = Math.Min(count, _size);
        // Sample without replacement without allocating an array the size of the number range.
        var swaps = new Dictionary<int, int>(unique);
        for (int i = 0; i < unique; i++)
        {
            int remaining = _size - i;
            int k = random.Next(remaining);
            int offset = swaps.GetValueOrDefault(k, k);
            swaps[k] = swaps.GetValueOrDefault(remaining - 1, remaining - 1);
            labels[i] = (_from + offset).ToString(CultureInfo.InvariantCulture);
        }
        for (int i = unique; i < count; i++) labels[i] = labels[i % unique];
        _rows[slot] = new(step, labels);
        return labels;
    }
}
