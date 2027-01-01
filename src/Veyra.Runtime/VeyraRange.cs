using System.Collections;

namespace Veyra.Runtime;

/// <summary>
/// Allocation-free integer range used by Veyra ranged <c>for</c> loops. Iteration stops safely
/// instead of wrapping when the next value would overflow <see cref="long"/>.
/// </summary>
public readonly struct VeyraRange : IEnumerable<long>
{
    public long Start { get; }
    public long End { get; }
    public long Step { get; }
    public bool Inclusive { get; }

    private VeyraRange(long start, long end, long step, bool inclusive)
    {
        Start = start;
        End = end;
        Step = step;
        Inclusive = inclusive;
    }

    public static VeyraRange Create(long start, long end, long step, bool inclusive)
    {
        if (step == 0)
            throw new VeyraError("Range step cannot be zero.");
        return new VeyraRange(start, end, step, inclusive);
    }

    public IEnumerator<long> GetEnumerator()
    {
        if (Step > 0)
        {
            var value = Start;
            while (Inclusive ? value <= End : value < End)
            {
                yield return value;
                if (value > long.MaxValue - Step) yield break;
                value += Step;
            }
        }
        else
        {
            var value = Start;
            while (Inclusive ? value >= End : value > End)
            {
                yield return value;
                if (value < long.MinValue - Step) yield break;
                value += Step;
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
