using System.Xml;
using NsfToMidi.Core.Conversion;
using NsfToMidi.Core.Notation;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Tests;

public class NotationTests
{
    private const double Fps = 60.0988;

    [Theory]
    [InlineData(6.0)]
    [InlineData(6.5)]   // fractional tempo: rows land on 6 or 7 frames
    [InlineData(8.0)]
    public void FindsTheDriverStep(double framesPerRow)
    {
        // Onsets on every row, rounded to whole frames like a real driver.
        var onsets = Enumerable.Range(0, 200)
            .Select(i => new Onset(Math.Round(i * framesPerRow) / Fps, i % 4 == 0 ? 1.0 : 0.5))
            .ToList();
        var grid = BeatGrid.Detect(onsets, Fps);
        // The detected step may be a divisor of the row (a finer grid), never something unrelated.
        double ratio = framesPerRow / grid.UnitFrames;
        Assert.True(Math.Abs(ratio - Math.Round(ratio)) < 0.01, $"step {grid.UnitFrames:F3} for rows of {framesPerRow}");
        Assert.True(grid.Fit > 0.95);
    }

    [Fact]
    public void WritesWellFormedMusicXmlWithFullBars() => CheckFullBars(null, 4);

    [Theory]
    [InlineData(6, 8)]
    [InlineData(12, 8)]
    [InlineData(9, 8)]
    public void CompoundMetersFillTheirBars(int beats, int beatType) => CheckFullBars(beats, beatType);

    private static void CheckFullBars(int? beats, int beatType)
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(2, 60 * 20);
        var song = Quantizer.Quantize(new MidiConverter().ExtractNotes(log), "test", "",
            new Quantizer.Options { BeatsPerBar = beats, BeatType = beatType });
        if (beats != null) Assert.Equal($"{beats}/{beatType}", song.Grid.Meter);

        string xmlPath = Path.GetTempFileName();
        MusicXmlWriter.Write(song, xmlPath);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(XmlReader.Create(xmlPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }));

        int barLength = song.Grid.UnitsPerBar;
        foreach (XmlElement measure in doc.GetElementsByTagName("measure"))
        {
            // Each staff (of a grand staff, too) fills the bar exactly.
            var totals = new Dictionary<string, int>();
            foreach (XmlElement note in measure.GetElementsByTagName("note"))
            {
                if (note["chord"] != null || note["grace"] != null) continue;
                string staff = note["staff"]?.InnerText ?? "1";
                totals[staff] = totals.GetValueOrDefault(staff) + int.Parse(note["duration"]!.InnerText);
            }
            foreach (var total in totals.Values) Assert.Equal(barLength, total);
        }
        File.Delete(xmlPath);
    }

    [Fact]
    public void ExporterHonoursReadableSettings()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var settings = new ExportSettings { Seconds = 20, DetectLoop = false, Notation = NotationOptions.Readable };
        settings.SheetExclude.Add("Noise");
        settings.Staves["Pulse 1"] = StaffMode.Grand;
        var a = SongExporter.Analyze(nsf, 2, settings);
        Assert.DoesNotContain(a.Sheet.Parts, p => p.Name == "Noise");

        string stem = Path.Combine(Path.GetTempPath(), "nsf2midi-export-test");
        var files = SongExporter.Export(nsf, a, stem, settings);
        Assert.Equal(3, files.Count);
        string xml = File.ReadAllText(stem + ".musicxml");
        Assert.DoesNotContain("<grace", xml);
        Assert.Contains("<staves>2</staves>", xml);
        foreach (var f in files) File.Delete(f);
    }

    private static QNote N(int start, int key, int len = 1) => new() { Start = start, Length = len, Keys = new() { key } };

    [Fact]
    public void GrandStaffKeepsRunsNearTheSplitTogether()
    {
        // A line climbing from the bass through middle C and back down: B3 C4 D4 C4 B3 A3 G3.
        var notes = new[] { 48, 52, 55, 59, 60, 62, 60, 59, 57, 55, 72 }.Select((k, i) => N(i, k)).ToList();
        var (upper, lower) = MusicXmlWriter.SplitGrandStaff(notes, 60, 4, 16);
        // Strict split would hop at every crossing; with the band the run stays on the bass staff
        // until it leaves the band, and the high C (72) still goes up.
        Assert.Equal(new[] { 72 }, upper.SelectMany(n => n.Keys));
        Assert.Equal(10, lower.Count);

        var (strictUp, _) = MusicXmlWriter.SplitGrandStaff(notes, 60, 0, 16);
        Assert.Equal(new[] { 60, 62, 60, 72 }, strictUp.SelectMany(n => n.Keys));

        // Coming down from the treble the same notes stay up.
        var down = new[] { 72, 67, 62, 60, 59, 57, 48 }.Select((k, i) => N(i, k)).ToList();
        var (u2, l2) = MusicXmlWriter.SplitGrandStaff(down, 60, 4, 16);
        Assert.Equal(new[] { 72, 67, 62, 60, 59, 57 }, u2.SelectMany(n => n.Keys));
        Assert.Equal(new[] { 48 }, l2.SelectMany(n => n.Keys));

        // After a bar of rest the line starts fresh from the plain split.
        var gap = new List<QNote> { N(0, 72), N(1, 59), N(40, 59) };
        var (u3, l3) = MusicXmlWriter.SplitGrandStaff(gap, 60, 4, 16);
        Assert.Equal(2, u3.Count);
        Assert.Single(l3);
    }

    [Fact]
    public void WritesPartFilesAndLowClefs()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var settings = new ExportSettings { Seconds = 20, DetectLoop = false, WriteMidi = false, WriteQuantizedMidi = false, WritePartFiles = true };
        settings.Staves["triangle"] = StaffMode.Bass8vb;     // names match without case
        settings.SheetExclude.Add("noise");
        var a = SongExporter.Analyze(nsf, 2, settings);
        Assert.DoesNotContain(a.Sheet.Parts, p => p.Name == "Noise");

        string stem = Path.Combine(Path.GetTempPath(), "nsf2midi-parts-test");
        var files = SongExporter.Export(nsf, a, stem, settings);
        Assert.Contains(stem + " - Pulse 1.musicxml", files);
        Assert.Contains(stem + " - Triangle.musicxml", files);
        var full = new XmlDocument(); full.Load(stem + ".musicxml");
        var tri = new XmlDocument(); tri.Load(stem + " - Triangle.musicxml");
        Assert.Single(tri.SelectNodes("//part")!.Cast<XmlNode>());
        Assert.Contains("(Triangle)", tri.SelectSingleNode("//work-title")!.InnerText);
        Assert.Equal("-1", tri.SelectSingleNode("//clef/clef-octave-change")!.InnerText);
        // Same bars as the full score, and the tempo mark comes along.
        Assert.Equal(full.SelectNodes("//part[1]/measure")!.Count, tri.SelectNodes("//part/measure")!.Count);
        Assert.NotNull(tri.SelectSingleNode("//sound[@tempo]"));
        foreach (var f in files) File.Delete(f);
    }

    [Theory]
    [InlineData("C4", 60)]
    [InlineData("a3", 57)]
    [InlineData("Bb3", 58)]
    [InlineData("F#3", 54)]
    [InlineData("64", 64)]
    public void ParsesNoteNames(string text, int key) => Assert.Equal(key, SongExporter.ParseKey(text));

    [Fact]
    public void ParsesStaffNames()
    {
        Assert.Equal(StaffMode.Grand, SongExporter.ParseStaff("grand"));
        Assert.Equal(StaffMode.Bass8vb, SongExporter.ParseStaff("Bass 8vb"));
        Assert.Equal(StaffMode.Treble8va, SongExporter.ParseStaff("treble8va"));
        Assert.Null(SongExporter.ParseStaff("alto"));
    }

    [Fact]
    public void LoopStartsWhereTheMusicRepeatsEvenIfTheFirstPassIsSofter()
    {
        // Legacy of the Wizard song 4 plays Pulse 2 softer and a hair detuned the first time
        // through; the loop still starts after the two-bar intro, not 20 seconds in.
        string path = TestFiles.Find("Legacy_of_the_Wizard.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var loop = LoopFinder.Find(new NsfPlayer(nsf).Run(3, SongExporter.FramesFor(nsf, ExportSettings.SearchSeconds, false)));
        Assert.Equal(LoopKind.Loops, loop.Kind);
        Assert.InRange(loop.LengthSeconds, 31.9, 32.1);
        Assert.InRange(loop.StartSeconds, 2.5, 4.0);
    }

    [Fact]
    public void FindsAFractionalStepInALongSong()
    {
        // Totally Rad song 3 advances 7 rows every 48 frames: a 6.857-frame step.
        string path = TestFiles.Find("Totally_Rad.nsf");
        if (!File.Exists(path)) return;
        var a = SongExporter.Analyze(NsfFile.Load(path), 2, new ExportSettings());
        Assert.InRange(a.Sheet.Grid.StepFrames, 6.85, 6.865);
        Assert.True(a.Sheet.Grid.Fit > 0.9, $"fit {a.Sheet.Grid.Fit:P0}");
    }

    [Fact]
    public void FollowsATempoThatSpeedsUp()
    {
        // Marble Madness song 5 gets faster every ten bars or so, from about 120 to about 200 BPM.
        string path = TestFiles.Find("Marble_Madness.nsf");
        if (!File.Exists(path)) return;
        var a = SongExporter.Analyze(NsfFile.Load(path), 4, new ExportSettings());
        var g = a.Sheet.Grid;
        Assert.True(g.Sections.Count >= 5, $"{g.Sections.Count} tempo sections");
        Assert.True(g.Fit > 0.9, $"fit {g.Fit:P0}");
        var bpms = g.Sections.Select(s => g.BpmAt(s.FromUnit)).ToList();
        Assert.InRange(bpms[0], 110, 130);
        Assert.True(bpms.Zip(bpms.Skip(1), (x, y) => y > x).All(up => up), string.Join(", ", bpms));
        // Every change lands on a bar line, and the quantized MIDI and the score carry it.
        Assert.All(g.Sections.Skip(1), s => Assert.Equal(0, ((s.FromUnit - g.BarPhase) % g.UnitsPerBar + g.UnitsPerBar) % g.UnitsPerBar));
        string dir = Path.Combine(Path.GetTempPath(), "nsf2midi-tempo"); Directory.CreateDirectory(dir);
        string xml = Path.Combine(dir, "mm5.musicxml");
        MusicXmlWriter.Write(a.Sheet, xml);
        Assert.Equal(g.Sections.Count, System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(xml), "<sound tempo=").Count);
    }

    [Fact]
    public void SteadySongsKeepOneTempo()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var a = SongExporter.Analyze(NsfFile.Load(path), 1, new ExportSettings());
        Assert.False(a.Sheet.Grid.HasTempoChanges);
    }

    [Fact]
    public void FindsWhereSongsLoopAndEnd()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var player = new NsfPlayer(nsf);

        // Song 8: a 10.5 s intro, then a 32 s loop.
        var loop = LoopFinder.Find(player.Run(7, SongExporter.FramesFor(nsf, ExportSettings.SearchSeconds, false)));
        Assert.Equal(LoopKind.Loops, loop.Kind);
        Assert.InRange(loop.StartSeconds, 10.0, 11.0);
        Assert.InRange(loop.LengthSeconds, 31.8, 32.2);

        // Song 1 (the title screen) plays once and stops.
        var ends = LoopFinder.Find(player.Run(0, SongExporter.FramesFor(nsf, ExportSettings.SearchSeconds, false)));
        Assert.Equal(LoopKind.Ends, ends.Kind);
        Assert.InRange(ends.EndSeconds, 40.0, 42.0);
    }

    [Fact]
    public void LoopIsWrittenOnceBetweenRepeatSigns()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        var settings = new ExportSettings();
        var a = SongExporter.Analyze(nsf, 7, settings);
        var q = a.Sheet;
        Assert.NotNull(q.RepeatStartUnit);
        Assert.Equal(0, (q.RepeatEndUnit!.Value - q.RepeatStartUnit!.Value) % q.Grid.UnitsPerBar);
        Assert.All(q.Parts.SelectMany(p => p.Notes), n => Assert.True(n.End <= q.RepeatEndUnit));
        // The MIDI plays the intro and the loop twice.
        Assert.InRange(a.MidiEnd, 74.0, 75.0);

        string xmlPath = Path.GetTempFileName();
        MusicXmlWriter.Write(q, xmlPath);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(XmlReader.Create(xmlPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }));
        var parts = doc.GetElementsByTagName("part");
        foreach (XmlElement part in parts)
        {
            var repeats = part.GetElementsByTagName("repeat").Cast<XmlElement>().Select(r => r.GetAttribute("direction")).ToList();
            Assert.Equal(new[] { "forward", "backward" }, repeats);
            var measures = part.GetElementsByTagName("measure");
            // The backward repeat closes the last bar; nothing is written after it.
            Assert.NotNull(((XmlElement)measures[measures.Count - 1]!).GetElementsByTagName("repeat").Cast<XmlElement>()
                .SingleOrDefault(r => r.GetAttribute("direction") == "backward"));
            foreach (XmlElement measure in measures)
            {
                var totals = new Dictionary<string, int>();
                foreach (XmlElement note in measure.GetElementsByTagName("note"))
                {
                    if (note["chord"] != null || note["grace"] != null) continue;
                    string staff = note["staff"]?.InnerText ?? "1";
                    totals[staff] = totals.GetValueOrDefault(staff) + int.Parse(note["duration"]!.InnerText);
                }
                foreach (var total in totals.Values) Assert.Equal(q.Grid.UnitsPerBar, total);
            }
        }
        File.Delete(xmlPath);
    }

    [Fact]
    public void LoopThatIsNotWholeBarsEndsWithAShortBar()
    {
        // Akumajou Densetsu's Clock Tower loops every 22 bars and 7 eighths.
        string path = TestFiles.Find("Akumajou_Densetsu_VRC6.nsf");
        if (!File.Exists(path)) return;
        var q = SongExporter.Analyze(NsfFile.Load(path), 1, new ExportSettings()).Sheet;
        Assert.NotNull(q.RepeatEndUnit);
        var bar = RepeatMarks.ShortLastBar(q);
        Assert.Equal((7, 8), (bar!.Value.Beats, bar.Value.BeatType));

        string xmlPath = Path.GetTempFileName();
        MusicXmlWriter.Write(q, xmlPath);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(XmlReader.Create(xmlPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }));
        foreach (XmlElement part in doc.GetElementsByTagName("part"))
        {
            var measures = part.GetElementsByTagName("measure").Cast<XmlElement>().ToList();
            for (int m = 0; m < measures.Count; m++)
            {
                int expected = m == measures.Count - 1 ? bar.Value.Units : q.Grid.UnitsPerBar;
                var totals = new Dictionary<string, int>();
                foreach (XmlElement note in measures[m].GetElementsByTagName("note"))
                {
                    if (note["chord"] != null || note["grace"] != null) continue;
                    string staff = note["staff"]?.InnerText ?? "1";
                    totals[staff] = totals.GetValueOrDefault(staff) + int.Parse(note["duration"]!.InnerText);
                }
                foreach (var total in totals.Values) Assert.Equal(expected, total);
            }
            Assert.Contains("backward", measures[^1].InnerXml);
        }
        File.Delete(xmlPath);
    }

    [Fact]
    public void FastWarbleBecomesTrill()
    {
        // D5 / D#5 every three frames for 24 frames, then a held A4.
        var notes = new List<ExtractedNote>();
        for (int i = 0; i < 8; i++)
            notes.Add(new ExtractedNote { Start = i * 0.05, End = (i + 1) * 0.05, Key = i % 2 == 0 ? 74 : 75, PeakVolume = 15 });
        notes.Add(new ExtractedNote { Start = 0.4, End = 0.8, Key = 69, PeakVolume = 15 });
        var trills = new Dictionary<ExtractedNote, int>();
        var result = Quantizer.CollapseTrills(notes, trills);
        Assert.Equal(2, result.Count);
        Assert.Equal(74, result[0].Key);
        Assert.Equal(75, trills[result[0]]);
        Assert.Equal(0.4, result[0].End, 3);
    }

    [Fact]
    public void TrillAccidentalFollowsKey()
    {
        var sp = new PitchSpeller(0, true);              // A minor
        var d = sp.Spell(74);                             // D5
        Assert.Equal("flat", sp.TrillAccidental(d, 74, 75));   // D to Eb
        Assert.Null(sp.TrillAccidental(d, 74, 76));            // D to E: in the key
    }

    [Fact]
    public void GluedStepsAreSplitWhenTheyFitPoorly()
    {
        // Maniac Mansion song 3 moves in rows of about 6.32 frames; the coarse scan alone
        // used to pick three rows glued together (18.95 frames, 81% fit).
        string path = TestFiles.Find("Maniac_Mansion.nsf");
        if (!File.Exists(path)) return;
        var a = SongExporter.Analyze(NsfFile.Load(path), 2, new ExportSettings { Seconds = 120 });
        Assert.InRange(a.Sheet.Grid.StepFrames, 6.2, 6.4);
        Assert.True(a.Sheet.Grid.Fit >= 0.9);
        Assert.NotEmpty(a.Sheet.Grid.Alternatives);
    }

    [Fact]
    public void BeatsWithNotesInThreesBecomeTriplets()
    {
        // A 24-frame quarter: sixteenths (6 frames) in even beats, triplet eighths (8 frames) in odd ones.
        var onsets = new List<Onset>();
        for (int beat = 0; beat < 64; beat++)
        {
            int[] offs = beat % 2 == 0 ? new[] { 0, 6, 12, 18 } : new[] { 0, 8, 16 };
            foreach (int f in offs) onsets.Add(new Onset((beat * 24 + f) / Fps, 0.5));
        }
        var straight = BeatGrid.Detect(onsets, Fps, unitFrames: 6.0);
        Assert.True(straight.Fit < 0.8);
        var g = straight.WithTriplets(onsets);
        Assert.True(g.HasTriplets);
        Assert.True(g.Fit > 0.99, $"fit {g.Fit:P0}");
        Assert.InRange(g.StepFrames, 5.99, 6.01);
        Assert.Equal(32, g.TripletBeats.Count);
        foreach (var o in onsets)
        {
            int u = g.Quantize(o.Seconds);
            int beat = g.BeatIndex(u);
            Assert.Equal(0, (u - g.BeatStart(beat)) % g.StepAt(u));
            Assert.True(g.IsOnGrid(o.Seconds));
        }
        // Straight songs stay straight.
        var plain = onsets.Where(o => Math.Round(o.Seconds * Fps) % 24 % 6 == 0 && Math.Round(o.Seconds * Fps) / 24 % 2 == 0).ToList();
        Assert.False(BeatGrid.Detect(plain, Fps, unitFrames: 6.0).WithTriplets(plain).HasTriplets);
    }

    [Fact]
    public void GridFollowsStrayExtraFrames()
    {
        // 8-frame sixteenths, but now and then a step lasts 9 frames (as in Maniac Mansion 7),
        // at no steady rate.
        var onsets = new List<Onset>();
        var rng = new Random(7);
        int frame = 0;
        var slipAt = new HashSet<int>();
        for (int step = 0; step < 600; step++)
        {
            if (step % 2 == 0 || rng.Next(3) == 0) onsets.Add(new Onset(frame / Fps, 0.5));
            int len = 8;
            if (rng.Next(9) == 0) { len = 9; slipAt.Add(step); }
            frame += len;
        }
        var plain = BeatGrid.Detect(onsets, Fps);
        var g = plain.WithSlips(onsets);
        Assert.True(g.HasSlips);
        Assert.True(g.Fit > 0.98, $"fit {g.Fit:P0} (was {plain.Fit:P0})");
        Assert.True(g.Fit > plain.Fit + BeatGrid.MinSlipGain);
        Assert.InRange(g.StepFrames, 7.99, 8.01);
        // Time maps back the same way it went in.
        foreach (var o in onsets.Take(200))
            Assert.Equal(o.Seconds, g.SecondsAt(g.ToUnits(o.Seconds)), 6);
        // A song on an even step has nothing to follow.
        var even = Enumerable.Range(0, 300).Select(i => new Onset(i * 8 / Fps, 0.5)).ToList();
        Assert.False(BeatGrid.Detect(even, Fps).WithSlips(even).HasSlips);
    }

    [Fact]
    public void TripletsAreWrittenWithBrackets()
    {
        // Gargoyles' Quest 2 song 12 switches between straight sixteenths and triplets.
        string path = TestFiles.Find("Gargoyles_Quest_2.nsf");
        if (!File.Exists(path)) return;
        var a = SongExporter.Analyze(NsfFile.Load(path), 11, new ExportSettings());
        var g = a.Sheet.Grid;
        Assert.True(g.HasTriplets);
        Assert.True(g.Fit > 0.9, $"fit {g.Fit:P0}");
        Assert.InRange(g.StepFrames, 10.9, 11.1);

        string xmlPath = Path.GetTempFileName();
        MusicXmlWriter.Write(a.Sheet, xmlPath);
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(XmlReader.Create(xmlPath, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore }));
        int open = 0, brackets = 0;
        var measures = doc.GetElementsByTagName("measure").Cast<XmlElement>().ToList();
        foreach (var measure in measures)
        {
            foreach (XmlElement note in measure.GetElementsByTagName("note"))
            {
                if (note["grace"] != null) continue;
                // The written value, shrunk to 2/3 under a triplet, is the duration.
                if (note["type"] is { } type)
                {
                    double q = type.InnerText switch { "whole" => 4, "half" => 2, "quarter" => 1, "eighth" => 0.5, "16th" => 0.25, "32nd" => 0.125, _ => 0.0625 };
                    if (note["dot"] != null) q *= 1.5;
                    if (note["time-modification"] != null) q *= 2.0 / 3;
                    Assert.Equal(q * g.UnitsPerQuarter, int.Parse(note["duration"]!.InnerText), 6);
                }
                foreach (XmlElement t in note.GetElementsByTagName("tuplet"))
                {
                    if (t.GetAttribute("type") == "start") { Assert.Equal(0, open); open++; brackets++; }
                    else { Assert.Equal(1, open); open--; }
                }
            }
        }
        Assert.Equal(0, open);
        Assert.True(brackets > 100, $"{brackets} triplet brackets");
        File.Delete(xmlPath);

        // Turned off, every beat is straight.
        var off = SongExporter.Requantize(NsfFile.Load(path), a, new ExportSettings { Sheet = new Quantizer.Options { Triplets = false } });
        Assert.False(off.Sheet.Grid.HasTriplets);
    }

    [Fact]
    public void SwungPairsAreWrittenEvenWithASwingMark()
    {
        // 16th pairs played 9 + 5 frames: even 16ths in the score, swung in the quantized MIDI.
        var onsets = new List<Onset>();
        for (int pair = 0; pair < 200; pair++)
        {
            onsets.Add(new Onset(pair * 14 / Fps, 1.0));
            onsets.Add(new Onset((pair * 14 + 9) / Fps, 0.5));
        }
        var straight = BeatGrid.Detect(onsets, Fps, unitFrames: 7.0);
        var g = straight.WithSwing(onsets);
        Assert.True(g.HasSwing);
        Assert.Equal("16th", g.SwingNoteName);
        Assert.InRange(g.SwingRatio, 0.62, 0.67);
        Assert.True(g.Fit > 0.99, $"fit {g.Fit:P0}");
        foreach (var o in onsets)
            Assert.Equal(o.Seconds, g.SecondsAt(g.Quantize(o.Seconds)), 2);
        Assert.Equal((2, 1), MusicXmlWriter.SwingRatio(0.66));
        Assert.Equal((3, 1), MusicXmlWriter.SwingRatio(0.75));
        // Even sixteenths are not swing.
        var even = Enumerable.Range(0, 400).Select(i => new Onset(i * 7 / Fps, 1.0)).ToList();
        Assert.False(BeatGrid.Detect(even, Fps, unitFrames: 7.0).WithSwing(even).HasSwing);
    }

    private static string FindTestFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NsfToMidi.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? ".", "test-files");
    }
}
