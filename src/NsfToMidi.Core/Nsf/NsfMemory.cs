using NsfToMidi.Core.Emulation;

namespace NsfToMidi.Core.Nsf;

/// <summary>
/// The memory map an NSF player provides:
///   $0000-$07FF  2 KB RAM (mirrored to $1FFF)
///   $4000-$4017  APU registers (writes are reported through <see cref="SoundWrite"/>)
///   $5FF8-$5FFF  bank registers (bankswitched NSFs)
///   $6000-$7FFF  8 KB work RAM
///   $8000-$FFFF  program ROM, as eight 4 KB banks
/// Expansion chip registers elsewhere are also reported through <see cref="SoundWrite"/>.
/// </summary>
public sealed class NsfMemory : IBus
{
    private const int BankSize = 0x1000;

    private readonly byte[] _ram = new byte[0x800];
    private readonly byte[] _workRam = new byte[0x2000];
    private readonly byte[] _rom;          // whole program image, padded to whole banks
    private readonly int _bankCount;
    private readonly int[] _bankOffset = new int[8];
    private readonly NsfFile _nsf;
    private readonly byte[] _apuRegs = new byte[0x18];

    /// <summary>Raised for every write to a sound register: (address, value).</summary>
    public event Action<ushort, byte>? SoundWrite;

    public NsfMemory(NsfFile nsf)
    {
        _nsf = nsf;
        if (nsf.IsBankswitched)
        {
            // Data is placed so that its first byte lands at (load address & $0FFF) within bank 0.
            int pad = nsf.LoadAddress & 0x0FFF;
            int total = pad + nsf.Data.Length;
            _bankCount = Math.Max(1, (total + BankSize - 1) / BankSize);
            _rom = new byte[_bankCount * BankSize];
            Array.Copy(nsf.Data, 0, _rom, pad, nsf.Data.Length);
        }
        else
        {
            // Plain NSF: data loads directly at its load address in a flat 32 KB image.
            _bankCount = 8;
            _rom = new byte[0x8000];
            int start = nsf.LoadAddress - 0x8000;
            if (start < 0) throw new InvalidDataException($"Load address ${nsf.LoadAddress:X4} is below $8000.");
            int len = Math.Min(nsf.Data.Length, _rom.Length - start);
            Array.Copy(nsf.Data, 0, _rom, start, len);
        }
        Reset();
    }

    /// <summary>Clear RAM and restore the initial banks, as before each song's INIT call.</summary>
    public void Reset()
    {
        Array.Clear(_ram);
        Array.Clear(_workRam);
        Array.Clear(_apuRegs);
        for (int i = 0; i < 8; i++)
            SetBank(i, _nsf.IsBankswitched ? _nsf.InitialBanks[i] : i);
    }

    private void SetBank(int slot, int bank) => _bankOffset[slot] = (bank % _bankCount) * BankSize;

    public byte Read(ushort a)
    {
        if (a < 0x2000) return _ram[a & 0x7FF];
        if (a >= 0x8000) return _rom[_bankOffset[(a - 0x8000) >> 12] + (a & 0x0FFF)];
        if (a >= 0x6000) return _workRam[a - 0x6000];
        if (a == 0x4015) return ApuStatus();
        return 0;
    }

    public void Write(ushort a, byte v)
    {
        if (a < 0x2000) { _ram[a & 0x7FF] = v; return; }
        if (a >= 0x6000 && a < 0x8000) { _workRam[a - 0x6000] = v; return; }

        if (a >= 0x4000 && a <= 0x4017)
        {
            if (a == 0x4014 || a == 0x4016) return; // OAM DMA / controller strobe: not sound
            _apuRegs[a - 0x4000] = v;
            SoundWrite?.Invoke(a, v);
            return;
        }

        if (a >= 0x5FF8 && a <= 0x5FFF)
        {
            if (_nsf.IsBankswitched) SetBank(a - 0x5FF8, v);
            return;
        }

        if (IsExpansionRegister(a)) SoundWrite?.Invoke(a, v);
    }

    // Drivers sometimes poll $4015 to see which channels are still playing. We don't
    // emulate length counters yet, so report a channel as active if it's enabled.
    private byte ApuStatus() => (byte)(_apuRegs[0x15] & 0x1F);

    private bool IsExpansionRegister(ushort a)
    {
        var chips = _nsf.Chips;
        if (chips.HasFlag(ExpansionChips.Vrc6) && a >= 0x9000 && a <= 0xB002 && (a & 0x0FFF) <= 2) return true;
        if (chips.HasFlag(ExpansionChips.Vrc7) && (a == 0x9010 || a == 0x9030)) return true;
        if (chips.HasFlag(ExpansionChips.Fds) && a >= 0x4040 && a <= 0x408A) return true;
        if (chips.HasFlag(ExpansionChips.Mmc5) && a >= 0x5000 && a <= 0x5015) return true;
        if (chips.HasFlag(ExpansionChips.Namco163) && (a == 0x4800 || a == 0xF800)) return true;
        if (chips.HasFlag(ExpansionChips.Sunsoft5B) && (a == 0xC000 || a == 0xE000)) return true;
        return false;
    }
}
