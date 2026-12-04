using NsfToMidi.Core.Notation;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Conversion;

/// <summary>Everything that decides what a conversion produces. Shared by the CLI and the GUI.</summary>
public sealed class ExportSettings
{
    /// <summary>How much of the song to play when no loop is looked for, or none is found.</summary>
    public double Seconds { get; set; } = 120;
    /// <summary>Look for where the song loops (or ends) and stop there instead of at <see cref="Seconds"/>.</summary>
    public bool DetectLoop { get; set; } = true;
    /// <summary>How many times the loop plays in the MIDI file (after the intro).</summary>
    public int MidiLoops { get; set; } = 2;
    /// <summary>Longest a song is played while looking for its loop.</summary>
    public const double SearchSeconds = 600;
    public bool Pal { get; set; }

    public ConversionOptions Midi { get; set; } = new();
    public Quantizer.Options Sheet { get; set; } = new();
    public NotationOptions Notation { get; set; } = new();
    /// <summary>Staff layout per channel name; channels not listed use Auto.</summary>
    public Dictionary<string, StaffMode> Staves { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Channels to leave out of the score and the quantized MIDI.</summary>
    public HashSet<string> SheetExclude { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Skip songs shorter than this many seconds (0 = keep all). A song's length is how long it
    /// plays before it repeats or stops, so a sound effect that loops (an alarm) still counts as short.
    /// </summary>
    public double MinSeconds { get; set; }

    public bool WriteMidi { get; set; } = true;
    public bool WriteMusicXml { get; set; } = true;
    public bool WriteQuantizedMidi { get; set; } = true;
    /// <summary>Also write each part of the score as its own MusicXML file, "&lt;name&gt; - Pulse 1.musicxml".</summary>
    public bool WritePartFiles { get; set; }
}

/// <summary>A song played and analysed: the raw notes and the score made from them.</summary>
/// <param name="AllNotes">Every note in the played log.</param>
/// <param name="Loop">Where the song loops or ends (NotFound when not looked for).</param>
public sealed record SongAnalysis(int Song, SoundLog Log, SongNotes AllNotes, LoopInfo Loop)
{
    /// <summary>The notes that matter: up to the MIDI's end, and at least two passes of the loop (the score needs to see it repeat).</summary>
    public SongNotes Notes { get; init; } = AllNotes;
    public QSong Sheet { get; init; } = null!;
    /// <summary>Where the MIDI and the preview stop, in seconds.</summary>
    public double MidiEnd { get; init; }
}

public static class SongExporter
{
    public static int FramesFor(NsfFile nsf, double seconds, bool pal)
    {
        ushort speed = pal ? nsf.PalSpeedMicros : nsf.NtscSpeedMicros;
        double rate = speed == 0 ? (pal ? 50.0 : 60.1) : 1_000_000.0 / speed;
        return (int)Math.Ceiling(seconds * rate);
    }

    /// <summary>"120 → 131 (bar 10) → 143 (bar 21)", or null when the tempo never changes.</summary>
    public static string? TempoChanges(QSong q)
    {
        var g = q.Grid;
        if (!g.HasTempoChanges) return null;
        var parts = new List<string> { $"{g.BeatBpmAt(g.Sections[0].FromUnit):F0}" };
        foreach (var s in g.Sections.Skip(1))
            parts.Add($"{g.BeatBpmAt(s.FromUnit):F0} (bar {q.BarNumber(s.FromUnit)})");
        return string.Join(" → ", parts);
    }

    public static string SongTitle(NsfFile nsf, int song) => $"{nsf.Title} - song {song + 1}";

    /// <summary>Play song (0-based) and work out its notes and score.</summary>
    public static SongAnalysis Analyze(NsfFile nsf, int song, ExportSettings s)
    {
        var log = new NsfPlayer(nsf).Run(song, FramesFor(nsf, s.DetectLoop ? ExportSettings.SearchSeconds : s.Seconds, s.Pal), s.Pal);
        var loop = s.DetectLoop ? LoopFinder.Find(log) : LoopInfo.NotFound;
        var notes = new MidiConverter(s.Midi).ExtractNotes(log);
        return Requantize(nsf, new SongAnalysis(song, log, notes, loop), s);
    }

    /// <summary>Where playback stops: after the intro and N loops, just after the song ends, or at the fallback length.</summary>
    public static double PlayEnd(LoopInfo loop, int loops, double fallbackSeconds) => loop.Kind switch
    {
        LoopKind.Loops => loop.StartSeconds + Math.Max(1, loops) * loop.LengthSeconds,
        LoopKind.Ends => loop.EndSeconds + 0.5,
        _ => fallbackSeconds,
    };

    /// <summary>
    /// How long a song plays before anything repeats: the intro plus one pass of its loop, or up
    /// to where it stops. Null when neither was found (a long song, or one that never settles).
    /// </summary>
    public static double? UniqueSeconds(LoopInfo loop) => loop.Kind switch
    {
        LoopKind.Loops => loop.StartSeconds + loop.LengthSeconds,
        LoopKind.Ends => loop.EndSeconds,
        _ => null,
    };

    /// <summary>Play a song just far enough to find its loop, and say how long it is (see <see cref="UniqueSeconds"/>).</summary>
    public static double? MeasureSeconds(NsfFile nsf, int song, bool pal = false) =>
        UniqueSeconds(LoopFinder.Find(new NsfPlayer(nsf).Run(song, FramesFor(nsf, ExportSettings.SearchSeconds, pal), pal)));

    /// <summary>A song to skip under <see cref="ExportSettings.MinSeconds"/>: short before it repeats or stops.</summary>
    public static bool IsShort(LoopInfo loop, double minSeconds) =>
        minSeconds > 0 && UniqueSeconds(loop) is double t && t < minSeconds;

    /// <summary>Make the score again from already extracted notes (fast: no emulation).</summary>
    public static SongAnalysis Requantize(NsfFile nsf, SongAnalysis a, ExportSettings s)
    {
        string composer = nsf.Artist == "<?>" ? "" : nsf.Artist;
        double midiEnd = PlayEnd(a.Loop, s.MidiLoops, s.Seconds);
        var notes = a.AllNotes.Trim(Math.Max(midiEnd, PlayEnd(a.Loop, 2, s.Seconds)));
        var q = Quantizer.Quantize(notes, SongTitle(nsf, a.Song), composer, s.Sheet);
        q.Parts.RemoveAll(p => s.SheetExclude.Contains(p.Name));
        RepeatMarks.Apply(q, a.Loop);
        foreach (var p in q.Parts)
            if (s.Staves.TryGetValue(p.Name, out var mode)) p.Staff = mode;
        return a with { Notes = notes, Sheet = q, MidiEnd = midiEnd };
    }

    /// <summary>Write the chosen outputs for an analysed song. Returns the files written.</summary>
    /// <param name="stem">Output path without extension, e.g. "C:\out\Mega_Man_2 - 03".</param>
    public static List<string> Export(NsfFile nsf, SongAnalysis a, string stem, ExportSettings s)
    {
        var written = new List<string>();
        if (s.WriteMidi)
        {
            new MidiConverter(s.Midi).Convert(a.Notes.Trim(a.MidiEnd), SongTitle(nsf, a.Song), stem + ".mid");
            written.Add(stem + ".mid");
        }
        if (s.WriteMusicXml)
        {
            MusicXmlWriter.Write(a.Sheet, stem + ".musicxml", s.Notation);
            written.Add(stem + ".musicxml");
        }
        if (s.WritePartFiles)
            foreach (var p in a.Sheet.Parts.Where(p => p.Notes.Count > 0))
            {
                string file = $"{stem} - {SafeFileName(p.Name)}.musicxml";
                MusicXmlWriter.Write(a.Sheet, file, s.Notation, only: p);
                written.Add(file);
            }
        if (s.WriteQuantizedMidi)
        {
            QuantizedMidi.Write(a.Sheet, stem + " (quantized).mid", s.Notation);
            written.Add(stem + " (quantized).mid");
        }
        return written;
    }

    /// <summary>The channels a song uses, by name ("Pulse 1", "Triangle", "Kicks &amp; toms"...).</summary>
    public static List<string> ChannelNames(SongNotes notes) =>
        notes.Tonal.Where(t => t.Notes.Count > 0).Select(t => t.Name)
            .Concat(notes.Drums.Where(d => d.Hits.Count > 0).Select(d => d.Name)).ToList();

    /// <summary>"auto", "treble", "treble8va", "bass", "bass8vb" or "grand" (case and spaces ignored).</summary>
    public static StaffMode? ParseStaff(string text) => text.Replace(" ", "").Replace("-", "").ToLowerInvariant() switch
    {
        "auto" => StaffMode.Auto,
        "treble" => StaffMode.Treble,
        "treble8va" or "8va" => StaffMode.Treble8va,
        "bass" => StaffMode.Bass,
        "bass8vb" or "8vb" => StaffMode.Bass8vb,
        "grand" or "grandstaff" or "piano" => StaffMode.Grand,
        _ => null,
    };

    /// <summary>A note name like "C4", "Bb3" or "F#3" (C4 = middle C), or a MIDI key number.</summary>
    public static int? ParseKey(string text)
    {
        text = text.Trim();
        if (int.TryParse(text, out int key)) return key is >= 0 and <= 127 ? key : null;
        if (text.Length < 2) return null;
        int pc = char.ToUpperInvariant(text[0]) switch { 'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, 'B' => 11, _ => -1 };
        if (pc < 0) return null;
        int i = 1;
        for (; i < text.Length && text[i] is '#' or 'b'; i++) pc += text[i] == '#' ? 1 : -1;
        if (!int.TryParse(text[i..], out int octave)) return null;
        key = (octave + 1) * 12 + pc;
        return key is >= 0 and <= 127 ? key : null;
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).ToHashSet();
        return new string(name.Select(c => bad.Contains(c) ? '-' : c).ToArray());
    }

    public static string KeyName(int fifths, bool minor)
    {
        string[] major = { "Cb", "Gb", "Db", "Ab", "Eb", "Bb", "F", "C", "G", "D", "A", "E", "B", "F#", "C#" };
        string[] minorNames = { "Ab", "Eb", "Bb", "F", "C", "G", "D", "A", "E", "B", "F#", "C#", "G#", "D#", "A#" };
        return minor ? minorNames[fifths + 7] + " minor" : major[fifths + 7] + " major";
    }
}
