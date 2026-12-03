namespace NsfToMidi.Core.Nsf;

/// <summary>
/// A rough 2A03 synth that renders decoded frames to a WAV file, so you can listen and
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

    public static void WriteWav(SoundLog log, string path, int sampleRate = 44100)
    {
        // Four snapshots per frame, matching the APU's own envelope clock.
        var frames = ApuFrameDecoder.Decode(log, 4).ToList();
        int samplesPerFrame = (int)Math.Round(sampleRate / log.FrameRate / 4);
        var pcm = new short[frames.Count * samplesPerFrame];
        double cpuPerSample = log.CpuClock / sampleRate;

        double p1 = 0, p2 = 0, tri = 0, noiseAcc = 0;
        int lfsr = 1;
        int n = 0;

        foreach (var f in frames)
        {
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
                pcm[n] = (short)Math.Clamp((pulseOut + tndOut) * 40000 - 8000, short.MinValue, short.MaxValue);
            }
        }

        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + pcm.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(pcm.Length * 2);
        foreach (var v in pcm) w.Write(v);
    }

    private static double Pulse(ChannelState c, ref double phase, double cpuPerSample)
    {
        if (!c.Audible) return 0;
        phase = (phase + cpuPerSample / (16.0 * (c.Period + 1))) % 1.0;
        return DutyTables[c.Duty & 3][(int)(phase * 8)] * c.Volume;
    }
}
