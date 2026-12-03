using NsfToMidi.Core.Apu;
using NsfToMidi.Core.Midi;
using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Conversion;

public sealed class ConversionOptions
{
    /// <summary>Write vibrato and slides as pitch bend. Off = every note sits exactly on its key.</summary>
    public bool PitchBend { get; init; } = true;
    /// <summary>Pitch bend range in semitones (sent to each channel as RPN 0).</summary>
    public int BendRange { get; init; } = 24;
    /// <summary>Write volume changes inside a note (envelopes, fades) as CC11 expression.</summary>
    public bool Expression { get; init; } = true;
    /// <summary>Tempo written to the file. Until tempo detection exists (step 3) this only sets the grid notation software shows.</summary>
    public double Bpm { get; init; } = 120;
    public int TicksPerQuarter { get; init; } = 480;

    // General MIDI programs (0-based).
    public int PulseProgram { get; init; } = 80;     // Lead 1 (square)
    public int TriangleProgram { get; init; } = 33;  // Electric Bass (finger)

    /// <summary>Drum key for a noise hit: (period index 0-15, short mode) -> GM drum key.</summary>
    public Func<int, bool, int> NoiseDrumKey { get; init; } = DefaultNoiseKey;

    public static int DefaultNoiseKey(int period, bool shortMode) =>
        shortMode ? 56 /* cowbell */ : period switch
        {
            <= 4 => 42,  // closed hi-hat
            <= 9 => 38,  // snare
            _ => 36,     // kick
        };
}

/// <summary>What one channel produced, for summaries and later processing.</summary>
public sealed record ChannelResult(string Name, int NoteCount);

/// <summary>Converts a song's sound log to a Standard MIDI File.</summary>
public sealed class MidiConverter
{
    private readonly ConversionOptions _o;

    public MidiConverter(ConversionOptions? options = null) => _o = options ?? new ConversionOptions();

    public IReadOnlyList<ChannelResult> Convert(SoundLog log, string title, string outputPath)
    {
        var (tracks, results) = BuildTracks(log, title);
        MidiWriter.Write(outputPath, tracks, _o.TicksPerQuarter);
        return results;
    }

    public (List<MidiTrack> Tracks, List<ChannelResult> Results) BuildTracks(SoundLog log, string title)
    {
        // Four samples per frame: the APU updates envelopes and counters 240 times a second.
        var frames = ApuFrameDecoder.Decode(log, 4).ToList();
        double clock = log.CpuClock;

        var tracks = new List<MidiTrack>();
        var results = new List<ChannelResult>();

        var conductor = new MidiTrack(title);
        conductor.Events.Add(MidiEvent.Tempo(0, (int)Math.Round(60_000_000 / _o.Bpm)));
        conductor.Events.Add(MidiEvent.TimeSignature(0, 4, 2));
        tracks.Add(conductor);

        void Tonal(string name, int ch, int program, Func<ApuFrame, ChannelState> pick, Func<int, double> pitch, bool canRetrigger)
        {
            var extractor = new NoteExtractor
            {
                UseRetriggers = canRetrigger && NoteExtractor.RetriggersAreMeaningful(frames.Select(pick), 4),
            };
            var notes = extractor.Extract(frames.Select(f => (f.Seconds, pick(f))), pitch);
            tracks.Add(TonalTrack(name, ch, program, notes));
            results.Add(new ChannelResult(name, notes.Count));
        }

        Tonal("Pulse 1", 0, _o.PulseProgram, f => f.Pulse1, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(p, clock)), true);
        Tonal("Pulse 2", 1, _o.PulseProgram, f => f.Pulse2, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(p, clock)), true);
        Tonal("Triangle", 2, _o.TriangleProgram, f => f.Triangle, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.TriangleFrequency(p, clock)), false);

        var noise = DrumExtractor.Noise(frames.Select(f => (f.Seconds, f.Noise)), _o.NoiseDrumKey);
        tracks.Add(DrumTrack("Noise", noise));
        results.Add(new ChannelResult("Noise", noise.Count));

        // Each distinct DPCM sample gets its own drum key, in order of first use.
        var dpcmKeys = new Dictionary<(ushort, int), int>();
        int[] keyPool = { 35, 40, 37, 39, 41, 43, 45, 47, 48, 50, 49, 51, 52, 53, 54, 55, 57, 59, 60, 61, 62, 63, 64 };
        int DpcmKey(ushort addr, int len)
        {
            if (!dpcmKeys.TryGetValue((addr, len), out int k))
                dpcmKeys[(addr, len)] = k = keyPool[Math.Min(dpcmKeys.Count, keyPool.Length - 1)];
            return k;
        }
        double CycleToSeconds(long c) => (c - log.FirstFrameCycle) / clock;
        var triggers = frames.SelectMany(f => f.DmcTriggers).Select(t => (CycleToSeconds(t.Cycle), t));
        var dpcm = DrumExtractor.Dpcm(triggers, clock, log.Pal, DpcmKey);
        if (dpcm.Count > 0)
        {
            tracks.Add(DrumTrack("DPCM", dpcm));
            results.Add(new ChannelResult($"DPCM ({dpcmKeys.Count} samples)", dpcm.Count));
        }

        return (tracks, results);
    }

    private long Tick(double seconds) => (long)Math.Round(seconds * _o.Bpm / 60.0 * _o.TicksPerQuarter);

    // NES volume is linear in amplitude, but MIDI velocity and expression are heard on a
    // roughly squared curve (General MIDI). A square-root mapping makes MIDI loudness
    // track the NES volume. The original NSF2MIDI does the same (e.g. volume 12 -> 113).
    private static int Velocity(int volume) => Math.Clamp((int)Math.Round(127 * Math.Sqrt(volume / 15.0)), 1, 127);

    private static int Expression(int volume, int peak) => peak <= 0 ? 0 : (int)Math.Round(127 * Math.Sqrt((double)volume / peak));

    private MidiTrack TonalTrack(string name, int ch, int program, List<ExtractedNote> notes)
    {
        var t = new MidiTrack(name);
        t.Events.Add(MidiEvent.Program(0, ch, program));
        if (_o.PitchBend)
        {
            // RPN 0 (pitch bend sensitivity) = BendRange semitones.
            t.Events.Add(MidiEvent.Control(0, ch, 101, 0));
            t.Events.Add(MidiEvent.Control(0, ch, 100, 0));
            t.Events.Add(MidiEvent.Control(0, ch, 6, _o.BendRange));
            t.Events.Add(MidiEvent.Control(0, ch, 38, 0));
            t.Events.Add(MidiEvent.Control(0, ch, 101, 127));
            t.Events.Add(MidiEvent.Control(0, ch, 100, 127));
        }

        int lastBend = 0, lastExpr = 127;
        if (_o.Expression) t.Events.Add(MidiEvent.Control(0, ch, 11, 127));

        foreach (var n in notes)
        {
            long on = Tick(n.Start), off = Math.Max(Tick(n.End), on + 1);

            if (_o.PitchBend)
            {
                // Bend at the note's start, then wherever it moves by more than ~2 cents.
                int Bend(double pitch) => (int)Math.Round((pitch - n.Key) / _o.BendRange * 8192);
                int first = Bend(n.Points[0].Pitch);
                if (first != lastBend) { t.Events.Add(MidiEvent.PitchBend(on, ch, first)); lastBend = first; }
                foreach (var p in n.Points.Skip(1))
                {
                    int b = Bend(p.Pitch);
                    if (Math.Abs(b - lastBend) * _o.BendRange * 100 / 8192.0 >= 2)
                    {
                        t.Events.Add(MidiEvent.PitchBend(Tick(p.Seconds), ch, b));
                        lastBend = b;
                    }
                }
            }

            if (_o.Expression)
            {
                if (lastExpr != 127) { t.Events.Add(MidiEvent.Control(on, ch, 11, 127)); lastExpr = 127; }
                foreach (var p in n.Points)
                {
                    int e = Expression(p.Volume, n.PeakVolume);
                    if (e != lastExpr) { t.Events.Add(MidiEvent.Control(Math.Max(Tick(p.Seconds), on), ch, 11, e)); lastExpr = e; }
                }
            }

            t.Events.Add(MidiEvent.NoteOn(on, ch, n.Key, Velocity(n.PeakVolume)));
            t.Events.Add(MidiEvent.NoteOff(off, ch, n.Key));
        }
        return t;
    }

    private MidiTrack DrumTrack(string name, List<DrumHit> hits)
    {
        const int ch = 9;
        var t = new MidiTrack(name);
        foreach (var h in hits)
        {
            long on = Tick(h.Start), off = Math.Max(Tick(h.End), on + 1);
            t.Events.Add(MidiEvent.NoteOn(on, ch, h.Key, h.Velocity > 15 ? h.Velocity : Velocity(h.Velocity)));
            t.Events.Add(MidiEvent.NoteOff(off, ch, h.Key));
        }
        return t;
    }
}
