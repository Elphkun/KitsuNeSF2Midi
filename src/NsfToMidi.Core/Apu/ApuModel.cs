namespace NsfToMidi.Core.Apu;

/// <summary>
/// A register-level model of the 2A03 sound chip: the parts that decide *what* plays
/// (pitch, volume, whether a channel is on), not the waveform itself. Covers volume
/// envelopes, length counters, the triangle's linear counter, sweep units, and the
/// frame counter that clocks them. Reference: https://www.nesdev.org/wiki/APU
/// </summary>
public sealed class ApuModel
{
    internal static readonly byte[] LengthTable =
    {
        10, 254, 20, 2, 40, 4, 80, 6, 160, 8, 60, 10, 14, 12, 26, 14,
        12, 16, 24, 18, 48, 20, 96, 22, 192, 24, 72, 26, 16, 28, 32, 30,
    };

    private static readonly int[] DmcRatesNtsc = { 428, 380, 340, 320, 286, 254, 226, 214, 190, 160, 142, 128, 106, 84, 72, 54 };
    private static readonly int[] DmcRatesPal = { 398, 354, 316, 298, 276, 236, 210, 198, 176, 148, 132, 118, 98, 78, 66, 50 };

    public readonly PulseChannel Pulse1 = new(isPulse1: true);
    public readonly PulseChannel Pulse2 = new(isPulse1: false);
    public readonly TriangleChannel Triangle = new();
    public readonly NoiseChannel Noise = new();
    public readonly DmcChannel Dmc = new();

    /// <summary>DPCM sample starts since the last call to <see cref="TakeDmcTriggers"/>.</summary>
    private readonly List<DmcTrigger> _dmcTriggers = new();

    private readonly bool _pal;
    private readonly int[] _steps4, _steps5;
    private bool _fiveStep;
    private long _sequenceStart;
    private int _step;
    private long _now;

    public ApuModel(bool pal = false)
    {
        _pal = pal;
        _steps4 = pal ? new[] { 8313, 16627, 24939, 33253, 33254 } : new[] { 7457, 14913, 22371, 29829, 29830 };
        _steps5 = pal ? new[] { 8313, 16627, 24939, 33253, 41565, 41566 } : new[] { 7457, 14913, 22371, 29829, 37281, 37282 };
    }

    /// <summary>Run the frame counter forward to an absolute CPU cycle.</summary>
    public void AdvanceTo(long cycle)
    {
        while (true)
        {
            int[] steps = _fiveStep ? _steps5 : _steps4;
            long next = _sequenceStart + steps[_step];
            if (next > cycle) break;
            ClockStep(_step);
            _step++;
            if (_step == steps.Length - 1)
            {
                // The final entry is the sequence length, not a clock.
                _sequenceStart += steps[^1];
                _step = 0;
            }
        }
        _now = cycle;
    }

    private void ClockStep(int step)
    {
        if (_fiveStep)
        {
            // 5-step: quarter on 0,1,2,4; half on 1,4; step 3 does nothing.
            if (step == 3) return;
            QuarterFrame();
            if (step == 1 || step == 4) HalfFrame();
        }
        else
        {
            QuarterFrame();
            if (step == 1 || step == 3) HalfFrame();
        }
    }

    private void QuarterFrame()
    {
        Pulse1.Envelope.Clock();
        Pulse2.Envelope.Clock();
        Noise.Envelope.Clock();
        Triangle.ClockLinear();
    }

    private void HalfFrame()
    {
        Pulse1.ClockLengthAndSweep();
        Pulse2.ClockLengthAndSweep();
        Triangle.ClockLength();
        Noise.ClockLength();
    }

    /// <summary>Apply a register write at an absolute CPU cycle.</summary>
    public void Write(ushort address, byte v, long cycle)
    {
        AdvanceTo(cycle);
        switch (address)
        {
            case >= 0x4000 and <= 0x4003: Pulse1.Write(address - 0x4000, v); break;
            case >= 0x4004 and <= 0x4007: Pulse2.Write(address - 0x4004, v); break;
            case >= 0x4008 and <= 0x400B: Triangle.Write(address - 0x4008, v); break;
            case >= 0x400C and <= 0x400F: Noise.Write(address - 0x400C, v); break;
            case >= 0x4010 and <= 0x4013: Dmc.Write(address - 0x4010, v); break;
            case 0x4015:
                Pulse1.SetEnabled((v & 0x01) != 0);
                Pulse2.SetEnabled((v & 0x02) != 0);
                Triangle.SetEnabled((v & 0x04) != 0);
                Noise.SetEnabled((v & 0x08) != 0);
                if ((v & 0x10) == 0) Dmc.Stop();
                else if (!Dmc.IsPlaying(cycle))
                {
                    int rate = (_pal ? DmcRatesPal : DmcRatesNtsc)[Dmc.RateIndex];
                    Dmc.Start(cycle, rate);
                    _dmcTriggers.Add(new DmcTrigger(cycle, Dmc.SampleAddress, Dmc.SampleLength, Dmc.RateIndex));
                }
                break;
            case 0x4017:
                _fiveStep = (v & 0x80) != 0;
                _sequenceStart = cycle;
                _step = 0;
                if (_fiveStep) { QuarterFrame(); HalfFrame(); }
                break;
        }
    }

    public List<DmcTrigger> TakeDmcTriggers()
    {
        var list = new List<DmcTrigger>(_dmcTriggers);
        _dmcTriggers.Clear();
        return list;
    }
}

/// <summary>A DPCM sample starting to play.</summary>
public readonly record struct DmcTrigger(long Cycle, ushort Address, int Length, int RateIndex);

/// <summary>The volume envelope shared by the pulse and noise channels.</summary>
public sealed class Envelope
{
    public bool Start, Loop, Constant;
    public int Param;      // volume (constant mode) or decay speed
    private int _divider;
    public int Decay;

    public int Volume => Constant ? Param : Decay;

    public void Write(byte v)
    {
        Loop = (v & 0x20) != 0;
        Constant = (v & 0x10) != 0;
        Param = v & 0x0F;
    }

    public void Clock()
    {
        if (Start) { Start = false; Decay = 15; _divider = Param; return; }
        if (_divider > 0) { _divider--; return; }
        _divider = Param;
        if (Decay > 0) Decay--;
        else if (Loop) Decay = 15;
    }
}

public sealed class PulseChannel
{
    private readonly bool _isPulse1;
    public readonly Envelope Envelope = new();
    public bool Enabled;
    public int Duty;
    public int Period;
    public int Length;

    private bool _sweepEnabled, _sweepNegate, _sweepReload;
    private int _sweepPeriod, _sweepShift, _sweepDivider;

    /// <summary>Set by a write to the high period register, which restarts the note's envelope.</summary>
    public bool Retriggered;

    private readonly bool _hasSweep;

    /// <param name="hasSweep">False for the MMC5's pulses, which have no sweep unit and play even at periods below 8.</param>
    public PulseChannel(bool isPulse1, bool hasSweep = true) { _isPulse1 = isPulse1; _hasSweep = hasSweep; }

    private bool LengthHalt => Envelope.Loop;

    public void Write(int reg, byte v)
    {
        switch (reg)
        {
            case 0: Duty = v >> 6; Envelope.Write(v); break;
            case 1:
                _sweepEnabled = (v & 0x80) != 0;
                _sweepPeriod = (v >> 4) & 7;
                _sweepNegate = (v & 0x08) != 0;
                _sweepShift = v & 7;
                _sweepReload = true;
                break;
            case 2: Period = (Period & 0x700) | v; break;
            case 3:
                Period = (Period & 0xFF) | ((v & 7) << 8);
                if (Enabled) Length = ApuModel.LengthTable[v >> 3];
                Envelope.Start = true;
                Retriggered = true;
                break;
        }
    }

    public void SetEnabled(bool on) { Enabled = on; if (!on) Length = 0; }

    private int SweepTarget()
    {
        int change = Period >> _sweepShift;
        if (_sweepNegate) return Period - change - (_isPulse1 ? 1 : 0);
        return Period + change;
    }

    private bool SweepMuting => _hasSweep && (Period < 8 || (!_sweepNegate && SweepTarget() > 0x7FF));

    public void ClockLengthAndSweep()
    {
        if (!LengthHalt && Length > 0) Length--;

        if (_sweepDivider == 0 && _sweepEnabled && _sweepShift > 0 && !SweepMuting)
            Period = Math.Max(0, SweepTarget());
        if (_sweepDivider == 0 || _sweepReload) { _sweepDivider = _sweepPeriod; _sweepReload = false; }
        else _sweepDivider--;
    }

    public bool Audible => Length > 0 && !SweepMuting && Envelope.Volume > 0;
}

public sealed class TriangleChannel
{
    public bool Enabled;
    public int Period;
    public int Length;
    public int Linear;
    private bool _control;
    private int _linearReload;
    private bool _reloadFlag;
    public bool Retriggered;

    public void Write(int reg, byte v)
    {
        switch (reg)
        {
            case 0: _control = (v & 0x80) != 0; _linearReload = v & 0x7F; break;
            case 2: Period = (Period & 0x700) | v; break;
            case 3:
                Period = (Period & 0xFF) | ((v & 7) << 8);
                if (Enabled) Length = ApuModel.LengthTable[v >> 3];
                _reloadFlag = true;
                Retriggered = true;
                break;
        }
    }

    public void SetEnabled(bool on) { Enabled = on; if (!on) Length = 0; }

    public void ClockLinear()
    {
        if (_reloadFlag) Linear = _linearReload;
        else if (Linear > 0) Linear--;
        if (!_control) _reloadFlag = false;
    }

    public void ClockLength() { if (!_control && Length > 0) Length--; }

    // Periods 0 and 1 are ultrasonic; drivers use them as a way to silence the channel.
    public bool Audible => Length > 0 && Linear > 0 && Period >= 2;
}

public sealed class NoiseChannel
{
    public readonly Envelope Envelope = new();
    public bool Enabled;
    public int PeriodIndex;
    public bool ShortMode;
    public int Length;
    public bool Retriggered;

    public void Write(int reg, byte v)
    {
        switch (reg)
        {
            case 0: Envelope.Write(v); break;
            case 2: ShortMode = (v & 0x80) != 0; PeriodIndex = v & 0x0F; break;
            case 3:
                if (Enabled) Length = ApuModel.LengthTable[v >> 3];
                Envelope.Start = true;
                Retriggered = true;
                break;
        }
    }

    public void SetEnabled(bool on) { Enabled = on; if (!on) Length = 0; }
    public void ClockLength() { if (!Envelope.Loop && Length > 0) Length--; }
    public bool Audible => Length > 0 && Envelope.Volume > 0;
}

public sealed class DmcChannel
{
    public int RateIndex;
    public bool Loop;
    public ushort SampleAddress = 0xC000;
    public int SampleLength = 1;
    private long _endCycle = long.MinValue;

    public void Write(int reg, byte v)
    {
        switch (reg)
        {
            case 0: RateIndex = v & 0x0F; Loop = (v & 0x40) != 0; break;
            case 2: SampleAddress = (ushort)(0xC000 + v * 64); break;
            case 3: SampleLength = v * 16 + 1; break;
        }
    }

    public bool IsPlaying(long cycle) => cycle < _endCycle;

    public void Start(long cycle, int ratePeriod) =>
        _endCycle = Loop ? long.MaxValue : cycle + (long)SampleLength * 8 * ratePeriod;

    public void Stop() => _endCycle = long.MinValue;
}
