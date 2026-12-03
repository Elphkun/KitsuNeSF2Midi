namespace NsfToMidi.Core.Apu;

/// <summary>
/// Konami VRC6 expansion audio: two pulse channels and a sawtooth, written at
/// $9000-$9002, $A000-$A002 and $B000-$B002 ($9003 controls all three). Unlike the
/// 2A03 there are no envelopes or length counters, so what the driver writes is what
/// you hear. Reference: https://www.nesdev.org/wiki/VRC6_audio
/// </summary>
public sealed class Vrc6Model
{
    public readonly Vrc6Pulse Pulse1 = new();
    public readonly Vrc6Pulse Pulse2 = new();
    public readonly Vrc6Saw Saw = new();
    /// <summary>$9003 bit 0: all three channels stop.</summary>
    public bool Halted;
    /// <summary>$9003 bits 1-2: periods run 16x or 256x faster (only used for effects).</summary>
    public int FrequencyShift;

    public static bool IsRegister(ushort a) =>
        a == 0x9003 || ((a >= 0x9000 && a <= 0xB002) && (a & 0x0FFF) <= 2 && (a >> 12) is 9 or 0xA or 0xB);

    public void Write(ushort a, byte v)
    {
        if (a == 0x9003)
        {
            Halted = (v & 1) != 0;
            FrequencyShift = (v & 4) != 0 ? 8 : (v & 2) != 0 ? 4 : 0;
            return;
        }
        int reg = a & 3;
        switch (a >> 12)
        {
            case 0x9: Pulse1.Write(reg, v); break;
            case 0xA: Pulse2.Write(reg, v); break;
            case 0xB: Saw.Write(reg, v); break;
        }
    }

    /// <summary>The period the channel actually runs at, after $9003's shift.</summary>
    public int EffectivePeriod(int period) => FrequencyShift == 0 ? period : period >> FrequencyShift;
}

public sealed class Vrc6Pulse
{
    /// <summary>Duty 0-7: the wave is high for (Duty+1)/16 of each cycle.</summary>
    public int Duty;
    public int Volume;
    /// <summary>"Digitized" mode: the output is held at Volume with no tone (used for sample playback).</summary>
    public bool ConstantMode;
    public int Period;
    public bool Enabled;

    public bool Audible => Enabled && Volume > 0 && !ConstantMode;

    public void Write(int reg, byte v)
    {
        switch (reg)
        {
            case 0: ConstantMode = (v & 0x80) != 0; Duty = (v >> 4) & 7; Volume = v & 0x0F; break;
            case 1: Period = (Period & 0xF00) | v; break;
            case 2: Period = (Period & 0x0FF) | ((v & 0x0F) << 8); Enabled = (v & 0x80) != 0; break;
        }
    }
}

public sealed class Vrc6Saw
{
    /// <summary>Accumulator rate 0-63. It sets the loudness; above 42 the wave clips and distorts.</summary>
    public int Rate;
    public int Period;
    public bool Enabled;

    public bool Audible => Enabled && Rate > 0;

    /// <summary>Loudness on the 2A03's 0-15 scale (rate 42 is the loudest clean setting).</summary>
    public int Volume => Math.Clamp((int)Math.Round(Rate * 15 / 42.0), Rate > 0 ? 1 : 0, 15);

    public void Write(int reg, byte v)
    {
        switch (reg)
        {
            case 0: Rate = v & 0x3F; break;
            case 1: Period = (Period & 0xF00) | v; break;
            case 2: Period = (Period & 0x0FF) | ((v & 0x0F) << 8); Enabled = (v & 0x80) != 0; break;
        }
    }
}
