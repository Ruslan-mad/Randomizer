using System.Security.Cryptography;

namespace Randomizer.Core;

public sealed class DrawEngine
{
    private readonly object _gate = new();
    private readonly IResultStore _store;
    private readonly TimeProvider _clock;
    private readonly Func<int, int> _next;
    private readonly List<DrawResult> _practice = [];
    private Guid _session;
    private Guid _attempt;
    private int _drawNumber;
    private long _started;
    private NumberPool? _pool;
    private DrawOptions? _options;
    private DrawResult? _current;
    private DrawResult? _pending;
    private DrawResult? _replay;
    private DrawResult? _previousLive;
    private DrawOptions? _previousOptions;
    private DrawPhase _phase;
    private string? _error;
    private bool _rehearsal;

    public DrawEngine(IResultStore store, TimeProvider? timeProvider = null)
        : this(store, timeProvider ?? TimeProvider.System, RandomNumberGenerator.GetInt32) { }

    internal DrawEngine(IResultStore store, TimeProvider clock, Func<int, int> next)
    {
        _store = store;
        _clock = clock;
        _next = next;
        if (store.ActiveSessionId is { } session)
        {
            _session = session;
            Interrupted = store.Interrupted;
            if (!Interrupted) Show(store.History(session).LastOrDefault());
        }
        else NewSession();
    }

    public bool Interrupted { get; private set; }

    public EngineSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                var visible = _replay ?? _current;
                return new(_session, _replay == null ? _phase : DrawPhase.Completed,
                    _replay == null ? _options : OptionsFor(_replay), visible, _error, visible?.Revealed ?? false);
            }
        }
    }

    public void ValidateStart(DrawOptions options)
    {
        lock (_gate) Prepare(options);
    }

    public IReadOnlyList<DrawEntry> AvailableEntries(DrawOptions options)
    {
        lock (_gate)
        {
            var history = options.Rehearsal ? _practice : _store.History(_session);
            return new NumberPool(options, history).AvailableEntries();
        }
    }

    private (NumberPool Pool, int Number) Prepare(DrawOptions options)
    {
        EnsureReady();
        if (options.Rehearsal != _rehearsal)
            throw new InvalidOperationException("Проверьте режим репетиции.");
        if (!_rehearsal)
        {
            if (_session == Guid.Empty) throw new InvalidOperationException("Начните новую сессию.");
            _store.CheckWritable();
        }
        var history = _rehearsal ? _practice : _store.History(_session);
        return (new NumberPool(options, history), (history.LastOrDefault()?.DrawNumber ?? 0) + 1);
    }

    public void Start(DrawOptions options)
    {
        lock (_gate)
        {
            if (options.ManualNumbers is { } numbers)
                options = options with { ManualNumbers = Array.AsReadOnly(numbers.ToArray()) };
            if (options.Entries is { } entries) options = options with { Entries = Array.AsReadOnly(entries.Select(e => e with { }).ToArray()) };
            if (options.TeamNames is { } teamNames)
                options = options with { TeamNames = Array.AsReadOnly(teamNames.ToArray()) };
            if (options.Participant != null) options = options with { Participant = options.Participant.Trim() };
            var (pool, number) = Prepare(options);
            var attempt = Guid.NewGuid();
            if (!_rehearsal)
            {
                _store.BeginAttempt(_session, attempt);
                Interrupted = false;
            }
            _attempt = attempt;
            _pool = pool;
            _drawNumber = number;
            _options = options;
            _current = null;
            _started = _clock.GetTimestamp();
            _phase = DrawPhase.Running;
        }
    }

    public bool Cancel()
    {
        lock (_gate)
        {
            if (_phase != DrawPhase.Running) return false;
            if (!_rehearsal) _store.CancelAttempt(_attempt);
            Show(null);
            return true;
        }
    }

    public bool Stop()
    {
        lock (_gate) return _phase == DrawPhase.Running && Finish();
    }

    public bool Tick()
    {
        lock (_gate)
        {
            return _phase == DrawPhase.Running && _options!.Mode == DrawMode.Timed &&
                _clock.GetElapsedTime(_started) >= _options.Duration && Finish();
        }
    }

    private bool Finish()
    {
        var options = _options!;
        var elapsed = _clock.GetElapsedTime(_started);
        var created = _clock.GetUtcNow();
        var numbers = options.Kind == DrawKind.Numbers ? options.ManualNumbers ?? _pool!.Sample(options.Count, _next) : Array.Empty<int>();
        DrawItem[] items = options.Kind == DrawKind.Numbers ? [] : _pool!.SampleItems(options.Count, _next).ToArray();
        _pool = null;
        _pending = new(_attempt, _session, created, numbers, _rehearsal, options.Animation,
            options.From, options.To, options.Digits, elapsed, _drawNumber, false, options.Kind,
            options.Kind == DrawKind.Numbers ? null : Array.AsReadOnly<DrawItem>(items));
        return Persist();
    }

    public bool RetrySave()
    {
        lock (_gate) return _phase == DrawPhase.SaveFailed && Persist();
    }

    private bool Persist()
    {
        try
        {
            if (_rehearsal) _practice.Add(_pending!);
            else _store.Save(_pending!);
        }
        catch (Exception ex)
        {
            _phase = DrawPhase.SaveFailed;
            _error = $"Не удалось сохранить тираж. Повторите запись того же результата. {ex.Message}";
            return false;
        }
        _current = _pending;
        _pending = null;
        _phase = DrawPhase.Completed;
        _error = null;
        return true;
    }

    public void MarkRevealed()
    {
        lock (_gate)
        {
            if (_replay != null || _current is not { Revealed: false } draw) return;
            if (!draw.Rehearsal) _store.MarkRevealed(draw.Id);
            _current = draw with { Revealed = true };
            if (draw.Rehearsal) _practice[^1] = _current;
        }
    }

    public bool Replay(Guid id)
    {
        lock (_gate)
        {
            EnsureReady();
            _replay = (_rehearsal ? _practice : _store.AllHistory()).FirstOrDefault(d => d.Id == id);
            return _replay != null;
        }
    }

    public DrawResult RenameCurrentTeams(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        lock (_gate)
        {
            EnsureReady();
            if (_current is not { Kind: DrawKind.Teams, Revealed: true } current || current.Items == null)
                throw new InvalidOperationException("Нет раскрытого результата розыгрыша команд.");

            var oldNames = current.Items.Select(item => item.Group ?? string.Empty)
                .Distinct(StringComparer.Ordinal).ToArray();
            if (oldNames.Length is < 2 or > 10)
                throw new InvalidOperationException("В текущем результате недопустимое число команд.");
            var newNames = TeamNameRules.Normalize(oldNames.Length, names);
            var map = oldNames.Select((oldName, i) => (oldName, newName: newNames[i]))
                .ToDictionary(pair => pair.oldName, pair => pair.newName, StringComparer.Ordinal);
            var items = Array.AsReadOnly(current.Items.Select(item =>
                item with { Group = map[item.Group ?? string.Empty] }).ToArray());
            var renamed = current with { Items = items };

            if (current.Rehearsal)
            {
                int index = _practice.FindIndex(item => item.Id == current.Id);
                if (index < 0) throw new InvalidOperationException("Результат репетиции не найден.");
                _practice[index] = renamed;
            }
            else
            {
                _store.RenameTeams(current.Id, current.SessionId, items);
            }

            _current = renamed;
            if (_options != null)
                _options = _options with { TeamCount = newNames.Count, TeamNames = newNames };
            return renamed;
        }
    }

    public void EndReplay()
    {
        lock (_gate) _replay = null;
    }

    public Guid NewSession()
    {
        lock (_gate)
        {
            EnsureLive();
            var id = Guid.NewGuid();
            _store.BeginSession(id);
            _session = id;
            Interrupted = false;
            Show(null);
            return id;
        }
    }

    public void EndSession()
    {
        lock (_gate)
        {
            EnsureLive();
            _store.EndSession(_session);
            _session = Guid.Empty;
            Interrupted = false;
            Show(null);
        }
    }

    public IReadOnlyList<DrawResult> History()
    {
        lock (_gate) return _store.History(_session);
    }

    public IReadOnlyList<DrawResult> AllHistory()
    {
        lock (_gate) return _store.AllHistory();
    }

    public void DeleteCompletedSessions()
    {
        lock (_gate)
        {
            EnsureLive();
            _store.DeleteCompletedSessions(_session);
        }
    }

    public void EnterRehearsal()
    {
        lock (_gate)
        {
            EnsureReady();
            if (_rehearsal) return;
            _previousLive = _current;
            _previousOptions = _options;
            _rehearsal = true;
            Show(null);
        }
    }

    public void ExitRehearsal()
    {
        lock (_gate)
        {
            EnsureReady();
            if (!_rehearsal) return;
            _practice.Clear();
            _rehearsal = false;
            Show(_previousLive);
            _options = _previousOptions;
            _previousLive = null;
            _previousOptions = null;
        }
    }

    private void Show(DrawResult? draw)
    {
        _current = draw;
        _pool = null;
        _phase = draw == null ? DrawPhase.Idle : DrawPhase.Completed;
        _options = draw == null ? null : OptionsFor(draw);
    }

    private static DrawOptions OptionsFor(DrawResult draw)
    {
        var teamNames = draw.Kind == DrawKind.Teams
            ? draw.Items?.Select(item => item.Group ?? string.Empty).Distinct(StringComparer.Ordinal).ToArray()
            : null;
        return new(draw.From, draw.To,
            draw.Kind == DrawKind.Numbers ? draw.Numbers.Count : draw.Items?.Count ?? 1,
            Digits: draw.Digits, Animation: draw.Animation, Duration: draw.Duration, Rehearsal: draw.Rehearsal,
            Kind: draw.Kind, Entries: draw.Items?.Select(i => new DrawEntry(i.Label, i.ImagePath)).ToArray(),
            Participant: draw.Items?.FirstOrDefault()?.Group,
            TeamCount: teamNames?.Length ?? 2,
            TeamNames: teamNames);
    }

    private void EnsureReady()
    {
        if (_phase is DrawPhase.Running or DrawPhase.SaveFailed || _replay != null)
            throw new InvalidOperationException("Сначала завершите тираж или повтор.");
        if (_current is { Revealed: false })
            throw new InvalidOperationException("Сначала раскройте сохранённый результат.");
    }

    private void EnsureLive()
    {
        EnsureReady();
        if (_rehearsal) throw new InvalidOperationException("Сначала выйдите из репетиции.");
    }
}
