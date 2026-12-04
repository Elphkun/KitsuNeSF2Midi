using System.Numerics;

namespace NsfToMidi.Core.Notation;

/// <summary>A note onset used for beat finding.</summary>
/// <param name="Seconds">When it starts.</param>
/// <param name="Weight">How much it counts: long, loud and bass notes count more.</param>
public readonly record struct Onset(double Seconds, double Weight);

/// <summary>
/// The rhythmic grid a song sits on. NES drivers advance in whole "rows" of N frames (N can
/// be fractional when the driver uses a tempo accumulator), so almost every note starts on
/// a multiple of one step. We call that step a unit and map it to a note value.
/// </summary>
public sealed class BeatGrid
{
    /// <summary>Length of one grid unit in seconds.</summary>
    public required double UnitSeconds { get; init; }
    /// <summary>Time of grid unit 0.</summary>
    public required double OriginSeconds { get; init; }
    /// <summary>Units per quarter note (4 = the unit is a sixteenth).</summary>
    public required int UnitsPerQuarter { get; init; }
    /// <summary>Top number of the time signature.</summary>
    public required int BeatsPerBar { get; init; }
    /// <summary>Bottom number of the time signature: 4, or 8 for 6/8, 9/8, 12/8.</summary>
    public int BeatType { get; init; } = 4;
    /// <summary>A unit index where a bar starts (bars start every UnitsPerBar units from here).</summary>
    public required int BarPhase { get; init; }
    /// <summary>Share of onset weight that lands within a quarter unit of the grid (0-1).</summary>
    public required double Fit { get; init; }

    public double FrameRate { get; init; } = 60.0988;
    /// <summary>Other steps (in frames) worth trying, with their fit, best first. Empty when the step was forced.</summary>
    public IReadOnlyList<(double Frames, double Fit)> Alternatives { get; init; } = Array.Empty<(double, double)>();
    public double UnitFrames => UnitSeconds * FrameRate;
    public int UnitsPerBar => BeatsPerBar * UnitsPerQuarter * 4 / BeatType;
    /// <summary>6/8, 9/8, 12/8: the beat is a dotted quarter, three eighths.</summary>
    public bool IsCompound => BeatType == 8 && BeatsPerBar % 3 == 0;
    /// <summary>Grid units in one counted beat (a dotted quarter in compound time).</summary>
    public int UnitsPerBeat => IsCompound ? UnitsPerQuarter * 3 / 2 : UnitsPerQuarter * 4 / BeatType;
    /// <summary>Quarter notes per minute.</summary>
    public double Bpm => 60.0 / (UnitSeconds * UnitsPerQuarter);
    /// <summary>Counted beats per minute (dotted quarters in compound time).</summary>
    public double BeatBpm => IsCompound ? Bpm / 1.5 : Bpm;
    public string Meter => $"{BeatsPerBar}/{BeatType}";

    public double ToUnits(double seconds) => (seconds - OriginSeconds) / UnitSeconds;
    public int Quantize(double seconds) => (int)Math.Round(ToUnits(seconds));

    /// <summary>The bar start at or before a unit index.</summary>
    public int BarStartAtOrBefore(int unit)
    {
        int rel = unit - BarPhase;
        int bars = (int)Math.Floor(rel / (double)UnitsPerBar);
        return BarPhase + bars * UnitsPerBar;
    }

    public override string ToString() =>
        $"{BeatBpm:F1} BPM{(IsCompound ? " (dotted quarter)" : "")}, {Meter}, unit = {UnitFrames:F3} frames (1/{UnitsPerQuarter * 4} note), fit {Fit:P0}";

    /// <param name="frameRate">PLAY calls per second (the frame rate of the log).</param>
    /// <param name="unitFrames">Force the unit length in frames instead of detecting it.</param>
    /// <param name="unitsPerQuarter">Force how many units make a quarter note.</param>
    /// <param name="beatsPerBar">Force the time signature's top number (assumes quarter-note beats).</param>
    /// <param name="barPhase">Force which unit a bar starts on.</param>
    public static BeatGrid Detect(IReadOnlyList<Onset> onsets, double frameRate,
        double? unitFrames = null, int? unitsPerQuarter = null, int? beatsPerBar = null, int? barPhase = null)
    {
        if (onsets.Count == 0)
            return new BeatGrid { UnitSeconds = 0.125, OriginSeconds = 0, UnitsPerQuarter = 4, BeatsPerBar = 4, BarPhase = 0, Fit = 0, FrameRate = frameRate };

        double frame = 1.0 / frameRate;
        double unit;
        IReadOnlyList<(double, double)> alternatives = Array.Empty<(double, double)>();
        if (unitFrames is double forced) unit = forced * frame;
        else
        {
            // For each candidate step, the share of onset weight that lands within
            // 0.75 frames of the grid (fractional-tempo drivers round each row to a whole
            // frame, so onsets wobble by up to half a frame). Steps that divide the true
            // one fit just as well, so take the *largest* step that fits nearly as well
            // as the best.
            // The fit is scored against chance (a fine grid catches random onsets too), and
            // the tolerance grows with the step so drivers that jitter by a frame still fit.
            var scan = new List<(double s, double score)>();
            for (double f = 2.5; f <= 32; f += 0.01)
            {
                double tol = Math.Max(0.75, 0.2 * f);
                double chance = Math.Min(0.99, 2 * tol / f);
                double fit = FitAt(onsets, f * frame, tol * frame);
                scan.Add((f * frame, (fit - chance) / (1 - chance)));
            }
            double bestScore = scan.Max(x => x.score);
            double pick = scan.Where(x => x.score >= bestScore - 0.01).Max(x => x.s);
            unit = Refine(onsets, pick, frame);

            // The scan can glue two, three or four real steps into one when the timing
            // wobbles (its tolerance grows with the step). If the result fits poorly, see
            // whether a half, third or quarter of it fits clearly better.
            double baseFit = QuarterUnitFit(onsets, unit);
            if (baseFit < 0.9)
            {
                foreach (int d in new[] { 2, 3, 4 })
                {
                    if (pick / d < 2.5 * frame) continue;
                    double u = Refine(onsets, pick / d, frame);
                    double f = QuarterUnitFit(onsets, u);
                    if (f >= baseFit + 0.08) { unit = u; baseFit = f; }
                }
            }

            // A long song on a fractional step (Totally Rad song 3 is 48/7 = 6.857 frames) can
            // slip past the scan: 0.01 frame off adds up to several frames over a few minutes,
            // so the right step never fits. Scoring short stretches separately forgives that
            // drift; Refine then finds the exact step.
            if (baseFit < 0.85)
            {
                var local = new List<(double s, double score)>();
                for (double f = 2.5; f <= 32; f += 0.01)
                {
                    double tol = Math.Max(0.75, 0.2 * f);
                    double chance = Math.Min(0.99, 2 * tol / f);
                    double fit = FitInStretches(onsets, f * frame, tol * frame, 10);
                    local.Add((f * frame, (fit - chance) / (1 - chance)));
                }
                double best = local.Max(x => x.score);
                double localPick = local.Where(x => x.score >= best - 0.01).Max(x => x.s);
                double u = Refine(onsets, localPick, frame);
                double f2 = QuarterUnitFit(onsets, u);
                if (f2 >= baseFit + 0.1) { unit = u; baseFit = f2; }
            }

            // Steps a person might want instead, for the GUI and the summary.
            var alts = new List<(double, double)>();
            foreach (double r in new[] { 2.0, 1.5, 1.0, 2.0 / 3, 0.5, 1.0 / 3, 0.25 })
            {
                double target = unit * r;
                if (target < 2.5 * frame || target > 64 * frame) continue;
                double u = Math.Abs(r - 1) < 1e-9 ? unit : Refine(onsets, target, frame);
                alts.Add((u / frame, QuarterUnitFit(onsets, u)));
            }
            alternatives = alts.OrderByDescending(a => a.Item2).ThenByDescending(a => a.Item1).ToList();
        }

        var (_, phase) = Coherence(onsets, unit);
        double origin = phase / (2 * Math.PI) * unit;
        // Put the origin at or before the first onset so unit indices are non-negative.
        double first = onsets.Min(o => o.Seconds);
        origin -= Math.Ceiling((origin - first) / unit) * unit;

        // Choose a note value for the unit that gives a sensible tempo (60-200 BPM).
        int upq = unitsPerQuarter ?? 4;
        if (unitsPerQuarter == null)
        {
            double bpm(int u) => 60.0 / (unit * u);
            while (bpm(upq) > 200 && upq < 16) upq *= 2;
            while (bpm(upq) < 60 && upq > 1) upq /= 2;
        }

        // Fit: share of onset weight within a quarter unit of the grid.
        double total = onsets.Sum(o => o.Weight), near = 0;
        foreach (var o in onsets)
        {
            double u = (o.Seconds - origin) / unit;
            if (Math.Abs(u - Math.Round(u)) <= 0.25) near += o.Weight;
        }

        var units = onsets.Select(o => ((int)Math.Round((o.Seconds - origin) / unit), o.Weight)).ToList();
        // The meter is decided later from the quantized notes (see MeterFinder); 4/4 until then.
        int bpb = beatsPerBar ?? 4;
        int phaseUnit = barPhase ?? ChooseBarPhase(units, upq, upq * bpb);

        return new BeatGrid
        {
            UnitSeconds = unit,
            OriginSeconds = origin,
            UnitsPerQuarter = upq,
            BeatsPerBar = bpb,
            BarPhase = phaseUnit,
            Fit = total > 0 ? near / total : 0,
            FrameRate = frameRate,
            Alternatives = alternatives,
        };
    }

    // Refine a step by coherence: a small error adds up over hundreds of steps.
    private static double Refine(IReadOnlyList<Onset> onsets, double step, double frame)
    {
        double bestS = step, bestC = 0;
        for (double s = step - 0.03 * frame; s <= step + 0.03 * frame; s += 0.0005 * frame)
        {
            double c = Coherence(onsets, s).mag;
            if (c > bestC) { bestC = c; bestS = s; }
        }
        return bestS;
    }

    /// <summary>Share of onset weight within a quarter step of the grid (the Fit figure).</summary>
    public static double QuarterUnitFit(IReadOnlyList<Onset> onsets, double unit)
    {
        var (_, phase) = Coherence(onsets, unit);
        double origin = phase / (2 * Math.PI) * unit;
        double total = 0, near = 0;
        foreach (var o in onsets)
        {
            double u = (o.Seconds - origin) / unit;
            total += o.Weight;
            if (Math.Abs(u - Math.Round(u)) <= 0.25) near += o.Weight;
        }
        return total > 0 ? near / total : 0;
    }

    private static double FitAt(IReadOnlyList<Onset> onsets, double step, double tolerance)
    {
        var (_, phase) = Coherence(onsets, step);
        double origin = phase / (2 * Math.PI) * step;
        double total = 0, near = 0;
        foreach (var o in onsets)
        {
            double u = (o.Seconds - origin) / step;
            double err = Math.Abs(u - Math.Round(u)) * step;
            total += o.Weight;
            if (err <= tolerance) near += o.Weight;
        }
        return total > 0 ? near / total : 0;
    }

    // FitAt over stretches of a few seconds, each with its own phase, weighted by onsets.
    private static double FitInStretches(IReadOnlyList<Onset> onsets, double step, double tolerance, double seconds)
    {
        double total = 0, near = 0;
        foreach (var g in onsets.GroupBy(o => (int)Math.Floor(o.Seconds / seconds)))
        {
            var part = g.ToList();
            double w = part.Sum(o => o.Weight);
            if (part.Count < 4) continue;
            near += FitAt(part, step, tolerance) * w;
            total += w;
        }
        return total > 0 ? near / total : 0;
    }

    private static (double mag, double phase) Coherence(IReadOnlyList<Onset> onsets, double step)
    {
        Complex sum = Complex.Zero;
        double w = 0;
        foreach (var o in onsets)
        {
            double a = 2 * Math.PI * o.Seconds / step;
            sum += o.Weight * new Complex(Math.Cos(a), Math.Sin(a));
            w += o.Weight;
        }
        return (w > 0 ? sum.Magnitude / w : 0, sum.Phase);
    }

    // Score each possible bar start: strong notes should fall on the downbeat,
    // then on the half bar, then on the other beats.
    private static double[] PhaseScores(List<(int unit, double w)> units, int unitsPerBeat, int upb)
    {
        int bpb = upb / unitsPerBeat;
        int upq = unitsPerBeat;
        var scores = new double[upb];
        for (int p = 0; p < upb; p++)
        {
            double s = 0;
            foreach (var (u, w) in units)
            {
                int pos = ((u - p) % upb + upb) % upb;
                if (pos == 0) s += 3 * w;
                else if (bpb % 2 == 0 && pos == upb / 2) s += 1.5 * w;
                else if (pos % upq == 0) s += 1 * w;
                else s -= 0.25 * w;
            }
            scores[p] = s;
        }
        return scores;
    }

    private static int ChooseBarPhase(List<(int, double)> units, int unitsPerBeat, int upb)
    {
        var scores = PhaseScores(units, unitsPerBeat, upb);
        int best = 0;
        for (int p = 1; p < scores.Length; p++) if (scores[p] > scores[best]) best = p;
        return best;
    }

    /// <summary>The same grid with another meter, and bar lines placed for it.</summary>
    public BeatGrid WithMeter(int beatsPerBar, IEnumerable<(int unit, double weight)> weights, int? barPhase = null, int beatType = 4)
    {
        // Eighth-note meters need a whole number of units per eighth.
        int upq = beatType == 8 && UnitsPerQuarter % 2 == 1 ? UnitsPerQuarter * 2 : UnitsPerQuarter;
        var g = new BeatGrid
        {
            UnitSeconds = UnitSeconds,
            OriginSeconds = OriginSeconds,
            UnitsPerQuarter = upq,
            BeatsPerBar = beatsPerBar,
            BeatType = beatType,
            BarPhase = 0,
            Fit = Fit,
            FrameRate = FrameRate,
            Alternatives = Alternatives,
        };
        int phase = barPhase ?? ChooseBarPhase(weights.ToList(), g.UnitsPerBeat, g.UnitsPerBar);
        return new BeatGrid
        {
            UnitSeconds = g.UnitSeconds, OriginSeconds = g.OriginSeconds, UnitsPerQuarter = g.UnitsPerQuarter,
            BeatsPerBar = g.BeatsPerBar, BeatType = g.BeatType, BarPhase = phase, Fit = g.Fit,
            FrameRate = g.FrameRate, Alternatives = g.Alternatives,
        };
    }
}
