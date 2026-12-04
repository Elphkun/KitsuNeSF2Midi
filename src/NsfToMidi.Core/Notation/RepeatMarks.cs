using NsfToMidi.Core.Conversion;

namespace NsfToMidi.Core.Notation;

/// <summary>
/// Writes a looping song once: the intro, then the loop between repeat signs. NES songs loop
/// forever, so the score shows one pass and a repeat instead of the same music again.
/// </summary>
public static class RepeatMarks
{
    /// <summary>Mark the loop (or the end) in a quantized song and drop the music after it.</summary>
    public static void Apply(QSong q, LoopInfo loop)
    {
        var g = q.Grid;
        int upb = g.UnitsPerBar;
        if (loop.Kind == LoopKind.Ends)
        {
            int lastEnd = q.Parts.SelectMany(p => p.Notes).Select(n => n.End).DefaultIfEmpty(0).Max();
            int endU = g.Quantize(loop.EndSeconds);
            q.EndUnit = Math.Min(lastEnd, endU + g.StepAt(endU));
            q.FinalBarline = true;
            Cut(q, q.EndUnit.Value);
            return;
        }
        if (loop.Kind != LoopKind.Loops) return;

        int startU = g.Quantize(loop.StartSeconds);
        int loopUnits = g.Quantize(loop.StartSeconds + loop.LengthSeconds) - startU;
        if (loopUnits <= 0) return;

        // The music repeats from startU on, so any stretch of loopUnits after it is one pass.
        // Start that stretch on the next bar line so it can sit between repeat signs.
        int bar = g.BarStartAtOrBefore(startU);
        int s = bar == startU ? startU : bar + upb;
        int barsInLoop = (int)Math.Round(loopUnits / (double)upb);
        if (barsInLoop >= 1 && Math.Abs(barsInLoop * upb - loopUnits) <= g.StraightStep)
        {
            q.RepeatStartUnit = s;
            q.RepeatEndUnit = s + barsInLoop * upb;
            q.EndUnit = q.RepeatEndUnit;
            Cut(q, q.EndUnit.Value);
            return;
        }

        // The loop isn't a whole number of bars: the song has an odd bar somewhere (a 2/4 or
        // 7/8 bar the grid can't show). Keep the repeat and make the last bar short, with its
        // own time signature, so the music before it stays on its bar lines.
        if (loopUnits >= upb)
        {
            q.RepeatStartUnit = s;
            q.RepeatEndUnit = s + loopUnits;
            q.EndUnit = q.RepeatEndUnit;
            Cut(q, q.EndUnit.Value);
            return;
        }

        // A loop shorter than a bar: write one pass and say where it goes back to.
        q.EndUnit = startU + loopUnits;
        int barNo = q.BarNumber(startU);
        int beat = (startU - g.BarStartAtOrBefore(startU)) / g.UnitsPerBeat + 1;
        q.EndText = beat == 1 ? $"Loops back to bar {barNo}" : $"Loops back to bar {barNo}, beat {beat}";
        Cut(q, q.EndUnit.Value);
    }

    /// <summary>
    /// When the score ends partway through a bar (a loop that isn't whole bars), the length of
    /// that last bar as a time signature, e.g. (7, 8). Null when the last bar is full.
    /// </summary>
    public static (int Beats, int BeatType, int Units)? ShortLastBar(QSong q)
    {
        if (q.EndUnit is not int end || q.RepeatEndUnit != end) return null;
        var g = q.Grid;
        int r = ((end - g.BarPhase) % g.UnitsPerBar + g.UnitsPerBar) % g.UnitsPerBar;
        if (r == 0) return null;
        foreach (int d in new[] { 4, 8, 16, 32, 64 })
            if (r * d % (4 * g.UnitsPerQuarter) == 0) return (r * d / (4 * g.UnitsPerQuarter), d, r);
        return null;
    }

    private static void Cut(QSong q, int end)
    {
        foreach (var p in q.Parts)
        {
            p.Notes.RemoveAll(n => n.Start >= end);
            foreach (var n in p.Notes)
                if (n.End > end) n.Length = end - n.Start;
        }
    }
}
