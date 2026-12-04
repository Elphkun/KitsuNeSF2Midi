using System.Numerics;

namespace NsfToMidi.Core.Notation;

/// <summary>A note onset used for beat finding.</summary>
/// <param name="Seconds">When it starts.</param>
/// <param name="Weight">How much it counts: long, loud and bass notes count more.</param>
public readonly record struct Onset(double Seconds, double Weight);

/// <summary>A stretch of a song at one tempo: from grid unit FromUnit (which falls at StartSeconds) on, each unit lasts UnitSeconds.</summary>
public sealed record TempoSection(int FromUnit, double StartSeconds, double UnitSeconds);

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

    /// <summary>
    /// Where the tempo changes, if it does: each section runs from its unit at its own step.
    /// Empty (or one section) means one tempo for the whole song.
    /// </summary>
    public IReadOnlyList<TempoSection> Sections { get; init; } = Array.Empty<TempoSection>();
    public bool HasTempoChanges => Sections.Count > 1;

    private TempoSection SectionAtSeconds(double seconds)
    {
        var s = Sections[0];
        foreach (var x in Sections) { if (x.StartSeconds <= seconds) s = x; else break; }
        return s;
    }

    private TempoSection SectionAtUnit(double unit)
    {
        var s = Sections[0];
        foreach (var x in Sections) { if (x.FromUnit <= unit) s = x; else break; }
        return s;
    }

    public double ToUnits(double seconds) => Swing(LinearUnits(seconds));

    private double LinearUnits(double seconds)
    {
        if (!HasTempoChanges) return (Warp(seconds) - OriginSeconds) / UnitSeconds;
        var s = SectionAtSeconds(seconds);
        return s.FromUnit + (seconds - s.StartSeconds) / s.UnitSeconds;
    }

    /// <summary>When a grid unit (or a fraction of one) falls, in seconds.</summary>
    public double SecondsAt(double unit)
    {
        unit = Unswing(unit);
        if (!HasTempoChanges) return Unwarp(OriginSeconds + unit * UnitSeconds);
        var s = SectionAtUnit(unit);
        return s.StartSeconds + (unit - s.FromUnit) * s.UnitSeconds;
    }

    // ---- Slips ----
    // Some drivers (Maniac Mansion's) run on a whole number of frames per step but now and
    // then hold a step one frame longer, at no steady rate. A fixed grid drifts against that.
    // Slips let the grid follow: the time warp below takes the extra frames out, so the
    // music after a slip lines up with the bars again.

    /// <summary>
    /// The time warp, as knots (real seconds, seconds taken out so far), straight lines
    /// between them. Empty when the grid has no slips.
    /// </summary>
    public IReadOnlyList<(double Seconds, double Offset)> Slips { get; init; } = Array.Empty<(double, double)>();
    public bool HasSlips => Slips.Count > 0;
    /// <summary>How many times the grid stepped to follow the music.</summary>
    public int SlipCount => Slips.Count / 2;

    private double OffsetAt(double t)
    {
        var k = Slips;
        if (k.Count == 0 || t <= k[0].Seconds) return 0;
        if (t >= k[^1].Seconds) return k[^1].Offset;
        int lo = 0, hi = k.Count - 1;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (k[m].Seconds <= t) lo = m; else hi = m; }
        var (t0, o0) = k[lo]; var (t1, o1) = k[hi];
        return t1 <= t0 ? o1 : o0 + (o1 - o0) * (t - t0) / (t1 - t0);
    }

    /// <summary>Real time to time on the even grid (the slips taken out).</summary>
    private double Warp(double t) => HasSlips ? t - OffsetAt(t) : t;

    /// <summary>Even-grid time back to real time.</summary>
    private double Unwarp(double w)
    {
        var k = Slips;
        if (k.Count == 0 || w <= k[0].Seconds - k[0].Offset) return w;
        if (w >= k[^1].Seconds - k[^1].Offset) return w + k[^1].Offset;
        int lo = 0, hi = k.Count - 1;
        while (hi - lo > 1) { int m = (lo + hi) / 2; if (k[m].Seconds - k[m].Offset <= w) lo = m; else hi = m; }
        double w0 = k[lo].Seconds - k[lo].Offset, w1 = k[hi].Seconds - k[hi].Offset;
        double f = w1 <= w0 ? 1 : (w - w0) / (w1 - w0);
        return k[lo].Seconds + f * (k[hi].Seconds - k[lo].Seconds);
    }

    /// <summary>Slips must lift the fit by this much to be used.</summary>
    public const double MinSlipGain = 0.02;
    /// <summary>At most one slip per this many beats on average; more means the step itself is fractional.</summary>
    public const double MinBeatsPerSlip = 1.0;

    /// <summary>
    /// If the music runs on a whole number of frames per step with a stray extra (or missing)
    /// frame here and there, the grid on that whole step with slips that follow the strays.
    /// Otherwise this grid.
    /// </summary>
    public BeatGrid WithSlips(IReadOnlyList<Onset> onsets)
    {
        if (HasTempoChanges || HasSwing || HasTriplets || HasSlips || StraightStep != 1 || onsets.Count < 16) return this;
        double step = UnitFrames;
        int si = (int)Math.Round(step);
        if (si < 3 || Math.Abs(step - si) > 0.25) return this;

        // Onsets in frames, merged where channels start together.
        var byFrame = new SortedDictionary<double, double>();
        foreach (var o in onsets)
        {
            double f = Math.Round(o.Seconds * FrameRate * 4) / 4;
            byFrame[f] = byFrame.GetValueOrDefault(f) + o.Weight;
        }
        var fr = byFrame.Keys.ToArray();
        var wt = byFrame.Values.ToArray();

        double Res(double f, double origin) { double x = f - origin; return x - si * Math.Round(x / si); }

        // Where the even grid starts: the phase that fits the opening best.
        double origin = 0, bestScore = -1;
        int head = Math.Min(fr.Length, 48);
        for (double ph = 0; ph < si; ph += 0.25)
        {
            double sc = 0;
            for (int i = 0; i < head; i++) if (Math.Abs(Res(fr[i], ph)) <= 0.5) sc += wt[i];
            if (sc > bestScore + 1e-9) { bestScore = sc; origin = ph; }
        }

        // Walk the onsets. When one lands off the grid by a frame or so and the next few
        // agree with it, step the grid there.
        var knots = new List<(double, double)>();
        double offset = 0;
        const int Look = 4, Need = 2;
        for (int i = 0; i < fr.Length; i++)
        {
            double r = Res(fr[i], origin + offset);
            if (Math.Abs(r) < 0.75 || Math.Abs(r) > si / 3.0) continue;
            double d = Math.Round(r * 4) / 4;
            int better = 0, worse = 0;
            for (int j = i + 1; j < fr.Length && j <= i + Look; j++)
            {
                double now = Math.Abs(Res(fr[j], origin + offset)), then = Math.Abs(Res(fr[j], origin + offset + d));
                if (then + 0.25 < now) better++; else if (now + 0.25 < then) worse++;
            }
            if (better < Need || better <= worse) continue;
            double a = i > 0 ? fr[i - 1] : fr[i] - 1;
            knots.Add((a / FrameRate, offset / FrameRate));
            offset += d;
            knots.Add((fr[i] / FrameRate, offset / FrameRate));
        }
        if (knots.Count == 0) return this;

        BeatGrid Make(double fit) => new()
        {
            UnitSeconds = si / FrameRate, OriginSeconds = origin / FrameRate, UnitsPerQuarter = UnitsPerQuarter,
            BeatsPerBar = BeatsPerBar, BeatType = BeatType, BarPhase = BarPhase, Fit = fit, FrameRate = FrameRate,
            Alternatives = Alternatives, Slips = knots,
        };
        double fit = GridFit(onsets, Make(0));
        double beats = (fr[^1] - fr[0]) / (si * UnitsPerQuarter);
        if (fit < Fit + MinSlipGain || beats / (knots.Count / 2) < MinBeatsPerSlip) return this;
        return Make(fit);
    }

    // ---- Swing ----
    // A swung song plays each pair of notes long-short (e.g. 7 frames + 3) instead of even.
    // It is written as even notes with a "Swing" marking: the grid stretches the first half
    // of each pair and squeezes the second, so the late note lands on the half-way point.

    /// <summary>Units in one swung pair (e.g. 2 = two sixteenths); 0 when the song isn't swung.</summary>
    public int SwingSpan { get; init; }
    /// <summary>Where the second note of a pair really falls, as a share of the pair (0.5 = even, 0.67 = triplet feel).</summary>
    public double SwingRatio { get; init; } = 0.5;
    /// <summary>Where a swung pair really starts, in linear units (can fall between units).</summary>
    public double SwingAnchor { get; init; }
    /// <summary>The written unit of that pair start.</summary>
    public int SwingBase => (int)Math.Round(SwingAnchor);
    public bool HasSwing => SwingSpan > 0;
    /// <summary>The note value of a swung note, e.g. "16th".</summary>
    public string SwingNoteName => (SwingSpan / 2.0 / UnitsPerQuarter) switch { 1 => "quarter", 0.5 => "8th", 0.25 => "16th", 0.125 => "32nd", _ => "note" };

    /// <summary>From real (linear) units to written units: the late note of each pair moves to the half-way point.</summary>
    private double Swing(double lin)
    {
        if (!HasSwing) return lin;
        double rel = lin - SwingAnchor;
        double pair = Math.Floor(rel / SwingSpan);
        double f = rel / SwingSpan - pair;
        double w = f < SwingRatio ? f / SwingRatio * 0.5 : 0.5 + (f - SwingRatio) / (1 - SwingRatio) * 0.5;
        return SwingBase + (pair + w) * SwingSpan;
    }

    /// <summary>From written units back to real (linear) units, e.g. for timing the quantized MIDI.</summary>
    public double Unswing(double unit)
    {
        if (!HasSwing) return unit;
        double rel = unit - SwingBase;
        double pair = Math.Floor(rel / SwingSpan);
        double w = rel / SwingSpan - pair;
        double f = w < 0.5 ? w * 2 * SwingRatio : SwingRatio + (w - 0.5) * 2 * (1 - SwingRatio);
        return SwingAnchor + (pair + f) * SwingSpan;
    }

    /// <summary>
    /// If the off-beat notes of the grid's pairs (of two or four units) mostly come late, at a
    /// steady long-short ratio, the same grid written swung. Otherwise this grid.
    /// </summary>
    public BeatGrid WithSwing(IReadOnlyList<Onset> onsets)
    {
        if (HasSwing || HasTriplets || StraightStep != 1 || onsets.Count == 0) return this;
        var lin = onsets.Select(o => (u: LinearUnits(o.Seconds), o.Weight)).ToList();
        double total = onsets.Sum(o => o.Weight);
        BeatGrid? best = null;
        foreach (int span in new[] { 2, 4 })
        {
            // Swung eighths or sixteenths: a pair is at most a beat, and at least an eighth
            // (32nd-note "swing" is just a driver rounding its rows to whole frames).
            if (span > UnitsPerQuarter || span * 2 < UnitsPerQuarter) continue;
            for (int a = 0; a < span; a++)
            {
                // The pair starts where the on-beat notes really fall (the grid's origin can sit a
                // little off them when the late notes pull it).
                double sum = 0, sw = 0;
                foreach (var (u, w) in lin)
                {
                    double f = (u - a) / span; f -= Math.Round(f);
                    if (Math.Abs(f) <= 0.2) { sum += f * w; sw += w; }
                }
                double anchor = a + (sw > 0 ? sum / sw * span : 0);
                // Where the notes fall inside a pair: near the start, half way, or late.
                double even = 0, early = 0;
                var late = new List<(double f, double w)>();
                foreach (var (u, w) in lin)
                {
                    double f = (u - anchor) / span; f -= Math.Floor(f);
                    if (Math.Abs(f - 0.5) <= 0.04) even += w;
                    else if (f > 0.55 && f < 0.8) late.Add((f, w));
                    else if (f > 0.2 && f < 0.45) early += w;
                }
                double lateW = late.Sum(x => x.w);
                // Swing has notes on the beat and late, little else: notes a third of the way in
                // as well mean triplets, and many even ones mean the late notes are something else.
                if (late.Count < 8 || lateW < MinSwingShare * total || lateW < 2 * even || early > 0.5 * lateW) continue;
                // The ratio: the weighted median of the late notes.
                late.Sort((a, b) => a.f.CompareTo(b.f));
                double acc = 0, ratio = late[^1].f;
                foreach (var (f, w) in late) { acc += w; if (acc >= lateW / 2) { ratio = f; break; } }
                var g = With(swingSpan: span, swingRatio: ratio, swingAnchor: anchor, fit: 0);
                double fit = GridFit(onsets, g);
                if (best == null || fit > best.Fit) best = g.With(fit: fit);
            }
        }
        if (best == null) return this;
        // Either it puts notes on the grid that weren't, or the swing is clear enough to hear
        // even though the straight grid already catches the late notes.
        bool helps = best.Fit - Fit >= MinTripletGain && best.Fit - Fit >= MinMisfitCut * (1 - Fit);
        bool audible = best.SwingRatio >= AudibleSwing && best.Fit >= Fit;
        return helps || audible ? best : this;
    }

    /// <summary>A long-short ratio from here on (about 7:5) is swing you can hear.</summary>
    public const double AudibleSwing = 0.58;

    /// <summary>Late off-beat notes must carry at least this share of all onset weight to call a song swung.</summary>
    public const double MinSwingShare = 0.08;

    /// <summary>Length of one unit at a unit index, in seconds.</summary>
    public double UnitSecondsAt(double unit) => HasTempoChanges ? SectionAtUnit(unit).UnitSeconds : UnitSeconds;
    /// <summary>Quarter notes per minute at a unit index.</summary>
    public double BpmAt(double unit) => 60.0 / (UnitSecondsAt(unit) * UnitsPerQuarter);
    /// <summary>Counted beats per minute at a unit index.</summary>
    public double BeatBpmAt(double unit) => IsCompound ? BpmAt(unit) / 1.5 : BpmAt(unit);

    // ---- Triplets ----
    // A grid with triplets is refined: each quarter has 3 × (straight steps per quarter) units,
    // so both a straight step (StraightStep units) and a triplet step (TripletStep = 2 units)
    // are whole numbers. Each quarter-note beat is either straight or triplet.

    /// <summary>Units per straight grid step (1 on a grid without triplets).</summary>
    public int StraightStep { get; init; } = 1;
    /// <summary>Units per triplet step; 0 when the grid has no triplet beats.</summary>
    public int TripletStep { get; init; }
    /// <summary>A unit where a quarter-note beat starts; beats are counted from here.</summary>
    public int BeatAnchor { get; init; }
    /// <summary>Beats (counted in quarters from BeatAnchor) written as triplets.</summary>
    public IReadOnlySet<int> TripletBeats { get; init; } = new HashSet<int>();
    public bool HasTriplets => TripletBeats.Count > 0;
    /// <summary>Units per quarter of the straight grid (what the step is called as a note value).</summary>
    public int StraightUnitsPerQuarter => UnitsPerQuarter / StraightStep;
    /// <summary>The straight grid step in frames (the "grid step" the user sees and sets).</summary>
    public double StepFrames => UnitFrames * StraightStep;

    /// <summary>The quarter-note beat a unit falls in (counted from BeatAnchor).</summary>
    public int BeatIndex(double unit) => (int)Math.Floor((unit - BeatAnchor) / UnitsPerQuarter);
    public int BeatStart(int beat) => BeatAnchor + beat * UnitsPerQuarter;
    public bool IsTripletBeat(int beat) => TripletBeats.Contains(beat);
    /// <summary>The grid step (in units) inside the beat holding this unit.</summary>
    public int StepAt(double unit) => HasTriplets && IsTripletBeat(BeatIndex(unit)) ? TripletStep : StraightStep;
    /// <summary>Length of the grid step at a unit index, in seconds.</summary>
    public double StepSecondsAt(double unit) => UnitSecondsAt(unit) * StepAt(unit);

    /// <summary>Snap a position in units to the grid: triplet steps in triplet beats, straight steps elsewhere.</summary>
    public int Snap(double u)
    {
        if (StraightStep == 1 && !HasTriplets) return (int)Math.Round(u);
        int beat = BeatIndex(u);
        int b0 = BeatStart(beat);
        int step = IsTripletBeat(beat) ? TripletStep : StraightStep;
        return b0 + (int)Math.Round((u - b0) / step) * step;
    }

    public int Quantize(double seconds) => Snap(ToUnits(seconds));

    /// <summary>Whether an onset sits well on the grid (within a quarter of the local step).</summary>
    public bool IsOnGrid(double seconds)
    {
        double u = ToUnits(seconds);
        return Math.Abs(u - Snap(u)) <= 0.25 * StepAt(u);
    }

    /// <summary>A copy listing other steps worth trying.</summary>
    public BeatGrid WithAlternatives(IReadOnlyList<(double Frames, double Fit)> alternatives) => With(alternatives: alternatives);

    /// <summary>A copy with other settings (all the rest kept).</summary>
    private BeatGrid With(int? unitsPerQuarter = null, int? beatsPerBar = null, int? beatType = null, int? barPhase = null,
        double? fit = null, IReadOnlyList<TempoSection>? sections = null, IReadOnlyList<(double Frames, double Fit)>? alternatives = null,
        int? swingSpan = null, double? swingRatio = null, double? swingAnchor = null) => new()
    {
        UnitSeconds = UnitSeconds, OriginSeconds = OriginSeconds, UnitsPerQuarter = unitsPerQuarter ?? UnitsPerQuarter,
        BeatsPerBar = beatsPerBar ?? BeatsPerBar, BeatType = beatType ?? BeatType, BarPhase = barPhase ?? BarPhase,
        Fit = fit ?? Fit, FrameRate = FrameRate, Alternatives = alternatives ?? Alternatives, Sections = sections ?? Sections,
        StraightStep = StraightStep, TripletStep = TripletStep, BeatAnchor = BeatAnchor, TripletBeats = TripletBeats,
        SwingSpan = swingSpan ?? SwingSpan, SwingRatio = swingRatio ?? SwingRatio, SwingAnchor = swingAnchor ?? SwingAnchor,
        Slips = Slips,
    };

    /// <summary>
    /// Look for beats whose notes sit on triplet positions rather than the straight grid, and
    /// if there are some, return a refined grid where those beats are triplets. Onsets that
    /// sit on both grids (the beat itself, the half beat) say nothing; a beat becomes a triplet
    /// when the onsets that only fit triplets outweigh the ones that only fit the straight grid.
    /// </summary>
    public BeatGrid WithTriplets(IReadOnlyList<Onset> onsets)
    {
        if (HasTriplets || HasSwing || StraightStep != 1 || onsets.Count == 0) return this;
        int upq = UnitsPerQuarter;
        int sq = Math.Max(upq, 4);            // triplets of sixteenths (or finer, on a finer grid)
        int r = 3 * sq;                       // refined units per quarter
        int ss = r / upq, ts = 2, cs = r / sq;
        var sections = Sections.Select(x => new TempoSection(x.FromUnit * ss, x.StartSeconds, x.UnitSeconds / ss)).ToList();
        BeatGrid Make(int anchor, IReadOnlySet<int> triplets, double fit) => new()
        {
            UnitSeconds = UnitSeconds / ss, OriginSeconds = OriginSeconds, UnitsPerQuarter = r, BeatsPerBar = BeatsPerBar,
            BeatType = BeatType, BarPhase = BarPhase * ss, Fit = fit, FrameRate = FrameRate, Alternatives = Alternatives,
            Sections = sections, StraightStep = ss, TripletStep = ts, BeatAnchor = anchor, TripletBeats = triplets,
            Slips = Slips,
        };
        var fine = Make(0, new HashSet<int>(), Fit);
        var units = onsets.Select(o => (u: fine.ToUnits(o.Seconds), o.Weight)).ToList();

        // Where the beat falls isn't certain (the bar phase is a guess at this point), so try
        // each straight step as the beat; the one matching the bar phase wins ties.
        BeatGrid? best = null;
        int phase = ((BarPhase % upq) + upq) % upq;
        foreach (int k in Enumerable.Range(0, upq).OrderBy(k => k == phase ? 0 : 1))
        {
            int anchor = k * ss;
            // Straight and triplet points differ by at least one refined unit when they aren't the same point.
            const double Tol = 0.45;
            var vote = new Dictionary<int, (double t, double s)>();
            foreach (var (u, w) in units)
            {
                double v = u - anchor;
                // Straight positions are judged at sixteenths at least, so plain sixteenths vote straight.
                double sp = Math.Round(v / cs) * cs, tp = Math.Round(v / ts) * ts;
                bool onS = Math.Abs(v - sp) <= Tol, onT = Math.Abs(v - tp) <= Tol;
                if (onS == onT) continue;
                int beat = (int)Math.Floor((onT ? tp : sp) / r);
                vote.TryGetValue(beat, out var x);
                vote[beat] = onT ? (x.t + w, x.s) : (x.t, x.s + w);
            }
            var triplets = vote.Where(kv => kv.Value.t > kv.Value.s).Select(kv => kv.Key).ToHashSet();
            if (triplets.Count < MinTripletBeats) continue;
            var g = Make(anchor, triplets, 0);
            double fit = GridFit(onsets, g);
            if (best == null || fit > best.Fit + 1e-9) best = Make(anchor, triplets, fit);
        }
        // Worth it only if triplets explain a good share of the notes that were off the grid.
        if (best == null || best.Fit - Fit < MinTripletGain || (best.Fit - Fit) < MinMisfitCut * (1 - Fit)) return this;
        return best;
    }

    /// <summary>Fewest triplet beats worth writing triplets for.</summary>
    public const int MinTripletBeats = 2;
    /// <summary>Triplets must raise the fit by at least this much...</summary>
    public const double MinTripletGain = 0.01;
    /// <summary>...and put this share of the off-grid onset weight on the grid.</summary>
    public const double MinMisfitCut = 0.2;

    /// <summary>Share of onset weight within a quarter step of the grid (triplet-aware).</summary>
    public static double GridFit(IReadOnlyList<Onset> onsets, BeatGrid g)
    {
        double total = 0, near = 0;
        foreach (var o in onsets)
        {
            total += o.Weight;
            if (g.IsOnGrid(o.Seconds)) near += o.Weight;
        }
        return total > 0 ? near / total : 0;
    }

    /// <summary>The bar start at or before a unit index.</summary>
    public int BarStartAtOrBefore(int unit)
    {
        int rel = unit - BarPhase;
        int bars = (int)Math.Floor(rel / (double)UnitsPerBar);
        return BarPhase + bars * UnitsPerBar;
    }

    public override string ToString() =>
        $"{BeatBpm:F1} BPM{(IsCompound ? " (dotted quarter)" : "")}, {Meter}, unit = {StepFrames:F3} frames (1/{StraightUnitsPerQuarter * 4} note){(HasTriplets ? $", triplets in {TripletBeats.Count} beats" : "")}{(HasSwing ? $", swing {SwingNoteName}s {SwingRatio:P0}" : "")}{(HasSlips ? $", follows {SlipCount} timing slips" : "")}, fit {Fit:P0}";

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

        // A song whose tempo changes (Marble Madness song 5 speeds up all the way through)
        // fits no single step. Find the step in short stretches and join them into sections.
        IReadOnlyList<TempoSection> sections = Array.Empty<TempoSection>();
        if (unitFrames == null && QuarterUnitFit(onsets, unit) < 0.85)
        {
            var map = TempoMap(onsets, frame);
            if (map != null)
            {
                var test = new BeatGrid { UnitSeconds = map[0].UnitSeconds, OriginSeconds = map[0].StartSeconds, UnitsPerQuarter = 4, BeatsPerBar = 4, BarPhase = 0, Fit = 0, Sections = map };
                if (FitOf(onsets, test) >= QuarterUnitFit(onsets, unit) + 0.1)
                {
                    sections = map; unit = map[0].UnitSeconds; origin = map[0].StartSeconds;
                }
            }
        }

        // Choose a note value for the unit that gives a sensible tempo (60-200 BPM).
        int upq = unitsPerQuarter ?? 4;
        if (unitsPerQuarter == null)
        {
            double bpm(int u) => 60.0 / (unit * u);
            while (bpm(upq) > 200 && upq < 16) upq *= 2;
            while (bpm(upq) < 60 && upq > 1) upq /= 2;
        }

        var shape = new BeatGrid
        {
            UnitSeconds = unit, OriginSeconds = origin, UnitsPerQuarter = upq, BeatsPerBar = 4,
            BarPhase = 0, Fit = 0, FrameRate = frameRate, Sections = sections,
        };
        var units = onsets.Select(o => (shape.Quantize(o.Seconds), o.Weight)).ToList();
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
            // Fit: share of onset weight within a quarter unit of the grid.
            Fit = FitOf(onsets, shape),
            FrameRate = frameRate,
            Alternatives = alternatives,
            Sections = sections,
        };
    }

    private static double FitOf(IReadOnlyList<Onset> onsets, BeatGrid g)
    {
        double total = 0, near = 0;
        foreach (var o in onsets)
        {
            double u = g.ToUnits(o.Seconds);
            total += o.Weight;
            if (Math.Abs(u - Math.Round(u)) <= 0.25) near += o.Weight;
        }
        return total > 0 ? near / total : 0;
    }

    /// <summary>Window length and hop for finding the local step, in seconds.</summary>
    private const double MapWindow = 8, MapHop = 4;

    /// <summary>
    /// Sections of steady tempo, or null if the tempo doesn't change. The step is found in
    /// overlapping windows (each one following on from the last, so a slow ramp isn't read
    /// as a jump to a multiple), neighbouring windows with the same step are joined, and each
    /// boundary goes where the onsets switch from one grid to the next.
    /// </summary>
    private static List<TempoSection>? TempoMap(IReadOnlyList<Onset> onsets, double frame)
    {
        var sorted = onsets.OrderBy(o => o.Seconds).ToList();
        double t0 = sorted[0].Seconds, t1 = sorted[^1].Seconds;
        if (t1 - t0 < 3 * MapWindow) return null;

        var windows = new List<(double from, double to, double step)>();
        double? prev = null;
        for (double w = t0; w + MapWindow / 2 < t1; w += MapHop)
        {
            var part = sorted.Where(o => o.Seconds >= w && o.Seconds < w + MapWindow).ToList();
            if (part.Count < 12) continue;
            var scan = new List<(double s, double score)>();
            for (double f = 2.5; f <= 32; f += 0.02)
            {
                double tol = Math.Max(0.75, 0.2 * f);
                double chance = Math.Min(0.99, 2 * tol / f);
                scan.Add((f * frame, (FitAt(part, f * frame, tol * frame) - chance) / (1 - chance)));
            }
            double best = scan.Max(x => x.score);
            double pick = prev is double p
                ? scan.Where(x => x.score >= best - 0.05).OrderBy(x => Math.Abs(Math.Log(x.s / p))).First().s
                : scan.Where(x => x.score >= best - 0.01).Max(x => x.s);
            pick = Refine(part, pick, frame);
            windows.Add((w, w + MapWindow, pick));
            prev = pick;
        }
        if (windows.Count < 3) return null;

        // Join neighbours within 1.5 % of each other; drop lone windows that straddle a change.
        var groups = new List<List<(double from, double to, double step)>>();
        foreach (var w in windows)
        {
            if (groups.Count > 0 && Math.Abs(w.step / groups[^1][0].step - 1) <= 0.015) groups[^1].Add(w);
            else groups.Add(new() { w });
        }
        groups = groups.Where((g, i) => g.Count >= 2 || i == 0 || i == groups.Count - 1).ToList();
        for (int i = groups.Count - 1; i > 0; i--)
            if (Math.Abs(groups[i][0].step / groups[i - 1][0].step - 1) <= 0.015) { groups[i - 1].AddRange(groups[i]); groups.RemoveAt(i); }
        if (groups.Count < 2) return null;

        // Each group's step and phase from the onsets only it covers.
        var steady = new List<(double from, double to, double step, double origin)>();
        for (int i = 0; i < groups.Count; i++)
        {
            double from = i == 0 ? t0 - 1 : groups[i][0].from + MapHop;
            double to = i == groups.Count - 1 ? t1 + 1 : groups[i][^1].to - MapHop;
            var core = sorted.Where(o => o.Seconds >= from && o.Seconds < Math.Max(to, from + MapHop)).ToList();
            if (core.Count < 8) core = sorted.Where(o => o.Seconds >= groups[i][0].from && o.Seconds < groups[i][^1].to).ToList();
            double step = Refine(core, groups[i].Average(x => x.step), frame);
            double origin = Coherence(core, step).phase / (2 * Math.PI) * step;
            steady.Add((groups[i][0].from, groups[i][^1].to, step, origin));
        }

        // Boundaries: the onset where switching grids fits best.
        static double Err(double t, double step, double origin)
        {
            double u = (t - origin) / step;
            return Math.Abs(u - Math.Round(u)) <= 0.25 ? 1 : 0;
        }
        var cuts = new List<double>();
        for (int i = 1; i < steady.Count; i++)
        {
            var a = steady[i - 1]; var b = steady[i];
            double lo = Math.Max(cuts.Count > 0 ? cuts[^1] : t0, Math.Min(a.to, b.from) - MapHop);
            double hi = Math.Max(a.to, b.from) + MapHop;
            var span = sorted.Where(o => o.Seconds >= lo && o.Seconds <= hi).ToList();
            double bestCut = b.from, bestScore = -1;
            foreach (var c in span)
            {
                double sc = span.Sum(o => o.Weight * (o.Seconds < c.Seconds ? Err(o.Seconds, a.step, a.origin) : Err(o.Seconds, b.step, b.origin)));
                if (sc > bestScore) { bestScore = sc; bestCut = c.Seconds; }
            }
            cuts.Add(bestCut);
        }

        // Chain the sections so unit numbers carry on across each change.
        var first = steady[0];
        double o0 = first.origin - Math.Ceiling((first.origin - t0) / first.step) * first.step;
        var result = new List<TempoSection> { new(0, o0, first.step) };
        for (int i = 1; i < steady.Count; i++)
        {
            var prevSec = result[^1];
            double cut = cuts[i - 1];
            // The first unit of the new section: the new grid's line at (or just before) the cut.
            var b = steady[i];
            double m = Math.Floor((cut - b.origin) / b.step + 0.25);
            double start = b.origin + m * b.step;
            int fromUnit = (int)Math.Round(prevSec.FromUnit + (start - prevSec.StartSeconds) / prevSec.UnitSeconds);
            if (fromUnit <= prevSec.FromUnit) continue;
            result.Add(new TempoSection(fromUnit, start, b.step));
        }
        if (result.Count < 2) return null;
        // A jump by 2, 3/2, 4/3 or 3 (either way) is the same tempo in other note values:
        // half time, triplets, double time. Those are written as notes, not tempo changes.
        static bool Simple(double r) => new[] { 2.0, 1.5, 4.0 / 3, 3.0 }.Any(x => Math.Abs(r / x - 1) < 0.03 || Math.Abs(r * x - 1) < 0.03);
        for (int i = 1; i < result.Count; i++)
            if (Simple(result[i].UnitSeconds / result[i - 1].UnitSeconds)) return null;
        return result;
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

    private static int ChooseBarPhase(List<(int, double)> units, int unitsPerBeat, int upb, int stride = 1, int offset = 0)
    {
        var scores = PhaseScores(units, unitsPerBeat, upb);
        int best = -1;
        for (int p = 0; p < scores.Length; p++)
            if (((p - offset) % stride + stride) % stride == 0 && (best < 0 || scores[p] > scores[best])) best = p;
        return Math.Max(best, 0);
    }

    /// <summary>
    /// Move each tempo change to the nearest bar line (within half a bar). Near a change both
    /// tempos put their lines in almost the same places, so where exactly the onsets switch
    /// is uncertain by a few steps; a driver almost always changes tempo at a bar line.
    /// The new tempo's grid is kept as it was; only the stretch between the old and the new
    /// change point moves to the other tempo.
    /// </summary>
    public BeatGrid SnapTempoChangesToBars()
    {
        if (!HasTempoChanges) return this;
        int upb = UnitsPerBar;
        var list = new List<TempoSection> { Sections[0] };
        for (int i = 1; i < Sections.Count; i++)
        {
            var s = Sections[i];
            int k = (int)Math.Round((s.FromUnit - BarPhase) / (double)upb);
            int target = BarPhase + k * upb;
            if (Math.Abs(target - s.FromUnit) * 2 > upb || target <= list[^1].FromUnit
                || (i + 1 < Sections.Count && target >= Sections[i + 1].FromUnit)) { list.Add(s); continue; }
            list.Add(new TempoSection(target, s.StartSeconds + (target - s.FromUnit) * s.UnitSeconds, s.UnitSeconds));
        }
        return With(sections: list);
    }

    /// <summary>The same grid with another meter, and bar lines placed for it.</summary>
    public BeatGrid WithMeter(int beatsPerBar, IEnumerable<(int unit, double weight)> weights, int? barPhase = null, int beatType = 4)
    {
        // Eighth-note meters need a whole number of units per eighth (a refined grid always has one).
        int upq = beatType == 8 && UnitsPerQuarter % 2 == 1 ? UnitsPerQuarter * 2 : UnitsPerQuarter;
        var g = With(unitsPerQuarter: upq, beatsPerBar: beatsPerBar, beatType: beatType, barPhase: 0);
        // With triplets, bars start on a beat so no triplet is cut by a bar line.
        int stride = HasTriplets ? UnitsPerQuarter : 1;
        int phase = barPhase ?? ChooseBarPhase(weights.ToList(), g.UnitsPerBeat, g.UnitsPerBar, stride, BeatAnchor);
        return g.With(barPhase: phase);
    }
}
