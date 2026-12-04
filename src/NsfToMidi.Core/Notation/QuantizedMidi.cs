using NsfToMidi.Core.Midi;

namespace NsfToMidi.Core.Notation;

/// <summary>Writes a quantized song as a clean MIDI file: real tempo, notes on the grid, no bends.</summary>
public static class QuantizedMidi
{
    public static void Write(QSong song, string path, NotationOptions? options = null, int ticksPerQuarter = 480)
    {
        var g = song.Grid;
        int ticksPerUnit = ticksPerQuarter / g.UnitsPerQuarter;
        int firstUnit = song.Parts.SelectMany(p => p.Notes).Select(n => n.Start).DefaultIfEmpty(0).Min();
        int barZero = g.BarStartAtOrBefore(firstUnit);
        // A swung song is written even but played long-short, so its notes go back to where they were played.
        long Tick(int unit) => (long)Math.Round((g.Unswing(unit) - barZero) * ticksPerUnit);

        var tracks = new List<MidiTrack>();
        var conductor = new MidiTrack(song.Title);
        conductor.Events.Add(MidiEvent.Tempo(0, (int)Math.Round(60_000_000 / g.BpmAt(barZero))));
        foreach (var sec in g.Sections.Skip(1))
            if (sec.FromUnit > barZero)
                conductor.Events.Add(MidiEvent.Tempo(Tick(sec.FromUnit), (int)Math.Round(60_000_000 / g.BpmAt(sec.FromUnit))));
        conductor.Events.Add(MidiEvent.TimeSignature(0, g.BeatsPerBar, g.BeatType == 8 ? 3 : 2, g.IsCompound ? 36 : 24));
        int sf = song.KeyFifths;
        conductor.Events.Add(MidiEvent.Meta(0, 0x59, new[] { (byte)(sbyte)sf, (byte)(song.KeyIsMinor ? 1 : 0) }));
        tracks.Add(conductor);

        foreach (var p in song.Parts)
        {
            var t = new MidiTrack(p.Name);
            int ch = p.MidiChannel;
            if (!p.IsDrums) t.Events.Add(MidiEvent.Program(0, ch, p.Program));
            foreach (var n in p.Notes)
            {
                int vel = Math.Clamp((int)Math.Round(127 * Math.Sqrt(Math.Max(n.Volume, 1) / 15.0)), 1, 127);
                if (p.IsDrums) vel = n.Volume > 15 ? n.Volume : vel;
                long on = Tick(n.Start), off = Tick(n.End);
                // Grace notes: a 32nd-ish blip just before the beat.
                long g32 = Math.Max(1, ticksPerQuarter / 8);
                for (int i = 0; options?.GraceNotes != false && i < n.Grace.Count; i++)
                {
                    long gs = Math.Max(0, on - g32 * (n.Grace.Count - i));
                    t.Events.Add(MidiEvent.NoteOn(gs, ch, n.Grace[i], vel));
                    t.Events.Add(MidiEvent.NoteOff(gs + g32, ch, n.Grace[i]));
                }
                if (n.TrillUpper is int upper)
                {
                    // Play the trill as alternating 32nd notes.
                    long step = Math.Max(1, ticksPerQuarter / 8);
                    bool top = false;
                    for (long tt = on; tt < off; tt += step, top = !top)
                    {
                        int k = top ? upper : n.Keys[0];
                        t.Events.Add(MidiEvent.NoteOn(tt, ch, k, vel));
                        t.Events.Add(MidiEvent.NoteOff(Math.Min(off, tt + step), ch, k));
                    }
                    continue;
                }
                foreach (int k in n.Keys)
                {
                    t.Events.Add(MidiEvent.NoteOn(on, ch, k, vel));
                    t.Events.Add(MidiEvent.NoteOff(off, ch, k));
                }
            }
            tracks.Add(t);
        }
        MidiWriter.Write(path, tracks, ticksPerQuarter);
    }
}
