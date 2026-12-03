namespace NsfToMidi.Core.Midi;

/// <summary>One MIDI event at an absolute tick.</summary>
public readonly record struct MidiEvent(long Tick, byte[] Data, int Order = 1)
{
    public static MidiEvent NoteOn(long tick, int ch, int key, int vel) => new(tick, new[] { (byte)(0x90 | ch), (byte)key, (byte)vel }, 2);
    public static MidiEvent NoteOff(long tick, int ch, int key) => new(tick, new[] { (byte)(0x80 | ch), (byte)key, (byte)0 }, 0);
    public static MidiEvent Control(long tick, int ch, int cc, int value) => new(tick, new[] { (byte)(0xB0 | ch), (byte)cc, (byte)value }, 1);
    public static MidiEvent Program(long tick, int ch, int program) => new(tick, new[] { (byte)(0xC0 | ch), (byte)program }, 1);

    /// <summary>Pitch bend, -8192..8191 (0 = centre).</summary>
    public static MidiEvent PitchBend(long tick, int ch, int bend)
    {
        int v = Math.Clamp(bend + 8192, 0, 16383);
        return new(tick, new[] { (byte)(0xE0 | ch), (byte)(v & 0x7F), (byte)(v >> 7) }, 1);
    }

    public static MidiEvent Meta(long tick, byte type, byte[] payload)
    {
        var data = new List<byte> { 0xFF, type };
        data.AddRange(MidiWriter.VarLen(payload.Length));
        data.AddRange(payload);
        return new(tick, data.ToArray(), 1);
    }

    public static MidiEvent TrackName(string name) => Meta(0, 0x03, System.Text.Encoding.Latin1.GetBytes(name));

    public static MidiEvent Tempo(long tick, int microsPerQuarter) =>
        Meta(tick, 0x51, new[] { (byte)(microsPerQuarter >> 16), (byte)(microsPerQuarter >> 8), (byte)microsPerQuarter });

    /// <param name="clocksPerClick">MIDI clocks per metronome click: 24 = a quarter, 36 = a dotted quarter.</param>
    public static MidiEvent TimeSignature(long tick, int num, int denPow2, int clocksPerClick = 24) =>
        Meta(tick, 0x58, new[] { (byte)num, (byte)denPow2, (byte)clocksPerClick, (byte)8 });
}

/// <summary>A track: a name and a list of events in any order (sorted on write).</summary>
public sealed class MidiTrack
{
    public List<MidiEvent> Events { get; } = new();
    public MidiTrack(string name) => Events.Add(MidiEvent.TrackName(name));
}

/// <summary>Writes Standard MIDI Files (format 1).</summary>
public static class MidiWriter
{
    public static void Write(string path, IReadOnlyList<MidiTrack> tracks, int ticksPerQuarter)
    {
        using var fs = File.Create(path);
        Write(fs, tracks, ticksPerQuarter);
    }

    public static void Write(Stream stream, IReadOnlyList<MidiTrack> tracks, int ticksPerQuarter)
    {
        var w = new BinaryWriter(stream);
        w.Write("MThd"u8);
        BE32(w, 6);
        BE16(w, 1);
        BE16(w, tracks.Count);
        BE16(w, ticksPerQuarter);

        foreach (var track in tracks)
        {
            var body = new MemoryStream();
            long last = 0;
            // Stable sort: by tick, then note-offs before other events before note-ons.
            var ordered = track.Events.Select((e, i) => (e, i))
                .OrderBy(x => x.e.Tick).ThenBy(x => x.e.Order).ThenBy(x => x.i).Select(x => x.e);
            foreach (var e in ordered)
            {
                body.Write(VarLen((int)(e.Tick - last)));
                body.Write(e.Data);
                last = e.Tick;
            }
            body.Write(new byte[] { 0x00, 0xFF, 0x2F, 0x00 }); // end of track

            w.Write("MTrk"u8);
            BE32(w, (int)body.Length);
            w.Write(body.ToArray());
        }
        w.Flush();
    }

    internal static byte[] VarLen(int value)
    {
        if (value < 0) value = 0;
        var bytes = new Stack<byte>();
        bytes.Push((byte)(value & 0x7F));
        while ((value >>= 7) > 0) bytes.Push((byte)((value & 0x7F) | 0x80));
        return bytes.ToArray();
    }

    private static void BE16(BinaryWriter w, int v) { w.Write((byte)(v >> 8)); w.Write((byte)v); }
    private static void BE32(BinaryWriter w, int v) { w.Write((byte)(v >> 24)); w.Write((byte)(v >> 16)); w.Write((byte)(v >> 8)); w.Write((byte)v); }
}
