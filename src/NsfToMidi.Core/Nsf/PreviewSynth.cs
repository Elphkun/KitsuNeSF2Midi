namespace NsfToMidi.Core.Nsf;

/// <summary>
/// A rough 2A03 (and expansion chip) synth that renders decoded frames to a WAV file, so you can listen and
/// check the player is reading the music correctly. Not a sound-accurate emulator:
/// DPCM samples are ignored, and changes land on a 240 Hz grid.
/// </summary>
public static class PreviewSynth
{
    private static readonly double[][] DutyTables =
    {
        new double[] { 0, 1, 0, 0, 0, 0, 0, 0 },
        new double[] { 0, 1, 1, 0, 0, 0, 0, 0 },
        new double[] { 0, 1, 1, 1, 1, 0, 0, 0 },
        new double[] { 1, 0, 0, 1, 1, 1, 1, 1 },
    };

    private static readonly int[] NoisePeriods = { 4, 8, 16, 32, 64, 96, 128, 160, 202, 254, 380, 508, 762, 1016, 2034, 4068 };

    /// <param name="maxSeconds">Stop after this long (e.g. where the MIDI ends), or null for the whole log.</param>
    public static void WriteWav(SoundLog log, string path, int sampleRate = 44100, double? maxSeconds = null) =>
        File.WriteAllBytes(path, ToWav(Render(log, sampleRate, maxSeconds), sampleRate));

    /// <summary>Render the log to 16-bit mono samples.</summary>
    /// <param name="maxSeconds">Stop after this long (e.g. where the MIDI ends), or null for the whole log.</param>
    /// <param name="progress">Gets the fraction done (0 to 1) every few hundred frames.</param>
    public static short[] Render(SoundLog log, int sampleRate = 44100, double? maxSeconds = null,
        IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        // Four snapshots per frame, matching the APU's own envelope clock. Frames are decoded and
        // played in one pass, so progress covers the whole job.
        int total = log.Frames * 4;
        if (maxSeconds is double max && max * log.FrameRate * 4 < total)
            total = Math.Max(0, (int)Math.Ceiling(max * log.FrameRate * 4));
        var frames = ApuFrameDecoder.Decode(log, 4).Take(total);
        int samplesPerFrame = (int)Math.Round(sampleRate / log.FrameRate / 4);
        var pcm = new short[total * samplesPerFrame];
        double cpuPerSample = log.CpuClock / sampleRate;

        double p1 = 0, p2 = 0, tri = 0, noiseAcc = 0, v1 = 0, v2 = 0, saw = 0;
        int lfsr = 1;
        int n = 0, done = 0;
        double[]? xPhase = null;

        foreach (var f in frames)
        {
            xPhase ??= new double[f.Extra.Count];
            if (n + samplesPerFrame > pcm.Length) Array.Resize(ref pcm, Math.Max(pcm.Length * 2, n + samplesPerFrame));
            if (++done % 256 == 0)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report(Math.Min(1.0, (double)done / Math.Max(1, total)));
            }
            for (int s = 0; s < samplesPerFrame; s++, n++)
            {
                double outP1 = Pulse(f.Pulse1, ref p1, cpuPerSample);
                double outP2 = Pulse(f.Pulse2, ref p2, cpuPerSample);

                double outTri = 0;
                if (f.Triangle.Audible)
                {
                    tri = (tri + cpuPerSample / (32.0 * (f.Triangle.Period + 1))) % 1.0;
                    outTri = (tri < 0.5 ? tri * 2 : 2 - tri * 2) * 15;
                }

                double outNoise = 0;
                if (f.Noise.Audible)
                {
                    noiseAcc += cpuPerSample;
                    int period = NoisePeriods[f.Noise.Period & 0x0F];
                    while (noiseAcc >= period)
                    {
                        noiseAcc -= period;
                        int tap = f.Noise.Duty == 1 ? 6 : 1;
                        int bit = (lfsr & 1) ^ ((lfsr >> tap) & 1);
                        lfsr = (lfsr >> 1) | (bit << 14);
                    }
                    outNoise = (lfsr & 1) == 0 ? f.Noise.Volume : 0;
                }

                // NES mixer approximation (nesdev "APU Mixer" formulas).
                double pulseSum = outP1 + outP2;
                double pulseOut = pulseSum == 0 ? 0 : 95.88 / (8128.0 / pulseSum + 100);
                double tnd = outTri / 8227.0 + outNoise / 12241.0;
                double tndOut = tnd == 0 ? 0 : 159.79 / (1.0 / tnd + 100);
                // VRC6 is mixed linearly; a full-volume VRC6 pulse is about as loud as a 2A03 pulse.
                double vrc6Out = 0;
                if (f.Vrc6 is { } v)
                {
                    double a = Vrc6Pulse(v.Pulse1, ref v1, cpuPerSample) + Vrc6Pulse(v.Pulse2, ref v2, cpuPerSample);
                    if (v.Saw.Audible)
                    {
                        // Seven accumulator steps per cycle; output is the top 5 bits of an 8-bit sum.
                        saw = (saw + cpuPerSample / (14.0 * (v.Saw.Period + 1))) % 1.0;
                        int acc = (Math.Min((int)(saw * 7), 6) * v.Saw.Duty) & 0xFF;
                        a += (acc >> 3) / 2.0;
                    }
                    vrc6Out = a * 0.0076;
                }
                // Other chips: a plain square (MMC5, 5B, N163) or sine (FDS, VRC7) at the channel's pitch.
                for (int x = 0; x < xPhase.Length; x++)
                {
                    var c = f.Extra[x];
                    if (!c.Audible) continue;
                    xPhase[x] = (xPhase[x] + Apu.ExpansionChip.Hz(c) / sampleRate) % 1.0;
                    bool smooth = f.ExtraChannels[x].Name.StartsWith("FDS") || f.ExtraChannels[x].Name.StartsWith("VRC7");
                    double wave = smooth ? Math.Sin(2 * Math.PI * xPhase[x]) * 0.5 + 0.5 : (xPhase[x] < 0.5 ? 1 : 0);
                    vrc6Out += wave * c.Volume * 0.0076;
                }
                pcm[n] = (short)Math.Clamp((pulseOut + tndOut + vrc6Out) * 40000 - 8000, short.MinValue, short.MaxValue);
            }
        }

        if (n < pcm.Length) Array.Resize(ref pcm, n);
        progress?.Report(1.0);
        return pcm;
    }

    /// <summary>Wrap 16-bit mono samples in a WAV (RIFF) file image.</summary>
    public static byte[] ToWav(short[] pcm, int sampleRate = 44100)
    {
        var ms = new MemoryStream(44 + pcm.Length * 2);
        using (var w = new BinaryWriter(ms))
        {
            w.Write("RIFF"u8); w.Write(36 + pcm.Length * 2); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(pcm.Length * 2);
            foreach (var v in pcm) w.Write(v);
        }
        return ms.ToArray();
    }

    private static double Vrc6Pulse(ChannelState c, ref double phase, double cpuPerSample)
    {
        if (!c.Audible) return 0;
        phase = (phase + cpuPerSample / (16.0 * (c.Period + 1))) % 1.0;
        return (int)(phase * 16) <= c.Duty ? c.Volume : 0;
    }

    private static double Pulse(ChannelState c, ref double phase, double cpuPerSample)
    {
        if (!c.Audible) return 0;
        phase = (phase + cpuPerSample / (16.0 * (c.Period + 1))) % 1.0;
        return DutyTables[c.Duty & 3][(int)(phase * 8)] * c.Volume;
    }
}
