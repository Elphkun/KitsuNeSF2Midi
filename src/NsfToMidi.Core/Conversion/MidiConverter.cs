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
    public int SawProgram { get; init; } = 81;       // Lead 2 (sawtooth)
    public int FdsProgram { get; init; } = 82;       // Lead 3 (calliope): a soft wavetable lead

    /// <summary>Move drum blips played on the triangle or pulse channels (kicks, toms) to a drum channel.</summary>
    public bool TonalDrums { get; init; } = true;

    /// <summary>Channels (by name, e.g. "Pulse 2") to leave out of the MIDI file.</summary>
    public IReadOnlySet<string> ExcludeChannels { get; init; } = new HashSet<string>();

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

public sealed record TonalChannel(string Name, int MidiChannel, int Program, List<ExtractedNote> Notes);
public sealed record DrumChannel(string Name, List<DrumHit> Hits, int DistinctSounds);

/// <summary>All the notes found in a song, channel by channel.</summary>
public sealed class SongNotes
{
    public double FrameRate { get; init; }
    public List<TonalChannel> Tonal { get; } = new();
    public List<DrumChannel> Drums { get; } = new();

    /// <summary>The same song cut off at <paramref name="end"/> seconds.</summary>
    public SongNotes Trim(double end)
    {
        var t = new SongNotes { FrameRate = FrameRate };
        foreach (var ch in Tonal)
        {
            var notes = new List<ExtractedNote>();
            foreach (var n in ch.Notes.Where(n => n.Start < end))
            {
                if (n.End <= end) { notes.Add(n); continue; }
                var cut = new ExtractedNote { Start = n.Start, End = end, Key = n.Key, PeakVolume = n.PeakVolume };
                cut.Points.AddRange(n.Points.Where(p => p.Seconds < end));
                notes.Add(cut);
            }
            t.Tonal.Add(ch with { Notes = notes });
        }
        foreach (var d in Drums)
        {
            var hits = d.Hits.Where(h => h.Start < end).Select(h => h.End > end ? h with { End = end } : h).ToList();
            t.Drums.Add(d with { Hits = hits });
        }
        return t;
    }
}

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

    public (List<MidiTrack> Tracks, List<ChannelResult> Results) BuildTracks(SoundLog log, string title) =>
        BuildTracks(ExtractNotes(log), title);

    public IReadOnlyList<ChannelResult> Convert(SongNotes song, string title, string outputPath)
    {
        var (tracks, results) = BuildTracks(song, title);
        MidiWriter.Write(outputPath, tracks, _o.TicksPerQuarter);
        return results;
    }

    public (List<MidiTrack> Tracks, List<ChannelResult> Results) BuildTracks(SongNotes song, string title)
    {
        var tracks = new List<MidiTrack>();
        var results = new List<ChannelResult>();

        var conductor = new MidiTrack(title);
        conductor.Events.Add(MidiEvent.Tempo(0, (int)Math.Round(60_000_000 / _o.Bpm)));
        conductor.Events.Add(MidiEvent.TimeSignature(0, 4, 2));
        tracks.Add(conductor);

        foreach (var c in song.Tonal)
        {
            if (_o.ExcludeChannels.Contains(c.Name)) continue;
            tracks.Add(TonalTrack(c.Name, c.MidiChannel, c.Program, c.Notes));
            results.Add(new ChannelResult(c.Name, c.Notes.Count));
        }
        foreach (var d in song.Drums)
        {
            if (d.Name == "DPCM" && d.Hits.Count == 0) continue;
            if (_o.ExcludeChannels.Contains(d.Name)) continue;
            tracks.Add(DrumTrack(d.Name, d.Hits));
            results.Add(new ChannelResult(d.Name == "DPCM" ? $"DPCM ({d.DistinctSounds} samples)" : d.Name, d.Hits.Count));
        }
        return (tracks, results);
    }

    /// <summary>Find the notes and drum hits in every channel, before any MIDI is written.</summary>
    public SongNotes ExtractNotes(SoundLog log)
    {
        // Four samples per frame: the APU updates envelopes and counters 240 times a second.
        var frames = ApuFrameDecoder.Decode(log, 4).ToList();
        double clock = log.CpuClock;
        var song = new SongNotes { FrameRate = log.FrameRate };

        void Tonal(string name, int ch, int program, Func<ApuFrame, ChannelState> pick, Func<int, double> pitch, bool canRetrigger)
        {
            var extractor = new NoteExtractor
            {
                UseRetriggers = canRetrigger && NoteExtractor.RetriggersAreMeaningful(frames.Select(pick), 4),
                IgnoreOneStepRises = NoteExtractor.HasTremolo(frames.Select(pick), 4),
            };
            song.Tonal.Add(new TonalChannel(name, ch, program, extractor.Extract(frames.Select(f => (f.Seconds, pick(f))), pitch)));
        }

        Tonal("Pulse 1", 0, _o.PulseProgram, f => f.Pulse1, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(p, clock)), true);
        Tonal("Pulse 2", 1, _o.PulseProgram, f => f.Pulse2, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(p, clock)), true);
        Tonal("Triangle", 2, _o.TriangleProgram, f => f.Triangle, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.TriangleFrequency(p, clock)), false);

        if (frames.Count > 0 && frames[0].Vrc6 != null)
        {
            // VRC6 channels go on MIDI channels 4-6, after the 2A03's tonal ones.
            Func<int, double> pulsePitch = p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(p, clock));
            Tonal("VRC6 Pulse 1", 3, _o.PulseProgram, f => f.Vrc6!.Pulse1, pulsePitch, false);
            Tonal("VRC6 Pulse 2", 4, _o.PulseProgram, f => f.Vrc6!.Pulse2, pulsePitch, false);
            Tonal("Sawtooth", 5, _o.SawProgram, f => f.Vrc6!.Saw, p => ApuFrameDecoder.MidiNote(ApuFrameDecoder.SawFrequency(p, clock)), false);
        }

        if (frames.Count > 0 && frames[0].ExtraChannels.Count > 0)
        {
            // The other chips follow on the next free MIDI channels, skipping the drum channel (10).
            int next = frames[0].Vrc6 != null ? 6 : 3;
            var infos = frames[0].ExtraChannels;
            for (int c = 0; c < infos.Count; c++)
            {
                int idx = c;
                var info = infos[c];
                if (next == 9) next++;
                int midiCh = next <= 15 ? next++ : 3 + (c % 6);
                int program = ExpansionProgram(info, frames.Select(f => f.Extra[idx]));
                Tonal(info.Name, midiCh, program, f => f.Extra[idx], p => ApuFrameDecoder.MidiNote(ExpansionChip.Hz(new ChannelState(true, p, 0, 0))), info.CanRetrigger);
            }
        }

        var noise = DrumExtractor.Noise(frames.Select(f => (f.Seconds, f.Noise)), _o.NoiseDrumKey, 2.5 / log.FrameRate);
        song.Drums.Add(new DrumChannel("Noise", noise, noise.Select(h => h.Key).Distinct().Count()));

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
        song.Drums.Add(new DrumChannel("DPCM", dpcm, dpcmKeys.Count));
        if (_o.TonalDrums) Conversion.TonalDrums.Separate(song);
        return song;
    }

    private int ExpansionProgram(ExpansionChannel info, IEnumerable<ChannelState> samples)
    {
        if (info.Name.StartsWith("VRC7"))
        {
            // Voice the channel with the preset instrument it plays most.
            var counts = new int[16];
            foreach (var s in samples) if (s.Audible) counts[s.Duty & 15]++;
            int best = Array.IndexOf(counts, counts.Max());
            return counts[best] == 0 ? info.Program : Vrc7Model.InstrumentPrograms[best];
        }
        if (info.Name == "FDS") return _o.FdsProgram;
        return info.Program == 80 ? _o.PulseProgram : info.Program;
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
