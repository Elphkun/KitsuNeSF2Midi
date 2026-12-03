using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Conversion;

/// <summary>How a song's playback is shaped: it loops, it ends, or neither was found.</summary>
public enum LoopKind { None, Loops, Ends }

/// <param name="Kind">What was found.</param>
/// <param name="StartSeconds">Where the looping part starts (Loops), or 0.</param>
/// <param name="LengthSeconds">Length of one pass of the loop (Loops), or 0.</param>
/// <param name="EndSeconds">Where the song falls silent for good (Ends), or the end of one pass of the loop.</param>
public sealed record LoopInfo(LoopKind Kind, double StartSeconds, double LengthSeconds, double EndSeconds)
{
    public static readonly LoopInfo NotFound = new(LoopKind.None, 0, 0, 0);

    public override string ToString() => Kind switch
    {
        LoopKind.Loops => $"loops: intro {StartSeconds:F1} s, loop {LengthSeconds:F1} s",
        LoopKind.Ends => $"ends at {EndSeconds:F1} s",
        _ => "no loop found",
    };
}

/// <summary>
/// Finds where a song loops by looking for the point after which what the chip plays
/// repeats exactly: every channel's on/off, pitch, volume and duty, frame by frame.
/// NES drivers loop by jumping back in their song data, so the sound repeats exactly
/// (or nearly: a fractional-tempo driver can drift by a frame, so a few mismatches are allowed).
/// </summary>
public static class LoopFinder
{
    /// <summary>Shortest loop worth reporting, in seconds (shorter ones are usually a held note or a vamp).</summary>
    public const double MinLoopSeconds = 4;
    /// <summary>How long all channels must stay silent to count as the end of the song.</summary>
    public const double EndSilenceSeconds = 3;

    public static LoopInfo Find(SoundLog log)
    {
        var frames = ApuFrameDecoder.Decode(log, 1).ToList();
        int n = frames.Count;
        if (n == 0) return LoopInfo.NotFound;
        double rate = log.FrameRate;

        // One hash per channel per frame, so a frame can match partly (one channel drifting).
        int channels = frames[0].Vrc6 != null ? 8 : 5;
        var h = new ulong[n, channels];
        var silent = new bool[n];
        for (int i = 0; i < n; i++) silent[i] = Signature(frames[i], h, i);

        // A song that stops: trailing silence of a few seconds after the last sound.
        int lastSound = Array.FindLastIndex(silent, s => !s);
        if (lastSound < 0) return LoopInfo.NotFound;
        if (n - 1 - lastSound >= EndSilenceSeconds * rate)
            return new LoopInfo(LoopKind.Ends, 0, 0, (lastSound + 1) / rate);

        double Sim(int i, int j)
        {
            int m = 0;
            for (int c = 0; c < channels; c++) if (h[i, c] == h[j, c]) m++;
            return m / (double)channels;
        }

        // The end of the log is inside the loop. Every distance at which a window there
        // matches an earlier stretch is a candidate loop length (the loop, its multiples,
        // and phrases repeated inside it). The real loop is the one whose repetition reaches
        // furthest back: a phrase repeated inside the loop stops matching within one pass.
        int window = (int)Math.Min(n / 4, 4 * rate);
        int minLoop = (int)(MinLoopSeconds * rate);
        if (window < rate) return LoopInfo.NotFound;
        int refStart = n - window;

        int bestL = 0, bestStart = 0, bestCover = 0;
        for (int L = minLoop; refStart - L >= 0; L++)
        {
            // A longer loop can't reach further back than this; stop once nothing can win.
            if (bestCover + rate >= n - L) break;

            double sum = 0;
            for (int i = 0; i < window; i++) sum += Sim(refStart - L + i, refStart + i);
            if (sum < 0.95 * window) continue;

            int start = RepeatStart(Sim, n, L, (int)rate);
            int cover = n - L - start;
            if (cover < L) continue;
            // Prefer the shorter loop when two reach (nearly) as far.
            if (cover > bestCover + rate) { bestL = L; bestStart = start; bestCover = cover; }
        }
        if (bestL == 0) return LoopInfo.NotFound;
        return new LoopInfo(LoopKind.Loops, bestStart / rate, bestL / rate, (bestStart + bestL) / rate);
    }

    /// <summary>
    /// Walk back from the end to where the repetition starts. Each second is compared with
    /// the second one loop later; drivers with fractional tempos make some passes a frame
    /// longer or shorter, so lags within three frames of the loop length count too, and
    /// short stretches that don't match (where the drift moves) are stepped over.
    /// </summary>
    private static int RepeatStart(Func<int, int, double> sim, int n, int loop, int perSecond)
    {
        const int Drift = 3;
        int last = n - loop - Drift - perSecond;
        if (last <= 0) return n - loop;

        var prefix = new List<double[]>();
        for (int lag = loop - Drift; lag <= loop + Drift; lag++)
        {
            var p = new double[last + perSecond + 1];
            for (int i = 0; i < p.Length - 1; i++) p[i + 1] = p[i] + (i + lag < n ? sim(i, i + lag) : 0);
            prefix.Add(p);
        }
        bool Good(int i)
        {
            foreach (var p in prefix)
                if (p[i + perSecond] - p[i] >= 0.9 * perSecond) return true;
            return false;
        }

        int start = last, bad = 0;
        for (int i = last; i >= 0; i--)
        {
            if (Good(i)) { start = i; bad = 0; }
            else if (++bad > 2 * perSecond) break;
        }
        return start;
    }

    private static bool Signature(ApuFrame f, ulong[,] h, int i)
    {
        bool silent = true;
        ulong V(ChannelState c)
        {
            if (c.Audible) silent = false;
            return c.Audible ? (ulong)(c.Period & 0xFFFF) | ((ulong)c.Volume << 16) | ((ulong)c.Duty << 24) | (1UL << 32) : 0;
        }
        h[i, 0] = V(f.Pulse1); h[i, 1] = V(f.Pulse2); h[i, 2] = V(f.Triangle); h[i, 3] = V(f.Noise);
        ulong d = 0;
        foreach (var t in f.DmcTriggers) { silent = false; d = (d * 31) ^ (((ulong)t.Address << 8) | (uint)t.Length); }
        h[i, 4] = d;
        if (f.Vrc6 is { } v) { h[i, 5] = V(v.Pulse1); h[i, 6] = V(v.Pulse2); h[i, 7] = V(v.Saw); }
        return silent;
    }
}
