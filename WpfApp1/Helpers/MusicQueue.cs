namespace GoPresenter.Helpers;

public enum MusicRepeatMode { Off, All, One }

/// <summary>Reserves a stable next track; shuffle exhausts a bag before repeating.</summary>
public sealed class MusicQueue
{
    private readonly Random _random;
    private readonly List<int> _history = new();
    private readonly HashSet<int> _failed = new();
    private List<int>? _bag;
    private int? _reserved, _queued;
    public MusicQueue(int count, Random? random = null) { Count = count; _random = random ?? new Random(); }
    public int Count { get; private set; }
    public int Current { get; private set; } = -1;
    public MusicRepeatMode Repeat { get; set; } = MusicRepeatMode.All;
    public bool Shuffle { get; set; }
    public void Reset(int count) { Count = count; Current = -1; _history.Clear(); _failed.Clear(); Invalidate(); }
    public void Extend(int count)
    {
        if (count < Count) throw new ArgumentOutOfRangeException(nameof(count));
        _bag?.AddRange(Enumerable.Range(Count, count - Count)); Count = count;
    }
    public void Invalidate() { _bag = null; _reserved = null; _queued = null; }
    public void QueueNext(int index)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        _failed.Remove(index); _queued = index; _reserved = null;
    }
    public int? PeekNext(bool manual = false)
    {
        if (Count == 0) return null;
        if (_queued.HasValue) return _queued;
        if (!manual && Repeat == MusicRepeatMode.One && Current >= 0 && !_failed.Contains(Current)) return Current;
        if (_reserved.HasValue && (!_failed.Contains(_reserved.Value))) return _reserved;
        if (Shuffle)
        {
            _bag ??= Enumerable.Range(0, Count).Where(i => i != Current && !_failed.Contains(i)).ToList();
            if (_bag.Count == 0 && Repeat != MusicRepeatMode.Off)
                _bag = Enumerable.Range(0, Count).Where(i => i != Current && !_failed.Contains(i)).ToList();
            if (_bag.Count > 0) return _reserved = _bag[_random.Next(_bag.Count)];
            return Repeat != MusicRepeatMode.Off && Current >= 0 && !_failed.Contains(Current) ? Current : null;
        }
        for (int step = 1; step <= Count; step++)
        {
            int index = Current + step;
            if (index >= Count && Repeat == MusicRepeatMode.Off) return null;
            index %= Count;
            if (!_failed.Contains(index)) return _reserved = index;
        }
        return null;
    }
    public void Commit(int index, bool remember = true)
    {
        if (index < 0 || index >= Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (remember && Current >= 0 && Current != index) _history.Add(Current);
        Current = index; _failed.Remove(index); _bag?.Remove(index); _reserved = null; _queued = null;
    }
    public int Previous()
    {
        if (_history.Count > 0) { int result = _history[^1]; _history.RemoveAt(_history.Count - 1); return result; }
        return Current > 0 ? Current - 1 : Math.Max(0, Current);
    }
    public void MarkFailed(int index) { _failed.Add(index); _bag?.Remove(index); _reserved = null; if (_queued == index) _queued = null; }
}
