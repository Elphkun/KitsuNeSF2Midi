using NsfToMidi.Core.Notation;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Conversion;

/// <summary>Everything that decides what a conversion produces. Shared by the CLI and the GUI.</summary>
public sealed class ExportSettings
{
    /// <summary>How much of the song to play.</summary>
    public double Seconds { get; set; } = 120;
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
public sealed record SongAnalysis(int Song, SoundLog Log, SongNotes Notes, QSong Sheet);

public static class SongExporter
{
    public static int FramesFor(NsfFile nsf, double seconds, bool pal)
    {
        ushort speed = pal ? nsf.PalSpeedMicros : nsf.NtscSpeedMicros;
        double rate = speed == 0 ? (pal ? 50.0 : 60.1) : 1_000_000.0 / speed;
        return (int)Math.Ceiling(seconds * rate);
    }

    public static string SongTitle(NsfFile nsf, int song) => $"{nsf.Title} - song {song + 1}";

    /// <summary>Play song (0-based) and work out its notes and score.</summary>
    public static SongAnalysis Analyze(NsfFile nsf, int song, ExportSettings s)
    {
        var log = new NsfPlayer(nsf).Run(song, FramesFor(nsf, s.Seconds, s.Pal), s.Pal);
        var notes = new MidiConverter(s.Midi).ExtractNotes(log);
        return Requantize(nsf, new SongAnalysis(song, log, notes, null!), s);
    }

    /// <summary>Make the score again from already extracted notes (fast: no emulation).</summary>
    public static SongAnalysis Requantize(NsfFile nsf, SongAnalysis a, ExportSettings s)
    {
        string composer = nsf.Artist == "<?>" ? "" : nsf.Artist;
        var q = Quantizer.Quantize(a.Notes, SongTitle(nsf, a.Song), composer, s.Sheet);
        q.Parts.RemoveAll(p => s.SheetExclude.Contains(p.Name));
        foreach (var p in q.Parts)
            if (s.Staves.TryGetValue(p.Name, out var mode)) p.Staff = mode;
        return a with { Sheet = q };
    }

    /// <summary>Write the chosen outputs for an analysed song. Returns the files written.</summary>
    /// <param name="stem">Output path without extension, e.g. "C:\out\Mega_Man_2 - 03".</param>
    public static List<string> Export(NsfFile nsf, SongAnalysis a, string stem, ExportSettings s)
    {
        var written = new List<string>();
        if (s.WriteMidi)
        {
            new MidiConverter(s.Midi).Convert(a.Notes, SongTitle(nsf, a.Song), stem + ".mid");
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
