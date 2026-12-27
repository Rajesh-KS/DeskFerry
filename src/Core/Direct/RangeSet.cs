namespace DeskFerry.Core.Direct;

/// <summary>Numbers in few ranges. The end is not part of a range.</summary>
internal sealed class RangeSet
{
    private readonly List<(ulong Start, ulong End)> _ranges = []; // sorted, with gaps between them

    public IReadOnlyList<(ulong Start, ulong End)> Ranges => _ranges;

    public bool Contains(ulong start, ulong end)
    {
        foreach (var range in _ranges)
            if (range.Start <= start && end <= range.End)
                return true;
        return false;
    }

    public void Add(ulong start, ulong end)
    {
        if (start >= end)
            return;
        var at = _ranges.Count;
        while (at > 0 && _ranges[at - 1].End >= start) // new ones are usually at the end
            at--;
        var last = at;
        while (last < _ranges.Count && _ranges[last].Start <= end)
        {
            (start, end) = (Math.Min(start, _ranges[last].Start), Math.Max(end, _ranges[last].End));
            last++;
        }

        _ranges.RemoveRange(at, last - at);
        _ranges.Insert(at, (start, end));
    }

    /// <summary>Forgets everything below this number.</summary>
    public void RemoveBelow(ulong number)
    {
        var gone = 0;
        while (gone < _ranges.Count && _ranges[gone].End <= number)
            gone++;
        _ranges.RemoveRange(0, gone);
        if (_ranges.Count > 0 && _ranges[0].Start < number)
            _ranges[0] = (number, _ranges[0].End);
    }
}
