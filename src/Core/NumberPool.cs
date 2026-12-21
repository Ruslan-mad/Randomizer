namespace Randomizer.Core;

internal sealed class NumberPool
{
    private readonly int _from;
    private readonly int _available;
    private readonly int[] _excluded;

    public NumberPool(DrawOptions options, IEnumerable<DrawResult> previous)
    {
        if (options.From < 0 || options.To > 999_999_999 || options.From > options.To)
            throw new ArgumentException("Укажите диапазон от 0 до 999 999 999. Начало должно быть не больше конца.");
        if (options.Count is < 1 or > 100)
            throw new ArgumentException("Укажите от 1 до 100 номеров в тираже.");
        if (options.Digits is < 1 or > 9)
            throw new ArgumentException("Укажите от 1 до 9 разрядов.");
        if (options.Animation is not ("Перебор" or "Барабаны" or "По разрядам" or "Перекидное табло"))
            throw new ArgumentException("Выберите анимацию розыгрыша.");
        if (!Enum.IsDefined(options.Mode))
            throw new ArgumentException("Выберите режим розыгрыша.");
        if (options.Mode == DrawMode.Timed && !(options.Duration > TimeSpan.Zero))
            throw new ArgumentException("Время вращения должно быть больше нуля.");

        _from = options.From;
        _excluded = options.NoRepeats
            ? previous.SelectMany(draw => draw.Numbers)
                .Where(n => n >= options.From && n <= options.To).Distinct().Order().ToArray()
            : [];
        _available = options.To - options.From + 1 - _excluded.Length;
        if (_available < options.Count)
            throw new InvalidOperationException(_available == 0
                ? "Пул пуст. Измените диапазон, отключите «Без повторов» или начните новую сессию."
                : $"В диапазоне доступно номеров: {_available}. Уменьшите количество или измените диапазон.");

        if (options.ManualNumbers is not { } manual) return;
        if (!options.Rehearsal)
            throw new InvalidOperationException("Ручной результат доступен только в репетиции.");
        if (manual.Count != options.Count || manual.Distinct().Count() != manual.Count ||
            manual.Any(n => n < options.From || n > options.To || Array.BinarySearch(_excluded, n) >= 0))
            throw new ArgumentException("Для репетиции укажите нужное количество разных доступных номеров из диапазона.");
    }

    public IReadOnlyList<int> Sample(int count, Func<int, int> next)
    {
        // Частичная перестановка Фишера — Йетса. Храним только изменённые позиции.
        var moved = new Dictionary<int, int>(count);
        var chosen = new int[count];
        for (int i = 0; i < count; i++)
        {
            int last = _available - i - 1;
            int index = next(last + 1);
            chosen[i] = ValueAt(moved.GetValueOrDefault(index, index));
            moved[index] = moved.GetValueOrDefault(last, last);
        }
        return Array.AsReadOnly(chosen);
    }

    private int ValueAt(int rank)
    {
        // До исключённого числа i осталось excluded[i] - from - i доступных чисел.
        int low = 0, high = _excluded.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (_excluded[mid] - _from - mid <= rank) low = mid + 1;
            else high = mid;
        }
        return _from + rank + low;
    }
}
