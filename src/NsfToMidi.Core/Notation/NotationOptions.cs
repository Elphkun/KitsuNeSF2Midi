namespace NsfToMidi.Core.Notation;

/// <summary>How a part is laid out on the page.</summary>
public enum StaffMode
{
    /// <summary>Pick from the part's range: treble, bass, treble 8va, or two staves if it's very wide.</summary>
    Auto,
    Treble,
    /// <summary>Treble clef sounding an octave higher, for very high parts.</summary>
    Treble8va,
    Bass,
    /// <summary>Two staves like piano music: notes from middle C up on treble, the rest on bass.</summary>
    Grand,
    /// <summary>Bass clef sounding an octave lower, for very low parts. Never picked by Auto.</summary>
    Bass8vb,
}

/// <summary>How fast arpeggios (several short notes inside one grid step) are written.</summary>
public enum ArpeggioStyle
{
    /// <summary>As one chord: what the arpeggio outlines.</summary>
    Chord,
    /// <summary>Only the note it lands on: the simplest to read.</summary>
    LastNote,
}

/// <summary>Choices that trade readability against detail when writing the score.</summary>
public sealed class NotationOptions
{
    /// <summary>Write grace notes (quick notes leading into a held one).</summary>
    public bool GraceNotes { get; set; } = true;
    /// <summary>Write slides and sweeps as scoop/plop/falloff/doit marks.</summary>
    public bool Articulations { get; set; } = true;
    /// <summary>How many notes the dynamics are smoothed over (1 = every change, 0 = no dynamics).</summary>
    public int DynamicsWindow { get; set; } = 9;
    /// <summary>Let Auto put a very wide part on two staves. Off = always one staff.</summary>
    public bool AutoGrandStaff { get; set; } = true;
    /// <summary>Lowest MIDI key on the treble staff of a grand staff (60 = middle C).</summary>
    public int GrandStaffSplit { get; set; } = 60;
    /// <summary>On a grand staff, notes this many semitones either side of the split stay on the
    /// staff the line is already on, so a run around the split doesn't hop between staves.
    /// 0 = strict split.</summary>
    public int GrandStaffBand { get; set; } = 4;

    /// <summary>Few marks, simplest rhythms: for sight reading.</summary>
    public static NotationOptions Readable => new() { GraceNotes = false, Articulations = false, DynamicsWindow = 15 };
    /// <summary>The defaults.</summary>
    public static NotationOptions Balanced => new();
    /// <summary>Everything the music does, even if busy.</summary>
    public static NotationOptions Detailed => new() { GraceNotes = true, Articulations = true, DynamicsWindow = 1 };
}
