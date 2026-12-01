using System.Collections;
using System.Diagnostics;

namespace ProcBeacon.App.Models;

public enum ChartMetric { Cpu, Memory, Disk, Network }

/// <summary>At most one point per monotonic second and at most 120 seconds / 121 points.</summary>
public sealed class PerformanceHistory : IReadOnlyList<PerformancePoint>
{
    public const int Capacity = 121;
    public static TimeSpan Window => TimeSpan.FromSeconds(120);
    private readonly PerformancePoint?[] _points = new PerformancePoint?[Capacity];
    private int _head;
    public int Count { get; private set; }
    public PerformancePoint this[int index] => index >= 0 && index < Count ? _points[(_head + index) % Capacity]!
        : throw new ArgumentOutOfRangeException(nameof(index));
    public event EventHandler? Changed;

    public bool Add(PerformancePoint point)
    {
        if (point.Timestamp < 0 || Count > 0 && point.Timestamp <= this[Count - 1].Timestamp) return false;
        while (Count > 0 && Stopwatch.GetElapsedTime(this[0].Timestamp, point.Timestamp) > Window)
        { _points[_head] = null; _head = (_head + 1) % Capacity; Count--; }
        if (Count > 0 && this[Count - 1].Timestamp / Stopwatch.Frequency == point.Timestamp / Stopwatch.Frequency)
            _points[(_head + Count - 1) % Capacity] = point with { BreakBefore = point.BreakBefore || this[Count - 1].BreakBefore };
        else
        {
            if (Count == Capacity) { _points[_head] = null; _head = (_head + 1) % Capacity; Count--; }
            _points[(_head + Count) % Capacity] = point;
            Count++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
    public void ResetScope(bool disk)
    {
        for (int index = 0; index < Count; index++)
        {
            int slot = (_head + index) % Capacity;
            _points[slot] = disk ? this[index] with { DiskRead = null, DiskWrite = null }
                : this[index] with { Receive = null, Send = null };
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
    public IEnumerator<PerformancePoint> GetEnumerator() { for (int index = 0; index < Count; index++) yield return this[index]; }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
