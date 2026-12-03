namespace NsfToMidi.Core.Notation;

/// <summary>
/// Chooses how to spell a pitch (F# or Gb) the way a musician would:
///   - notes in the key use the key signature's spelling;
///   - in a minor key the raised 6th and 7th are spelled as raised scale steps
///     (F# and E natural in G minor, never Gb or Fb);
///   - other chromatic notes lean toward where the line goes next: a note that rises a
///     semitone is a raised step (C# to D), one that falls a semitone is a lowered step (Ab to G);
///   - anything else falls back to sharps in sharp keys and flats in flat keys.
/// </summary>
public sealed class PitchSpeller
{
    private static readonly string[] Letters = { "C", "D", "E", "F", "G", "A", "B" };
    private static readonly int[] Natural = { 0, 2, 4, 5, 7, 9, 11 };
    // Order sharps and flats are added to a key signature, as letter indices.
    private static readonly int[] SharpOrder = { 3, 0, 4, 1, 5, 2, 6 }; // F C G D A E B
    private static readonly int[] FlatOrder = { 6, 2, 5, 1, 4, 0, 3 };  // B E A D G C F

    private readonly int[] _keyAlter = new int[7];
    private readonly int _fifths;
    private readonly int? _leadingTone, _raisedSixth;

    public PitchSpeller(int fifths, bool minor)
    {
        _fifths = fifths;
        for (int i = 0; i < Math.Abs(fifths); i++)
            _keyAlter[fifths > 0 ? SharpOrder[i] : FlatOrder[i]] = fifths > 0 ? 1 : -1;
        if (minor)
        {
            int majorTonic = ((fifths * 7) % 12 + 12) % 12;
            int tonic = (majorTonic + 9) % 12;
            _leadingTone = (tonic + 11) % 12;
            _raisedSixth = (tonic + 9) % 12;
        }
    }

    private int KeyPc(int letter) => ((Natural[letter] + _keyAlter[letter]) % 12 + 12) % 12;

    /// <summary>Step, alter and octave for a MIDI key, given the next pitch in the line (if any).</summary>
    public (string Step, int Alter, int Octave) Spell(int key, int? next = null)
    {
        int pc = ((key % 12) + 12) % 12;
        for (int l = 0; l < 7; l++)
            if (KeyPc(l) == pc) return Make(key, l, _keyAlter[l]);

        var up = Candidate(key, pc, raise: true);
        var down = Candidate(key, pc, raise: false);
        if (pc == _leadingTone || pc == _raisedSixth) return up;

        // Prefer the simpler spelling (B natural over Cb in F major), then follow the line.
        int au = Math.Abs(up.Alter), ad = Math.Abs(down.Alter);
        if (au != ad) return au < ad ? up : down;
        if (next is int n && n - key == 1) return up;
        if (next is int m && m - key == -1) return down;
        return _fifths >= 0 ? up : down;
    }

    // A chromatic note sits between two key notes a whole tone apart: spell it as the
    // lower one raised, or the upper one lowered.
    private (string Step, int Alter, int Octave) Candidate(int key, int pc, bool raise)
    {
        int from = ((pc + (raise ? -1 : 1)) % 12 + 12) % 12;
        for (int l = 0; l < 7; l++)
            if (KeyPc(l) == from) return Make(key, l, _keyAlter[l] + (raise ? 1 : -1));
        return Make(key, 0, 0); // not reached for diatonic keys
    }

    /// <summary>
    /// The accidental a trill's upper note needs above the trill sign, or null if the key
    /// signature already gives it. The upper note is always the next letter up.
    /// </summary>
    public string? TrillAccidental((string Step, int Alter, int Octave) main, int mainKey, int upperKey)
    {
        int letter = Array.IndexOf(Letters, main.Step);
        int next = (letter + 1) % 7;
        int naturalPc = Natural[next];
        int upperPc = ((upperKey % 12) + 12) % 12;
        int alter = ((upperPc - naturalPc + 18) % 12) - 6;   // -6..5, nearest alteration
        if (alter == _keyAlter[next]) return null;
        return alter switch { 0 => "natural", 1 => "sharp", -1 => "flat", 2 => "double-sharp", -2 => "flat-flat", _ => null };
    }

    private static (string, int, int) Make(int key, int letter, int alter)
    {
        // B# belongs to the octave below, Cb to the one above.
        int octave = (key - alter - Natural[letter]) / 12 - 1;
        return (Letters[letter], alter, octave);
    }
}
