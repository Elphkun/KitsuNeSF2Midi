namespace NsfToMidi.Core.Notation;

/// <summary>
/// Senses the time signature from how the music repeats. Game music is built from loops
/// and repeated phrases, so the same notes come back after a whole number of bars. For each
/// bar length we measure how often a note (same channel, same pitch) recurs exactly that
/// many beats later, at 1 to 4 bars. The bar length whose multiples repeat best wins.
/// 3 and 6 beats are one family (a waltz phrased in pairs of bars), as are 2 and 4.
/// </summary>
public static class MeterFinder
{
    /// <summary>Below this, the music doesn't repeat enough to tell, and we stay in 4/4.</summary>
    public const double MinEvidence = 0.12;
    /// <summary>Another meter must beat 4/4 by this factor to be chosen.</summary>
    public const double Margin = 1.3;

    public sealed record Result(int BeatsPerBar, IReadOnlyDictionary<int, double> Scores);

    public static Result Find(IEnumerable<QPart> parts, int unitsPerQuarter)
    {
        var events = new Dictionary<int, HashSet<int>>();
        int partIndex = 0;
        foreach (var p in parts)
        {
            foreach (var n in p.Notes)
            {
                if (!events.TryGetValue(n.Start, out var set)) events[n.Start] = set = new HashSet<int>();
                foreach (int k in n.Keys) set.Add(partIndex * 256 + k);
            }
            partIndex++;
        }
        if (events.Count == 0) return new Result(4, new Dictionary<int, double>());
        int last = events.Keys.Max();

        double Similarity(int lagUnits)
        {
            int num = 0, den = 0;
            foreach (var (u, set) in events)
            {
                if (u + lagUnits > last) continue;
                den += set.Count;
                if (events.TryGetValue(u + lagUnits, out var other)) num += set.Count(other.Contains);
            }
            return den > 0 ? num / (double)den : 0;
        }

        var lag = new Dictionary<int, double>();
        for (int beats = 1; beats <= 28; beats++) lag[beats] = Similarity(beats * unitsPerQuarter);

        double Score(int bpb) => Enumerable.Range(1, 4).Average(m => lag.GetValueOrDefault(m * bpb));
        var scores = new Dictionary<int, double>();
        foreach (int b in new[] { 2, 3, 4, 5, 6, 7 }) scores[b] = Score(b);

        var families = new Dictionary<int, double>
        {
            [4] = Math.Max(scores[2], scores[4]),
            [3] = Math.Max(scores[3], scores[6]),
            [5] = scores[5],
            [7] = scores[7],
        };

        int best = 4;
        foreach (var (b, s) in families)
            if (b != 4 && s >= MinEvidence && s > families[4] * Margin && s > families[best] * (best == 4 ? Margin : 1))
                best = b;
        return new Result(best, scores);
    }
}
