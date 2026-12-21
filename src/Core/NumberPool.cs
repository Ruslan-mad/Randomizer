namespace Randomizer.Core;

internal sealed class NumberPool
{
    private readonly int _from;
    private readonly int _available;
    private readonly int[] _excluded;
    private readonly DrawOptions _options;
    private readonly DrawEntry[] _entries;
    private readonly DrawEntry[] _availableEntries;
    private readonly HashSet<string> _excludedEntries;

    public NumberPool(DrawOptions options, IEnumerable<DrawResult> previous)
    {
        _from = 0; _available = 0; _excluded = [];
        _options = options;
        if (!Enum.IsDefined(options.Kind)) throw new ArgumentException("Выберите вид розыгрыша.");
        if (options.From < 0 || options.To > 999_999_999 || options.From > options.To)
            throw new ArgumentException("Укажите диапазон от 0 до 999 999 999. Начало должно быть не больше конца.");
        if (options.Count is < 1 or > 100)
            throw new ArgumentException("Укажите от 1 до 100 номеров в тираже.");
        if (options.Digits is < 1 or > 9)
            throw new ArgumentException("Укажите от 1 до 9 разрядов.");
        bool numericAnimation = DrawAnimations.Numeric.Contains(options.Animation, StringComparer.Ordinal);
        bool textAnimation = DrawAnimations.Text.Contains(options.Animation, StringComparer.Ordinal);
        if (options.Kind == DrawKind.Numbers ? !numericAnimation : !(numericAnimation || textAnimation))
            throw new ArgumentException("Выберите анимацию розыгрыша.");
        if (!Enum.IsDefined(options.Mode))
            throw new ArgumentException("Выберите режим розыгрыша.");
        if (options.Mode == DrawMode.Timed && !(options.Duration > TimeSpan.Zero))
            throw new ArgumentException("Время вращения должно быть больше нуля.");

        if (options.Kind != DrawKind.Numbers)
        {
            if (options.ManualNumbers != null) throw new InvalidOperationException("Ручной результат доступен только для чисел в репетиции.");
            var input = options.Entries?.ToArray() ?? [];
            if (input.Length is < 1 or > 100) throw new ArgumentException("Укажите от 1 до 100 элементов.");
            if (input.Any(e => e == null || string.IsNullOrWhiteSpace(e.Label) || e.Label.Trim().Length > 80))
                throw new ArgumentException("Названия должны содержать от 1 до 80 символов.");
            _entries = input.Select(e => e with { Label = e.Label.Trim(), ImagePath = e.ImagePath?.Trim() }).ToArray();
            if (options.Kind == DrawKind.Photos && _entries.Any(e => string.IsNullOrWhiteSpace(e.ImagePath)))
                throw new ArgumentException("Для каждой фотографии укажите путь к локальной копии.");
            if (options.Kind == DrawKind.Teams && (options.TeamCount < 2 || options.TeamCount > Math.Min(10, input.Length)))
                throw new ArgumentException("Число команд должно быть от 2 до меньшего из 10 и числа участников.");
            if (options.Kind == DrawKind.Prizes && string.IsNullOrWhiteSpace(options.Participant))
                throw new ArgumentException("Укажите участника для розыгрыша приза.");
            if (options.Participant?.Trim().Length > 80)
                throw new ArgumentException("Имя участника не должно превышать 80 символов.");
            if (options.Kind == DrawKind.Weighted &&
                (_entries.Any(e => e.Weight <= 0) || _entries.Sum(e => (long)e.Weight) > int.MaxValue))
                throw new ArgumentException("Вес должен быть положительным, сумма весов не должна превышать 2 147 483 647.");
            if (options.Kind != DrawKind.Photos && _entries.Select(e => e.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _entries.Length)
                throw new ArgumentException("Названия не должны повторяться.");
            if (options.Kind == DrawKind.Photos && _entries.Select(e => e.ImagePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _entries.Length)
                throw new ArgumentException("Пути к фотографиям не должны повторяться.");
            _excludedEntries = options.NoRepeats ? previous.Where(d => d.Kind == options.Kind).SelectMany(d => d.Items ?? Array.Empty<DrawItem>()).Select(i => options.Kind == DrawKind.Photos ? i.ImagePath ?? "" : i.Label).ToHashSet(StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
            _availableEntries = options.Kind == DrawKind.Teams
                ? _entries
                : _entries.Where(e => !_excludedEntries.Contains(Identity(e))).ToArray();
            if (options.Kind == DrawKind.Prizes && _availableEntries.Length == 0)
                throw new InvalidOperationException("Все призы уже разыграны.");
            if (options.Kind is not (DrawKind.Teams or DrawKind.Prizes) && _availableEntries.Length < options.Count)
                throw new InvalidOperationException("Недостаточно доступных элементов.");
            return;
        }
        _entries = [];
        _availableEntries = [];
        _excludedEntries = new(StringComparer.OrdinalIgnoreCase);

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

    private static string Identity(DrawEntry e) => e.ImagePath ?? e.Label;
    public IReadOnlyList<DrawEntry> AvailableEntries() => Array.AsReadOnly(_availableEntries);
    public IReadOnlyList<DrawItem> SampleItems(int count, Func<int,int> next)
    {
        var available = _availableEntries;
        if (_options.Kind == DrawKind.Teams)
        {
            var shuffled = available.ToList();
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int j = next(i + 1);
                (shuffled[i], shuffled[j]) = (shuffled[j], shuffled[i]);
            }
            return Array.AsReadOnly(shuffled.Select((e, i) =>
                new DrawItem(e.Label, e.ImagePath, $"Команда {i % _options.TeamCount + 1}")).ToArray());
        }
        if (_options.Kind == DrawKind.Prizes && _options.NoRepeats && available.Length == 0) throw new InvalidOperationException("Все призы уже разыграны.");
        if (_options.Kind == DrawKind.Weighted)
        {
            long total = available.Sum(e => (long)e.Weight);
            var rank = (long)next((int)total);
            var chosen = available.First(e => (rank -= e.Weight) < 0);
            return [new(chosen.Label, chosen.ImagePath)];
        }
        var selected = _options.Kind == DrawKind.Prizes
            ? new[] { available[next(available.Length)] }
            : SelectEntries(available, Math.Min(count, available.Length), next);
        return Array.AsReadOnly(selected.Select(e =>
            new DrawItem(e.Label, e.ImagePath, _options.Kind == DrawKind.Prizes ? _options.Participant : null)).ToArray());
    }

    private static DrawEntry[] SelectEntries(DrawEntry[] entries, int count, Func<int,int> next)
    {
        var pool = entries.ToArray();
        for (int i = 0; i < count; i++)
        {
            int j = i + next(pool.Length - i);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }
        return pool.Take(count).ToArray();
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
