using NsfToMidi.Core.Apu;

namespace NsfToMidi.Core.Nsf;

/// <summary>What one 2A03 channel is doing at a moment in time.</summary>
/// <param name="Audible">True when the channel is producing sound.</param>
/// <param name="Period">Timer period (pulse/triangle) or noise period index.</param>
/// <param name="Volume">Output volume 0-15 (triangle reports 15 when on).</param>
/// <param name="Duty">Pulse duty cycle 0-3, or 1 for noise in short (metallic) mode.</param>
/// <param name="Retriggered">The note was restarted since the previous sample.</param>
public readonly record struct ChannelState(bool Audible, int Period, int Volume, int Duty, bool Retriggered = false);

/// <summary>The three VRC6 channels. Pulse duty is 0-7; the saw's Volume is scaled to 0-15.</summary>
public sealed record Vrc6State(ChannelState Pulse1, ChannelState Pulse2, ChannelState Saw);

/// <summary>Snapshot of the 2A03 channels at one sample point.</summary>
/// <param name="Frame">Play frame this sample falls in.</param>
/// <param name="Seconds">Time since the first PLAY call.</param>
/// <param name="DmcTriggers">DPCM samples that started since the previous snapshot.</param>
public sealed record ApuFrame(int Frame, double Seconds, ChannelState Pulse1, ChannelState Pulse2, ChannelState Triangle, ChannelState Noise, IReadOnlyList<DmcTrigger> DmcTriggers)
{
    /// <summary>VRC6 channels, when the song uses that chip (null otherwise).</summary>
    public Vrc6State? Vrc6 { get; init; }

    /// <summary>Channels of the other expansion chips (MMC5, FDS, VRC7, N163, 5B), in the order of
    /// <see cref="ExtraChannels"/>. Their Period is a frequency in millihertz (see <see cref="ExpansionChip.Hz"/>).</summary>
    public IReadOnlyList<ChannelState> Extra { get; init; } = Array.Empty<ChannelState>();

    /// <summary>Names and voices of the <see cref="Extra"/> channels (the same list for every frame of a song).</summary>
    public IReadOnlyList<ExpansionChannel> ExtraChannels { get; init; } = Array.Empty<ExpansionChannel>();

    public bool DpcmStarted => DmcTriggers.Count > 0;
}

/// <summary>
/// Replays a sound log through <see cref="ApuModel"/> and samples the channels at a
/// steady rate. Envelopes, length counters and sweeps are applied, so what comes out is
/// what you'd hear, not just what the driver wrote.
/// </summary>
public static class ApuFrameDecoder
{
    /// <param name="samplesPerFrame">1 samples at the end of each frame; 4 matches the APU's own envelope clock.</param>
    public static IEnumerable<ApuFrame> Decode(SoundLog log, int samplesPerFrame = 1)
    {
        var apu = new ApuModel(log.Pal);
        apu.Write(0x4015, 0x0F, 0);
        apu.Write(0x4017, 0x40, 0);
        var writes = log.Writes;
        bool hasVrc6 = writes.Any(w => w.Address >= 0x9000 && Vrc6Model.IsRegister(w.Address));
        var vrc6 = new Vrc6Model();
        var chips = ExpansionChip.Detect(log);
        var extraChannels = chips.SelectMany(c => c.Channels).ToArray();
        int i = 0;
        int total = log.Frames * samplesPerFrame;
        double step = log.CyclesPerFrame / samplesPerFrame;

        for (int n = 1; n <= total; n++)
        {
            long t = log.FirstFrameCycle + (long)(n * step);
            while (i < writes.Count && writes[i].Time < t)
            {
                var w = writes[i++];
                if (w.Address >= 0x4000 && w.Address <= 0x4017) apu.Write(w.Address, w.Value, w.Time);
                else if (hasVrc6 && Vrc6Model.IsRegister(w.Address)) vrc6.Write(w.Address, w.Value);
                else foreach (var c in chips) if (c.IsRegister(w.Address)) { c.Write(w.Address, w.Value, w.Time); break; }
            }
            apu.AdvanceTo(t);
            var extra = extraChannels.Length == 0 ? Array.Empty<ChannelState>() : new ChannelState[extraChannels.Length];
            int k = 0;
            foreach (var c in chips)
            {
                c.AdvanceTo(t);
                for (int ch = 0; ch < c.Channels.Count; ch++) extra[k++] = c.Take(ch);
            }

            var p1 = apu.Pulse1; var p2 = apu.Pulse2; var tri = apu.Triangle; var noi = apu.Noise;
            var frame = new ApuFrame(
                (n - 1) / samplesPerFrame,
                (t - log.FirstFrameCycle) / log.CpuClock,
                new ChannelState(p1.Audible, p1.Period, p1.Audible ? p1.Envelope.Volume : 0, p1.Duty, p1.Retriggered),
                new ChannelState(p2.Audible, p2.Period, p2.Audible ? p2.Envelope.Volume : 0, p2.Duty, p2.Retriggered),
                new ChannelState(tri.Audible, tri.Period, tri.Audible ? 15 : 0, 0, tri.Retriggered),
                new ChannelState(noi.Audible, noi.PeriodIndex, noi.Audible ? noi.Envelope.Volume : 0, noi.ShortMode ? 1 : 0, noi.Retriggered),
                apu.TakeDmcTriggers())
            {
                Vrc6 = hasVrc6 ? Vrc6Snapshot(vrc6) : null,
                Extra = extra,
                ExtraChannels = extraChannels,
            };
            p1.Retriggered = p2.Retriggered = tri.Retriggered = noi.Retriggered = false;
            yield return frame;
        }
    }

    private static Vrc6State Vrc6Snapshot(Vrc6Model v)
    {
        ChannelState P(Vrc6Pulse p)
        {
            bool on = p.Audible && !v.Halted;
            return new ChannelState(on, v.EffectivePeriod(p.Period), on ? p.Volume : 0, p.Duty);
        }
        bool sawOn = v.Saw.Audible && !v.Halted;
        return new Vrc6State(P(v.Pulse1), P(v.Pulse2),
            new ChannelState(sawOn, v.EffectivePeriod(v.Saw.Period), sawOn ? v.Saw.Volume : 0, v.Saw.Rate));
    }

    /// <summary>Frequency in Hz of a VRC6 sawtooth period (the saw steps 7 times per cycle, each 2 clocks).</summary>
    public static double SawFrequency(int period, double cpuClock = NsfPlayer.NtscCpuClock) => cpuClock / (14.0 * (period + 1));

    /// <summary>Frequency in Hz of a pulse channel period.</summary>
    public static double PulseFrequency(int period, double cpuClock = NsfPlayer.NtscCpuClock) => cpuClock / (16.0 * (period + 1));

    /// <summary>Frequency in Hz of a triangle channel period (one octave below a pulse at the same period).</summary>
    public static double TriangleFrequency(int period, double cpuClock = NsfPlayer.NtscCpuClock) => cpuClock / (32.0 * (period + 1));

    /// <summary>Fractional MIDI note number for a frequency (69 = A4 = 440 Hz).</summary>
    public static double MidiNote(double hz) => 69 + 12 * Math.Log2(hz / 440.0);

    private static readonly string[] Names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    /// <summary>Note name like "A4" or "C#5", with cents off pitch, e.g. "A4+3".</summary>
    public static string NoteName(double midi)
    {
        int n = (int)Math.Round(midi);
        int cents = (int)Math.Round((midi - n) * 100);
        string name = Names[((n % 12) + 12) % 12] + (n / 12 - 1);
        return cents == 0 ? name : $"{name}{cents:+0;-0}";
    }
}
