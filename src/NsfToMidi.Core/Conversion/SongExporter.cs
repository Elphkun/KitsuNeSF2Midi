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
    public Dictionary<string, StaffMode> Staves { get; } = new();
    /// <summary>Channels to leave out of the score and the quantized MIDI.</summary>
    public HashSet<string> SheetExclude { get; } = new();

    public bool WriteMidi { get; set; } = true;
    public bool WriteMusicXml { get; set; } = true;
    public bool WriteQuantizedMidi { get; set; } = true;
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
        if (s.WriteQuantizedMidi)
        {
            QuantizedMidi.Write(a.Sheet, stem + " (quantized).mid", s.Notation);
            written.Add(stem + " (quantized).mid");
        }
        return written;
    }

    public static string KeyName(int fifths, bool minor)
    {
        string[] major = { "Cb", "Gb", "Db", "Ab", "Eb", "Bb", "F", "C", "G", "D", "A", "E", "B", "F#", "C#" };
        string[] minorNames = { "Ab", "Eb", "Bb", "F", "C", "G", "D", "A", "E", "B", "F#", "C#", "G#", "D#", "A#" };
        return minor ? minorNames[fifths + 7] + " minor" : major[fifths + 7] + " major";
    }
}
