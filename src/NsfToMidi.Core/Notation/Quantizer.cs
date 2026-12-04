using NsfToMidi.Core.Conversion;

namespace NsfToMidi.Core.Notation;

/// <summary>How a note's pitch moves, written as a jazz-style articulation.</summary>
public enum PitchShape
{
    None,
    /// <summary>Slides up into the note.</summary>
    Scoop,
    /// <summary>Drops down into the note.</summary>
    Plop,
    /// <summary>Falls away at the end (a downward sweep).</summary>
    Falloff,
    /// <summary>Rises at the end (an upward sweep).</summary>
    Doit,
}

/// <summary>A note (or chord) on the grid.</summary>
public sealed class QNote
{
    public required int Start { get; set; }
    public required int Length { get; set; }
    /// <summary>MIDI keys; more than one makes a chord.</summary>
    public required List<int> Keys { get; init; }
    public int Volume { get; init; }
    public PitchShape Shape { get; init; }
    /// <summary>The upper note of a trill on this note, if it is one.</summary>
    public int? TrillUpper { get; init; }
    /// <summary>Grace notes played just before this one.</summary>
    public List<int> Grace { get; } = new();
    public int End => Start + Length;
}

public sealed class QPart
{
    public required string Name { get; init; }
    public bool IsDrums { get; init; }
    public int MidiChannel { get; init; }
    public int Program { get; init; }
    /// <summary>Staff layout; Auto picks from the range when the score is written.</summary>
    public StaffMode Staff { get; set; } = StaffMode.Auto;
    public List<QNote> Notes { get; } = new();
}

public sealed class QSong
{
    public required string Title { get; init; }
    public string Composer { get; init; } = "";
    public required BeatGrid Grid { get; init; }
    public List<QPart> Parts { get; } = new();
    /// <summary>Key signature in fifths (-7..7, negative = flats).</summary>
    public int KeyFifths { get; set; }
    public bool KeyIsMinor { get; set; }
    /// <summary>Repetition score per bar length in beats, when the meter was sensed.</summary>
    public IReadOnlyDictionary<int, double>? MeterScores { get; init; }
    /// <summary>Notes that didn't sit well on the grid, for the summary.</summary>
    public int OffGridNotes { get; set; }

    /// <summary>Unit where a forward repeat sign goes (always a bar line), when the loop fits whole bars.</summary>
    public int? RepeatStartUnit { get; set; }
    /// <summary>Unit where the backward repeat sign goes (a bar line); the score stops here.</summary>
    public int? RepeatEndUnit { get; set; }
    /// <summary>Where the written music stops, if it was cut (at the loop end or the song's end).</summary>
    public int? EndUnit { get; set; }
    /// <summary>Text at the end, e.g. "Loops back to bar 5", when the loop doesn't fit repeat signs.</summary>
    public string? EndText { get; set; }
    /// <summary>The song ends rather than loops: finish with a final bar line.</summary>
    public bool FinalBarline { get; set; }

    /// <summary>The unit where bar 1 starts (the bar holding the first note).</summary>
    public int FirstBarUnit => Grid.BarStartAtOrBefore(Parts.SelectMany(p => p.Notes).Select(n => n.Start).DefaultIfEmpty(0).Min());
    /// <summary>Bar number (from 1) that a unit falls in.</summary>
    public int BarNumber(int unit) => (Grid.BarStartAtOrBefore(unit) - FirstBarUnit) / Grid.UnitsPerBar + 1;
}

/// <summary>
/// Turns extracted notes into notation-ready notes: on a grid, monophonic per channel,
/// with performance detail (vibrato, envelopes) dropped and sweeps written as articulations.
/// </summary>
public static class Quantizer
{
    public sealed class Options
    {
        public double? UnitFrames { get; init; }
        public int? UnitsPerQuarter { get; init; }
        public int? BeatsPerBar { get; init; }
        /// <summary>Bottom number of a forced time signature (4 or 8). Only used with BeatsPerBar.</summary>
        public int BeatType { get; init; } = 4;
        public int? BarPhase { get; init; }
        public ArpeggioStyle Arpeggios { get; init; } = ArpeggioStyle.Chord;
        /// <summary>Write fast two-note warbles as one note with a trill mark, instead of every note.</summary>
        public bool Trills { get; init; } = true;
        /// <summary>Write triplets in beats whose notes fall on triplet positions.</summary>
        public bool Triplets { get; init; } = true;
        /// <summary>Write swung (long-short) pairs as even notes with a "Swing" marking.</summary>
        public bool Swing { get; init; } = true;
        /// <summary>Let the grid follow a driver that now and then holds a step a frame longer.</summary>
        public bool Slips { get; init; } = true;
    }

    /// <summary>How much better half the step (with triplets) must fit to replace the detected step.</summary>
    public const double HalfStepGain = 0.05;
    /// <summary>How much worse swing may fit than triplets and still be chosen (it is easier to read).</summary>
    public const double SwingPreference = 0.01;

    public static QSong Quantize(SongNotes song, string title, string composer = "", Options? options = null)
    {
        options ??= new Options();
        // Trills first: a warble of tiny notes would otherwise pull the grid down to its speed.
        var trills = new Dictionary<ExtractedNote, int>();
        var tonal = song.Tonal.Select(ch => options.Trills ? ch with { Notes = CollapseTrills(ch.Notes, trills) } : ch).ToList();

        var onsets = CollectOnsets(tonal, song.Drums);
        var grid = BeatGrid.Detect(onsets, song.FrameRate,
            options.UnitFrames, options.UnitsPerQuarter, null, options.BarPhase);
        grid = grid.SnapTempoChangesToBars();
        var detected = grid;
        if (options.Slips) grid = grid.WithSlips(onsets);
        // Triplets are per quarter-note beat, so a forced meter must be whole quarters.
        bool quarterMeter = options.BeatsPerBar == null || options.BeatsPerBar.Value * 4 % options.BeatType == 0;

        // A step that's really two (straight sixteenths plus triplets, swung notes or slips
        // between them) can look like one coarse step with notes off it, so half the step is
        // tried too; it has to fit clearly better.
        BeatGrid? half = null;
        if (options.UnitFrames == null && options.UnitsPerQuarter == null && !grid.HasTempoChanges && grid.Fit < 0.9
            && detected.UnitFrames / 2 >= 2.5)
        {
            half = BeatGrid.Detect(onsets, song.FrameRate, detected.UnitFrames / 2, null, null, options.BarPhase).WithAlternatives(grid.Alternatives);
            if (options.Slips)
            {
                var slipped = half.WithSlips(onsets);
                if (slipped.HasSlips && slipped.Fit >= grid.Fit + HalfStepGain) { grid = slipped; half = null; }
                else half = slipped;
            }
        }
        if ((options.Triplets && quarterMeter) || options.Swing)
        {
            BeatGrid Best(Func<BeatGrid, BeatGrid> refine, Func<BeatGrid, bool> took)
            {
                var g = refine(grid);
                if (half != null)
                {
                    var h = refine(half);
                    if (took(h) && h.Fit >= g.Fit + HalfStepGain) g = h;
                }
                return g;
            }
            var triplets = options.Triplets && quarterMeter ? Best(g => g.WithTriplets(onsets), g => g.HasTriplets) : grid;
            var swing = options.Swing ? Best(g => g.WithSwing(onsets), g => g.HasSwing) : grid;
            // Swing reads more easily than a page of triplets, so it wins unless triplets fit clearly better.
            grid = swing.HasSwing && swing.Fit >= triplets.Fit - SwingPreference ? swing : triplets;
        }

        int offGrid = 0;
        var parts = new List<QPart>();
        foreach (var ch in tonal)
        {
            if (ch.Notes.Count == 0) continue; // e.g. Akumajou Densetsu never uses the triangle
            var part = new QPart { Name = ch.Name, MidiChannel = ch.MidiChannel, Program = ch.Program };
            part.Notes.AddRange(QuantizeTonal(ch.Notes, grid, options.Arpeggios, trills, ref offGrid));
            parts.Add(part);
        }
        foreach (var d in song.Drums)
        {
            if (d.Hits.Count == 0) continue;
            var part = new QPart { Name = d.Name, IsDrums = true, MidiChannel = 9 };
            part.Notes.AddRange(QuantizeDrums(d.Hits, grid));
            parts.Add(part);
        }

        // Sense the meter from how the music repeats, then place bar lines for it.
        MeterFinder.Result? meter = null;
        int? barPhase = options.BarPhase * grid.StraightStep;   // given in grid steps
        var weights = parts.SelectMany(p => p.Notes.Select(n =>
            (n.Start, Math.Min(n.Length, grid.UnitsPerQuarter * 2) * (0.5 + n.Volume / 15.0) * (p.Name == "Triangle" ? 1.5 : 1)))).ToList();
        if (options.BeatsPerBar == null)
        {
            meter = MeterFinder.Find(parts, grid.UnitsPerQuarter);
            grid = grid.WithMeter(meter.BeatsPerBar, weights, barPhase);
        }
        else grid = grid.WithMeter(options.BeatsPerBar.Value, weights, barPhase, options.BeatType);

        var q = new QSong { Title = title, Composer = composer, Grid = grid, MeterScores = meter?.Scores };
        q.Parts.AddRange(parts);
        q.OffGridNotes = offGrid;

        (q.KeyFifths, q.KeyIsMinor) = KeyFinder.Find(q.Parts.Where(p => !p.IsDrums).SelectMany(p => p.Notes));
        return q;
    }

    /// <summary>
    /// Finds trills: four or more back-to-back short notes alternating between two pitches a
    /// semitone or tone apart. Each becomes one note (the lower pitch) for its whole length;
    /// <paramref name="trills"/> records the upper pitch.
    /// </summary>
    public static List<ExtractedNote> CollapseTrills(List<ExtractedNote> notes, Dictionary<ExtractedNote, int> trills)
    {
        const double MaxNote = 0.1, MaxGap = 0.02;
        var result = new List<ExtractedNote>();
        int i = 0;
        while (i < notes.Count)
        {
            int j = i;
            while (j + 1 < notes.Count)
            {
                var a = notes[j]; var b = notes[j + 1];
                int step = Math.Abs(b.Key - a.Key);
                bool alternates = step is 1 or 2 && (j == i || b.Key == notes[j - 1].Key);
                if (!alternates || b.Start - a.End > MaxGap || a.End - a.Start > MaxNote || b.End - b.Start > MaxNote) break;
                j++;
            }
            if (j - i + 1 >= 4)
            {
                int lo = Math.Min(notes[i].Key, notes[i + 1].Key), hi = Math.Max(notes[i].Key, notes[i + 1].Key);
                var merged = new ExtractedNote { Start = notes[i].Start, End = notes[j].End, Key = lo, PeakVolume = notes.Skip(i).Take(j - i + 1).Max(n => n.PeakVolume) };
                trills[merged] = hi;
                result.Add(merged);
                i = j + 1;
            }
            else result.Add(notes[i++]);
        }
        return result;
    }

    public static List<Onset> CollectOnsets(List<TonalChannel> tonalChannels, List<DrumChannel> drums)
    {
        var list = new List<Onset>();
        foreach (var ch in tonalChannels)
        {
            bool bass = ch.Name == "Triangle";
            foreach (var n in ch.Notes)
            {
                double dur = n.End - n.Start;
                if (dur < 0.03) continue; // grace notes and arpeggio flicker say little about the beat
                double w = Math.Min(dur, 0.5) * (0.5 + n.PeakVolume / 15.0) * (bass ? 1.5 : 1);
                list.Add(new Onset(n.Start, w));
            }
        }
        foreach (var d in drums)
            foreach (var h in d.Hits)
                list.Add(new Onset(h.Start, h.Key is 35 or 36 ? 0.4 : 0.25));
        return list;
    }

    private static List<QNote> QuantizeTonal(List<ExtractedNote> notes, BeatGrid grid, ArpeggioStyle arpeggios, Dictionary<ExtractedNote, int> trills, ref int offGrid)
    {
        // Group notes by the grid unit they start on.
        var groups = new SortedDictionary<int, List<ExtractedNote>>();
        foreach (var n in notes)
        {
            int k = grid.Quantize(n.Start);
            if (!grid.IsOnGrid(n.Start)) offGrid++;
            if (!groups.TryGetValue(k, out var g)) groups[k] = g = new List<ExtractedNote>();
            g.Add(n);
        }

        var result = new List<QNote>();
        foreach (var (start, g) in groups)
        {
            var main = g[^1];
            double unitLen = grid.StepSecondsAt(start);
            int minLen = grid.StepAt(start);
            int key = main.Key;
            var shape = trills.ContainsKey(main) ? PitchShape.None : ShapeOf(main, out key);
            var q = new QNote
            {
                Start = start,
                Length = Math.Max(minLen, grid.Quantize(main.End) - start),
                Keys = new List<int>(),
                Volume = g.Max(n => n.PeakVolume),
                Shape = shape,
                TrillUpper = trills.TryGetValue(main, out int upper) ? upper : null,
            };

            if (g.Count == 1) q.Keys.Add(key);
            else if (main.End - main.Start >= 0.75 * unitLen || IsOrnament(g, unitLen))
            {
                // Short notes leading into a held one are grace notes.
                q.Keys.Add(key);
                foreach (var n in g.Take(g.Count - 1)) q.Grace.Add(n.Key);
            }
            else if (arpeggios == ArpeggioStyle.LastNote)
            {
                q.Keys.Add(key);
                q.Length = Math.Max(minLen, grid.Quantize(g.Max(n => n.End)) - start);
            }
            else
            {
                // Several short notes inside one unit: a fast arpeggio. Write the chord.
                q.Keys.AddRange(g.Select(n => n.Key).Distinct().OrderBy(k => k));
                q.Length = Math.Max(minLen, grid.Quantize(g.Max(n => n.End)) - start);
            }
            result.Add(q);
        }

        // Merge runs of identical arpeggio chords into one longer chord.
        var merged = new List<QNote>();
        foreach (var n in result)
        {
            var prev = merged.Count > 0 ? merged[^1] : null;
            if (prev != null && prev.Keys.Count > 1 && n.Keys.Count > 1 && prev.End >= n.Start
                && prev.Keys.SequenceEqual(n.Keys) && n.Grace.Count == 0)
            {
                prev.Length = n.End - prev.Start;
                continue;
            }
            merged.Add(n);
        }

        // One voice per channel: a note ends where the next one starts.
        for (int i = 0; i + 1 < merged.Count; i++)
            if (merged[i].End > merged[i + 1].Start)
                merged[i].Length = merged[i + 1].Start - merged[i].Start;
        return merged;
    }

    /// <summary>
    /// Quick notes leading into a longer one in the same step (a harpsichord-style grace
    /// note or mordent: 3 frames then 5 on an 8-frame step), as opposed to an arpeggio of
    /// equally short notes. Each leading note is at most 40% of the step and shorter than
    /// the main note, which lasts at least half the step.
    /// </summary>
    private static bool IsOrnament(List<ExtractedNote> g, double unitLen)
    {
        var main = g[^1];
        double mainLen = main.End - main.Start;
        if (mainLen < 0.5 * unitLen) return false;
        return g.Take(g.Count - 1).All(n => n.End - n.Start <= 0.4 * unitLen && n.End - n.Start < mainLen);
    }

    /// <summary>Decide the written pitch and articulation from how the pitch moves.</summary>
    private static PitchShape ShapeOf(ExtractedNote n, out int key)
    {
        key = n.Key;
        var pts = n.Points;
        if (pts.Count < 4) return PitchShape.None;

        int edge = Math.Max(1, pts.Count / 8);
        double startP = pts.Take(edge).Average(p => p.Pitch);
        double endP = pts.Skip(pts.Count - edge).Average(p => p.Pitch);
        double stable = pts.Count(p => Math.Abs(p.Pitch - n.Key) <= 0.5) / (double)pts.Count;

        if (stable < 0.4 && Math.Abs(endP - startP) >= 3)
        {
            // Mostly moving: a sweep. Write the pitch it starts from.
            key = (int)Math.Round(startP);
            return endP < startP ? PitchShape.Falloff : PitchShape.Doit;
        }
        if (startP - n.Key <= -2) return PitchShape.Scoop;
        if (startP - n.Key >= 2) return PitchShape.Plop;
        if (endP - n.Key <= -2) return PitchShape.Falloff;
        if (endP - n.Key >= 2) return PitchShape.Doit;
        return PitchShape.None;
    }

    private static List<QNote> QuantizeDrums(List<DrumHit> hits, BeatGrid grid)
    {
        var byUnit = new SortedDictionary<int, QNote>();
        foreach (var h in hits)
        {
            int k = grid.Quantize(h.Start);
            if (byUnit.TryGetValue(k, out var existing))
            {
                if (!existing.Keys.Contains(h.Key)) existing.Keys.Add(h.Key);
                continue;
            }
            byUnit[k] = new QNote { Start = k, Length = grid.StepAt(k), Keys = new List<int> { h.Key }, Volume = h.Velocity };
        }

        // Drum notes last until the next hit, at most a quarter note.
        var list = byUnit.Values.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            int next = i + 1 < list.Count ? list[i + 1].Start : int.MaxValue;
            int start = list[i].Start;
            list[i].Length = Math.Max(1, Math.Min(next, grid.Snap(start + grid.UnitsPerQuarter)) - start);
            list[i].Keys.Sort();
        }
        return list;
    }
}

/// <summary>Krumhansl-Kessler key finding over duration-weighted pitch classes.</summary>
public static class KeyFinder
{
    private static readonly double[] Major = { 6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88 };
    private static readonly double[] Minor = { 6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17 };

    public static (int fifths, bool minor) Find(IEnumerable<QNote> notes)
    {
        var hist = new double[12];
        foreach (var n in notes)
            foreach (var k in n.Keys)
                hist[((k % 12) + 12) % 12] += n.Length;
        if (hist.Sum() == 0) return (0, false);

        double best = double.NegativeInfinity; int bestTonic = 0; bool bestMinor = false;
        for (int tonic = 0; tonic < 12; tonic++)
            foreach (bool minor in new[] { false, true })
            {
                var prof = minor ? Minor : Major;
                double r = Correlation(hist, i => prof[((i - tonic) % 12 + 12) % 12]);
                if (r > best) { best = r; bestTonic = tonic; bestMinor = minor; }
            }

        int majorTonic = bestMinor ? (bestTonic + 3) % 12 : bestTonic;
        int fifths = (majorTonic * 7) % 12;
        if (fifths > 6) fifths -= 12;           // prefer flats past F#/Gb
        return (fifths, bestMinor);
    }

    private static double Correlation(double[] x, Func<int, double> y)
    {
        double mx = x.Average(), my = Enumerable.Range(0, 12).Average(y);
        double num = 0, dx = 0, dy = 0;
        for (int i = 0; i < 12; i++)
        {
            double a = x[i] - mx, b = y(i) - my;
            num += a * b; dx += a * a; dy += b * b;
        }
        return num / Math.Sqrt(dx * dy);
    }
}
