using System.Text;
using System.Xml;

namespace NsfToMidi.Core.Notation;

/// <summary>Writes a <see cref="QSong"/> as MusicXML 4.0 (partwise), for MuseScore and friends.</summary>
public static class MusicXmlWriter
{
    // Where each GM drum key sits on a percussion staff, and its notehead.
    private static (string step, int octave, string? head, string name) DrumPosition(int key) => key switch
    {
        35 or 36 => ("F", 4, null, "Kick"),
        37 => ("C", 5, "x", "Side Stick"),
        38 or 40 => ("C", 5, null, "Snare"),
        39 => ("C", 5, "x", "Clap"),
        41 or 43 => ("A", 4, null, "Low Tom"),
        45 or 47 => ("B", 4, null, "Mid Tom"),
        48 or 50 => ("D", 5, null, "High Tom"),
        42 or 44 => ("G", 5, "x", "Closed Hi-Hat"),
        46 => ("G", 5, "circle-x", "Open Hi-Hat"),
        49 or 52 or 55 or 57 => ("A", 5, "x", "Crash"),
        51 or 53 or 59 => ("F", 5, "x", "Ride"),
        56 => ("E", 5, "triangle", "Cowbell"),
        _ => ("E", 4, null, $"Drum {key}"),
    };

    // General MIDI program (0-based) -> instrument name and MusicXML standard sound id.
    private static (string name, string sound) TonalSound(int program) => program switch
    {
        >= 32 and <= 39 => ("Bass Synthesizer", "pluck.bass.synth"),
        81 => ("Saw Synthesizer", "synth.tone.sawtooth"),
        _ => ("Square Synthesizer", "synth.tone.square"),
    };

    /// <param name="only">Write just this part (a part file), numbered by the same bars as the full score.</param>
    public static void Write(QSong song, string path, NotationOptions? options = null, QPart? only = null)
    {
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var w = XmlWriter.Create(path, settings);
        Write(song, w, options, only);
    }

    public static void Write(QSong song, XmlWriter w, NotationOptions? options = null, QPart? only = null)
    {
        var o = options ?? new NotationOptions();
        var parts = only != null ? new List<QPart> { only } : song.Parts;
        var g = song.Grid;
        int upb = g.UnitsPerBar;
        int firstUnit = song.Parts.SelectMany(p => p.Notes).Select(n => n.Start).DefaultIfEmpty(0).Min();
        int lastUnit = Math.Max(song.EndUnit ?? 0, song.Parts.SelectMany(p => p.Notes).Select(n => n.End).DefaultIfEmpty(upb).Max());
        int barZero = g.BarStartAtOrBefore(firstUnit);
        int bars = Math.Max(1, (int)Math.Ceiling((lastUnit - barZero) / (double)upb));

        w.WriteStartDocument();
        w.WriteDocType("score-partwise", "-//Recordare//DTD MusicXML 4.0 Partwise//EN", "http://www.musicxml.org/dtds/partwise.dtd", null);
        w.WriteStartElement("score-partwise");
        w.WriteAttributeString("version", "4.0");

        w.WriteStartElement("work");
        w.WriteElementString("work-title", only != null ? $"{song.Title} ({only.Name})" : song.Title);
        w.WriteEndElement();
        w.WriteStartElement("identification");
        if (song.Composer.Length > 0)
        {
            w.WriteStartElement("creator"); w.WriteAttributeString("type", "composer"); w.WriteString(song.Composer); w.WriteEndElement();
        }
        w.WriteStartElement("encoding");
        w.WriteElementString("software", "KitsuNeSF2Midi");
        w.WriteEndElement();
        w.WriteEndElement();

        // Part list.
        w.WriteStartElement("part-list");
        for (int i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            string id = $"P{i + 1}";
            w.WriteStartElement("score-part"); w.WriteAttributeString("id", id);
            w.WriteElementString("part-name", p.Name);
            if (p.IsDrums)
            {
                foreach (int key in p.Notes.SelectMany(n => n.Keys).Distinct().OrderBy(k => k))
                {
                    w.WriteStartElement("score-instrument"); w.WriteAttributeString("id", $"{id}-I{key}");
                    w.WriteElementString("instrument-name", DrumPosition(key).name);
                    w.WriteEndElement();
                }
                foreach (int key in p.Notes.SelectMany(n => n.Keys).Distinct().OrderBy(k => k))
                {
                    w.WriteStartElement("midi-instrument"); w.WriteAttributeString("id", $"{id}-I{key}");
                    w.WriteElementString("midi-channel", "10");
                    w.WriteElementString("midi-unpitched", (key + 1).ToString());
                    w.WriteEndElement();
                }
            }
            else
            {
                // Name the sound, not the chip channel: notation apps match instrument names, and
                // "Triangle" would load the percussion triangle (one unpitched note).
                var (soundName, soundId) = TonalSound(p.Program);
                w.WriteStartElement("score-instrument"); w.WriteAttributeString("id", $"{id}-I1");
                w.WriteElementString("instrument-name", soundName);
                w.WriteElementString("instrument-sound", soundId);
                w.WriteEndElement();
                w.WriteStartElement("midi-instrument"); w.WriteAttributeString("id", $"{id}-I1");
                w.WriteElementString("midi-channel", (p.MidiChannel + 1).ToString());
                w.WriteElementString("midi-program", (p.Program + 1).ToString());
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();

        for (int i = 0; i < parts.Count; i++)
            WritePart(w, song, parts[i], $"P{i + 1}", i == 0, barZero, bars, o);

        w.WriteEndElement();
        w.WriteEndDocument();
    }

    /// <summary>A metronome mark (and the playback tempo) for the tempo at a unit, offset into the bar in units.</summary>
    /// <summary>"Swing 16ths (2:1)": even notes in the score, played long-short.</summary>
    private static void WriteSwing(XmlWriter w, BeatGrid g)
    {
        var (first, second) = SwingRatio(g.SwingRatio);
        string name = g.SwingNoteName == "8th" ? "8ths" : g.SwingNoteName + "s";
        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
        w.WriteStartElement("direction-type");
        w.WriteStartElement("words"); w.WriteAttributeString("font-weight", "bold");
        w.WriteString($"Swing {name} ({first}:{second})");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("sound");
        w.WriteStartElement("swing");
        w.WriteElementString("first", first.ToString());
        w.WriteElementString("second", second.ToString());
        w.WriteElementString("swing-type", g.SwingNoteName == "8th" ? "eighth" : g.SwingNoteName);
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
    }

    /// <summary>The simplest long:short ratio close to the real one (3:2, 2:1, 5:2, 3:1...).</summary>
    public static (int first, int second) SwingRatio(double ratio)
    {
        (int, int) best = (1, 1); double err = double.MaxValue;
        for (int b = 1; b <= 4; b++)
            for (int a = b + 1; a <= 4 * b; a++)
            {
                double e = Math.Abs(a / (double)(a + b) - ratio);
                if (e < err - 0.01) { err = e; best = (a, b); }
            }
        return best;
    }

    private static void WriteTempo(XmlWriter w, BeatGrid g, int unit, int offset)
    {
        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
        w.WriteStartElement("direction-type");
        w.WriteStartElement("metronome");
        w.WriteElementString("beat-unit", "quarter");
        if (g.IsCompound) w.WriteElementString("beat-unit-dot", null);
        w.WriteElementString("per-minute", Math.Round(g.BeatBpmAt(unit)).ToString());
        w.WriteEndElement();
        w.WriteEndElement();
        if (offset > 0) w.WriteElementString("offset", offset.ToString());
        w.WriteStartElement("sound"); w.WriteAttributeString("tempo", g.BpmAt(unit).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)); w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void WritePart(XmlWriter w, QSong song, QPart part, string id, bool first, int barZero, int bars, NotationOptions o)
    {
        var g = song.Grid;
        int upb = g.UnitsPerBar;
        var speller = new PitchSpeller(song.KeyFifths, song.KeyIsMinor);
        var staff = part.IsDrums ? StaffMode.Treble : ResolveStaff(part, o.AutoGrandStaff);

        // One staff, or two (treble above middle C, bass below) for a part with a wide range.
        var staves = new List<List<QNote>>();
        if (staff == StaffMode.Grand)
        {
            var (upper, lower) = SplitGrandStaff(part.Notes, o.GrandStaffSplit, o.GrandStaffBand, upb);
            staves.Add(upper);
            staves.Add(lower);
        }
        else staves.Add(part.Notes);

        var shortBar = RepeatMarks.ShortLastBar(song);
        int scoreEnd = shortBar != null ? song.EndUnit!.Value : barZero + bars * upb;
        var layouts = staves.Select(notes => Layout(notes, barZero, scoreEnd, upb, g)).ToList();
        var nextKeys = staves.Select(NextDifferentKey).ToList();

        // Dynamics follow the general loudness, not every echo or accent: each note's band is
        // the median of the notes around it, and a marking is written when that changes.
        var smoothBand = new Dictionary<QNote, int>();
        if (o.DynamicsWindow > 0)
        {
            var notes = staves[0];
            var bands = notes.Select(n => DynamicBand(n.Volume)).ToList();
            int half = o.DynamicsWindow / 2;
            var median = new int[notes.Count];
            for (int i = 0; i < notes.Count; i++)
            {
                var window = bands.Skip(Math.Max(0, i - half)).Take(o.DynamicsWindow).OrderBy(b => b).ToList();
                median[i] = window[window.Count / 2];
            }
            // Change only when the new level holds for a while: accents that alternate loud-soft
            // (Batman song 6 does it on every note) would otherwise flip the marking each note.
            int hold = Math.Max(1, half);
            int cur = notes.Count > 0 ? median[0] : 0;
            for (int i = 0; i < notes.Count; i++)
            {
                if (median[i] != cur && Enumerable.Range(i, Math.Min(hold, notes.Count - i)).All(j => median[j] == median[i])) cur = median[i];
                smoothBand[notes[i]] = cur;
            }
        }

        w.WriteStartElement("part"); w.WriteAttributeString("id", id);
        int lastDynamic = -1;
        for (int bar = 0; bar < bars; bar++)
        {
            w.WriteStartElement("measure"); w.WriteAttributeString("number", (bar + 1).ToString());
            if (bar == 0)
            {
                w.WriteStartElement("attributes");
                w.WriteElementString("divisions", g.UnitsPerQuarter.ToString());
                if (!part.IsDrums)
                {
                    w.WriteStartElement("key");
                    w.WriteElementString("fifths", song.KeyFifths.ToString());
                    w.WriteElementString("mode", song.KeyIsMinor ? "minor" : "major");
                    w.WriteEndElement();
                }
                w.WriteStartElement("time");
                w.WriteElementString("beats", g.BeatsPerBar.ToString());
                w.WriteElementString("beat-type", g.BeatType.ToString());
                w.WriteEndElement();
                if (staves.Count > 1) w.WriteElementString("staves", staves.Count.ToString());
                if (part.IsDrums) WriteClef(w, "percussion", 2, 0, null);
                else switch (staff)
                {
                    case StaffMode.Grand: WriteClef(w, "G", 2, 0, 1); WriteClef(w, "F", 4, 0, 2); break;
                    case StaffMode.Bass: WriteClef(w, "F", 4, 0, null); break;
                    case StaffMode.Bass8vb: WriteClef(w, "F", 4, -1, null); break;
                    case StaffMode.Treble8va: WriteClef(w, "G", 2, 1, null); break;
                    default: WriteClef(w, "G", 2, 0, null); break;
                }
                w.WriteEndElement();

                if (first) WriteTempo(w, g, barZero, 0);
                if (first && g.HasSwing) WriteSwing(w, g);
            }

            int barUnit = barZero + bar * upb;
            bool lastBar = bar == bars - 1;
            int barLength = lastBar && shortBar != null ? shortBar.Value.Units : upb;
            if (lastBar && shortBar is { } sb)
            {
                // The loop ends partway through a bar: this bar gets its own, shorter, time signature.
                w.WriteStartElement("attributes");
                w.WriteStartElement("time");
                w.WriteElementString("beats", sb.Beats.ToString());
                w.WriteElementString("beat-type", sb.BeatType.ToString());
                w.WriteEndElement();
                w.WriteEndElement();
            }
            if (song.RepeatStartUnit == barUnit) WriteBarline(w, "left", "heavy-light", "forward");
            // Tempo changes: a metronome mark where each new tempo starts (on the top part only).
            if (first)
                foreach (var sec in g.Sections.Skip(1).Where(x => x.FromUnit >= barUnit && x.FromUnit < barUnit + barLength))
                    WriteTempo(w, g, sec.FromUnit, sec.FromUnit - barUnit);

            for (int st = 0; st < staves.Count; st++)
            {
                int? staffNo = staves.Count > 1 ? st + 1 : null;
                string voice = st == 0 ? "1" : "5";
                if (st > 0)
                {
                    w.WriteStartElement("backup"); w.WriteElementString("duration", barLength.ToString()); w.WriteEndElement();
                }

                var inBar = layouts[st].Where(s => s.bar == bar).OrderBy(s => s.pos).ToList();
                bool wholeBarRest = inBar.Count == 1 && inBar[0].note == null;
                for (int si = 0; si < inBar.Count; si++)
                {
                    var s = inBar[si];
                    // Triplets: a bracket from the first to the last piece of each triplet beat.
                    Tuplet? tup = null;
                    if (s.triplet)
                    {
                        int beat = g.BeatIndex(barUnit + s.pos);
                        bool Same(int j) => j >= 0 && j < inBar.Count && inBar[j].triplet && g.BeatIndex(barUnit + inBar[j].pos) == beat;
                        tup = new Tuplet(!Same(si - 1), !Same(si + 1));
                    }
                    if (s.note == null)
                    {
                        WriteRest(w, s.len, g.UnitsPerQuarter, wholeBarRest, voice, staffNo, tup);
                        continue;
                    }
                    var n = s.note;
                    bool isStart = !s.tieStop;

                    // Dynamics when the loudness band changes (on the top staff only).
                    if (st == 0 && isStart && !part.IsDrums && smoothBand.TryGetValue(n, out int band) && band != lastDynamic)
                    {
                        w.WriteStartElement("direction"); w.WriteAttributeString("placement", "below");
                        w.WriteStartElement("direction-type");
                        w.WriteStartElement("dynamics"); w.WriteElementString(DynamicNames[band], null); w.WriteEndElement();
                        w.WriteEndElement();
                        if (staffNo != null) w.WriteElementString("staff", staffNo.ToString());
                        w.WriteEndElement();
                        lastDynamic = band;
                    }

                    if (isStart && o.GraceNotes)
                        for (int gi = 0; gi < n.Grace.Count; gi++)
                        {
                            int gk = n.Grace[gi];
                            int gnext = gi + 1 < n.Grace.Count ? n.Grace[gi + 1] : n.Keys[0];
                            WriteNote(w, part, id, gk, 0, "eighth", 0, grace: true, chord: false, tieStart: false, tieStop: false,
                                shape: PitchShape.None, speller.Spell(gk, gnext), voice, staffNo);
                        }

                    var (type, dots) = NoteType(s.len * (tup != null ? 1.5 : 1), g.UnitsPerQuarter);
                    for (int k = 0; k < n.Keys.Count; k++)
                    {
                        var pitch = speller.Spell(n.Keys[k], k == 0 && nextKeys[st].TryGetValue(n, out int nk) ? nk : null);
                        (bool, string?)? trill = isStart && k == 0 && n.TrillUpper is int up
                            ? (true, speller.TrillAccidental(pitch, n.Keys[0], up)) : null;
                        WriteNote(w, part, id, n.Keys[k], s.len, type, dots, grace: false, chord: k > 0,
                            tieStart: s.tieStart, tieStop: s.tieStop,
                            shape: isStart && k == 0 && o.Articulations ? n.Shape : PitchShape.None,
                            pitch, voice, staffNo, trill, tup is { } tp ? tp with { Start = tp.Start && k == 0, Stop = tp.Stop && k == 0 } : null);
                    }
                }
            }
            if (lastBar && first && song.EndText != null)
            {
                w.WriteStartElement("direction"); w.WriteAttributeString("placement", "above");
                w.WriteStartElement("direction-type");
                w.WriteStartElement("words"); w.WriteAttributeString("halign", "right"); w.WriteString(song.EndText); w.WriteEndElement();
                w.WriteEndElement();
                w.WriteEndElement();
            }
            if (song.RepeatEndUnit == barUnit + barLength) WriteBarline(w, "right", "light-heavy", "backward");
            else if (lastBar && song.FinalBarline) WriteBarline(w, "right", "light-heavy", null);
            else if (lastBar && song.EndText != null) WriteBarline(w, "right", "light-light", null);
            w.WriteEndElement(); // measure
        }
        w.WriteEndElement(); // part
    }

    private static void WriteBarline(XmlWriter w, string location, string style, string? repeat)
    {
        w.WriteStartElement("barline"); w.WriteAttributeString("location", location);
        w.WriteElementString("bar-style", style);
        if (repeat != null) { w.WriteStartElement("repeat"); w.WriteAttributeString("direction", repeat); w.WriteEndElement(); }
        w.WriteEndElement();
    }

    /// <summary>The staff a part is written on: its own setting, or the clearest choice for its range.</summary>
    public static StaffMode ResolveStaff(QPart part, bool allowGrand = true)
    {
        if (part.Staff != StaffMode.Auto) return part.Staff;
        if (part.Notes.Count == 0) return StaffMode.Treble;

        // Whichever clef needs fewer ledger lines, weighted by how long the notes last.
        double Weight(QNote n) => Math.Min(n.Length, 8);
        double Cost(int low, int high) => part.Notes.Sum(n => n.Keys.Sum(k => Math.Max(0, low - k) + Math.Max(0, k - high)) * Weight(n));
        double Far(int low, int high) => part.Notes.Where(n => n.Keys.Any(k => k < low - 5 || k > high + 5)).Sum(Weight);
        double treble = Cost(64, 77), bass = Cost(43, 57);   // treble E4-F5, bass G2-A3
        var (lo, hi) = treble <= bass ? (64, 77) : (43, 57);

        // If even the better clef leaves many notes far off the staff, use two staves.
        double total = part.Notes.Sum(Weight);
        if (allowGrand && total > 0 && Far(lo, hi) / total > 0.2) return StaffMode.Grand;

        var keys = part.Notes.SelectMany(n => n.Keys).OrderBy(k => k).ToList();
        if (treble <= bass && keys[keys.Count / 2] >= 84) return StaffMode.Treble8va;
        return treble <= bass ? StaffMode.Treble : StaffMode.Bass;
    }

    /// <summary>
    /// Share a part's notes (or parts of chords) between the two staves of a grand staff. Keys at
    /// or above <paramref name="split"/> go up, the rest down, except that a key within
    /// <paramref name="band"/> semitones of the split stays on the staff the line is already on:
    /// a run wandering around middle C reads better on one staff with a ledger line or two than
    /// hopping back and forth. After a rest of a bar or more the line starts fresh.
    /// </summary>
    public static (List<QNote> Upper, List<QNote> Lower) SplitGrandStaff(List<QNote> notes, int split, int band, int unitsPerBar)
    {
        var upper = new List<QNote>();
        var lower = new List<QNote>();
        bool? onUpper = null;
        int lastEnd = int.MinValue;
        foreach (var n in notes)
        {
            if (n.Start - lastEnd >= unitsPerBar) onUpper = null;
            lastEnd = Math.Max(lastEnd, n.End);
            bool Up(int k) => k >= split + band || k < split - band ? k >= split : onUpper ?? k >= split;
            var up = n.Keys.Where(Up).ToList();
            var down = n.Keys.Where(k => !Up(k)).ToList();
            // The line follows the melody note: the top of a chord.
            onUpper = Up(n.Keys.Max());
            if (up.Count > 0)
            {
                var copy = new QNote { Start = n.Start, Length = n.Length, Keys = up, Volume = n.Volume, Shape = n.Shape, TrillUpper = n.TrillUpper };
                copy.Grace.AddRange(n.Grace);
                upper.Add(copy);
            }
            if (down.Count > 0)
            {
                var copy = new QNote { Start = n.Start, Length = n.Length, Keys = down, Volume = n.Volume, Shape = n.Shape, TrillUpper = up.Count == 0 ? n.TrillUpper : null };
                if (up.Count == 0) copy.Grace.AddRange(n.Grace);
                lower.Add(copy);
            }
        }
        return (upper, lower);
    }

    // The next *different* pitch decides which way a chromatic note leans (C# C# D).
    private static Dictionary<QNote, int> NextDifferentKey(List<QNote> notes)
    {
        var next = new Dictionary<QNote, int>();
        for (int i = notes.Count - 2, pending = -1; i >= 0; i--)
        {
            int k1 = notes[i + 1].Keys[0];
            if (k1 != notes[i].Keys[0]) pending = k1;
            if (pending >= 0) next[notes[i]] = pending;
        }
        return next;
    }

    // Lay the notes out bar by bar, splitting at bar lines with ties.
    private static List<Seg> Layout(List<QNote> notes, int barZero, int end, int upb, BeatGrid g)
    {
        var segments = new List<Seg>();
        // A triplet beat is written as triplets on this staff only if a note starts on a triplet
        // position there: a staff playing plain eighths under another staff's triplets keeps
        // its eighths. Where a note merely ends on a triplet position, its end moves to the
        // nearest straight step instead (the start is what the ear follows).
        var triplets = new HashSet<int>();
        int ss = g.StraightStep;
        bool Straight(int u) => ((u - g.BeatAnchor) % ss + ss) % ss == 0;
        if (g.HasTriplets)
            foreach (var n in notes)
                if (g.IsTripletBeat(g.BeatIndex(n.Start)) && !Straight(n.Start)) triplets.Add(g.BeatIndex(n.Start));
        int EndOf(int i)
        {
            var n = notes[i];
            int e = n.End;
            if (!g.HasTriplets || Straight(e) || triplets.Contains(g.BeatIndex(e))) return e;
            int b0 = g.BeatStart(g.BeatIndex(e));
            int snapped = b0 + (int)Math.Round((e - b0) / (double)ss) * ss;
            if (snapped <= n.Start) snapped = Math.Max(b0, n.Start) + ss;
            if (i + 1 < notes.Count && snapped > notes[i + 1].Start) snapped = notes[i + 1].Start;
            return snapped > n.Start ? snapped : e;
        }
        int cursor = barZero;
        for (int i = 0; i < notes.Count; i++)
        {
            var n = notes[i];
            if (n.Start > cursor) AddSpan(segments, cursor, n.Start - cursor, null, barZero, upb, g, triplets);
            int start = Math.Max(n.Start, cursor);
            int len = EndOf(i) - start;
            if (len <= 0) continue;
            AddSpan(segments, start, len, n, barZero, upb, g, triplets);
            cursor = start + len;
        }
        if (cursor < end) AddSpan(segments, cursor, end - cursor, null, barZero, upb, g, triplets);
        return segments;
    }

    private static void WriteClef(XmlWriter w, string sign, int line, int octaveChange, int? number)
    {
        w.WriteStartElement("clef");
        if (number != null) w.WriteAttributeString("number", number.ToString());
        w.WriteElementString("sign", sign);
        w.WriteElementString("line", line.ToString());
        if (octaveChange != 0) w.WriteElementString("clef-octave-change", octaveChange.ToString());
        w.WriteEndElement();
    }

    private static readonly string[] DynamicNames = { "pp", "p", "mp", "mf", "f", "ff" };

    private static int DynamicBand(int volume) => volume switch
    {
        <= 3 => 0, <= 5 => 1, <= 7 => 2, <= 10 => 3, <= 13 => 4, _ => 5,
    };

    /// <summary>A piece of a note or rest within one bar. Triplet pieces are written at 2/3 of their shown value.</summary>
    private readonly record struct Seg(int bar, int pos, int len, QNote? note, bool tieStart, bool tieStop, bool triplet = false);

    /// <summary>Whether a piece starts and/or ends a triplet bracket (Start/Stop false: inside one).</summary>
    private readonly record struct Tuplet(bool Start, bool Stop);

    /// <summary>Split a span into pieces that fit bars, beats (for triplets) and written note values.</summary>
    private static void AddSpan(List<Seg> segs, int start, int len, QNote? note, int barZero, int upb, BeatGrid g, HashSet<int> triplets)
    {
        int t = start;
        int endT = start + len;
        bool firstPiece = true;
        while (t < endT)
        {
            int bar = (t - barZero) / upb;
            int pos = (t - barZero) % upb;
            int room = Math.Min(upb - pos, endT - t);
            bool triplet = false;
            int unit = 1;
            if (g.HasTriplets)
            {
                int beat = g.BeatIndex(t);
                if (triplets.Contains(beat))
                {
                    room = Math.Min(room, g.BeatStart(beat + 1) - t);
                    // A note that fills the whole beat is just a quarter.
                    triplet = !(t == g.BeatStart(beat) && room == g.UnitsPerQuarter);
                    unit = triplet ? 1 : g.UnitsPerQuarter;
                }
                else
                {
                    // Straight beats run until the next triplet beat.
                    int b = beat + 1;
                    while (g.BeatStart(b) < t + room && !triplets.Contains(b)) b++;
                    room = Math.Min(room, g.BeatStart(b) - t);
                    // Pieces in whole straight steps (anything else would be unwritable).
                    int offset = ((t - g.BeatAnchor) % g.StraightStep + g.StraightStep) % g.StraightStep;
                    unit = Gcd(g.StraightStep, Gcd(room, offset));
                }
            }
            // Within the bar, split into note values that can be written (no 5/16 notes).
            foreach (int piece in Pieces(room / unit).Select(p => p * unit))
            {
                bool last = t + piece >= endT;
                segs.Add(new Seg(bar, pos, piece, note, note != null && !last, note != null && !firstPiece, triplet));
                firstPiece = false;
                t += piece; pos += piece;
            }
        }
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return Math.Abs(a); }

    // Writable lengths in units for a quarter of 4 units are 1,2,3,4,6,8,12,16; the
    // general rule is "a power of two, optionally dotted". Largest first.
    private static IEnumerable<int> Pieces(int len)
    {
        while (len > 0)
        {
            int p = 1;
            while (p * 2 <= len) p *= 2;
            int dotted = p + p / 2;
            if (p >= 2 && dotted <= len) p = dotted;
            yield return p;
            len -= p;
        }
    }

    private static (string type, int dots) NoteType(double units, int upq)
    {
        // Length in quarters.
        double q = units / (double)upq;
        (double len, string name)[] types =
        {
            (4, "whole"), (2, "half"), (1, "quarter"), (0.5, "eighth"), (0.25, "16th"), (0.125, "32nd"), (0.0625, "64th"),
        };
        foreach (var (len, name) in types)
        {
            if (Math.Abs(q - len) < 1e-9) return (name, 0);
            if (Math.Abs(q - len * 1.5) < 1e-9) return (name, 1);
        }
        return ("quarter", 0);
    }

    private static void WriteRest(XmlWriter w, int units, int upq, bool wholeBar, string voice, int? staff, Tuplet? tup = null)
    {
        w.WriteStartElement("note");
        w.WriteStartElement("rest");
        if (wholeBar) w.WriteAttributeString("measure", "yes");
        w.WriteEndElement();
        w.WriteElementString("duration", units.ToString());
        w.WriteElementString("voice", voice);
        if (!wholeBar)
        {
            var (type, dots) = NoteType(units * (tup != null ? 1.5 : 1), upq);
            w.WriteElementString("type", type);
            for (int i = 0; i < dots; i++) w.WriteElementString("dot", null);
            WriteTimeModification(w, tup);
        }
        if (staff != null) w.WriteElementString("staff", staff.ToString());
        if (tup is { } t && (t.Start || t.Stop))
        {
            w.WriteStartElement("notations");
            WriteTupletMark(w, t);
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    private static void WriteNote(XmlWriter w, QPart part, string partId, int key, int units, string type, int dots,
        bool grace, bool chord, bool tieStart, bool tieStop, PitchShape shape, (string Step, int Alter, int Octave) pitch, string voice, int? staff,
        (bool, string? accidental)? trill = null, Tuplet? tup = null)
    {
        w.WriteStartElement("note");
        if (grace) { w.WriteStartElement("grace"); w.WriteAttributeString("slash", "yes"); w.WriteEndElement(); }
        if (chord) w.WriteElementString("chord", null);

        string? head = null;
        if (part.IsDrums)
        {
            var (step, octave, nh, _) = DrumPosition(key);
            head = nh;
            w.WriteStartElement("unpitched");
            w.WriteElementString("display-step", step);
            w.WriteElementString("display-octave", octave.ToString());
            w.WriteEndElement();
        }
        else
        {
            w.WriteStartElement("pitch");
            w.WriteElementString("step", pitch.Step);
            if (pitch.Alter != 0) w.WriteElementString("alter", pitch.Alter.ToString());
            w.WriteElementString("octave", pitch.Octave.ToString());
            w.WriteEndElement();
        }

        if (!grace) w.WriteElementString("duration", units.ToString());
        if (tieStop) { w.WriteStartElement("tie"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
        if (tieStart) { w.WriteStartElement("tie"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
        if (part.IsDrums) { w.WriteStartElement("instrument"); w.WriteAttributeString("id", $"{partId}-I{key}"); w.WriteEndElement(); }
        w.WriteElementString("voice", voice);
        w.WriteElementString("type", type);
        for (int i = 0; i < dots; i++) w.WriteElementString("dot", null);
        WriteTimeModification(w, tup);
        if (part.IsDrums) w.WriteElementString("stem", "up");
        if (head != null) w.WriteElementString("notehead", head);
        if (staff != null) w.WriteElementString("staff", staff.ToString());

        bool tupMark = tup is { } tu && (tu.Start || tu.Stop);
        if (tieStart || tieStop || shape != PitchShape.None || trill != null || tupMark)
        {
            w.WriteStartElement("notations");
            if (tieStop) { w.WriteStartElement("tied"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
            if (tieStart) { w.WriteStartElement("tied"); w.WriteAttributeString("type", "start"); w.WriteEndElement(); }
            if (tupMark) WriteTupletMark(w, tup!.Value);
            if (trill is { } tr)
            {
                w.WriteStartElement("ornaments");
                w.WriteElementString("trill-mark", null);
                if (tr.accidental != null) w.WriteElementString("accidental-mark", tr.accidental);
                w.WriteEndElement();
            }
            if (shape != PitchShape.None)
            {
                w.WriteStartElement("articulations");
                w.WriteElementString(shape switch
                {
                    PitchShape.Scoop => "scoop",
                    PitchShape.Plop => "plop",
                    PitchShape.Falloff => "falloff",
                    _ => "doit",
                }, null);
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    // Three in the time of two.
    private static void WriteTimeModification(XmlWriter w, Tuplet? tup)
    {
        if (tup == null) return;
        w.WriteStartElement("time-modification");
        w.WriteElementString("actual-notes", "3");
        w.WriteElementString("normal-notes", "2");
        w.WriteEndElement();
    }

    private static void WriteTupletMark(XmlWriter w, Tuplet t)
    {
        // A beat with a single triplet piece (rare) gets both.
        if (t.Start)
        {
            w.WriteStartElement("tuplet"); w.WriteAttributeString("type", "start"); w.WriteAttributeString("bracket", "yes"); w.WriteEndElement();
        }
        if (t.Stop) { w.WriteStartElement("tuplet"); w.WriteAttributeString("type", "stop"); w.WriteEndElement(); }
    }
}
