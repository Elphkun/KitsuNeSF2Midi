using System.Text;

namespace NsfToMidi.Core.Nsf;

/// <summary>Expansion sound chips an NSF can declare (header byte $7B).</summary>
[Flags]
public enum ExpansionChips : byte
{
    None = 0,
    Vrc6 = 0x01,
    Vrc7 = 0x02,
    Fds = 0x04,
    Mmc5 = 0x08,
    Namco163 = 0x10,
    Sunsoft5B = 0x20,
    Vt02 = 0x40,
}

/// <summary>
/// A parsed NSF file. Format reference: https://www.nesdev.org/wiki/NSF
/// </summary>
public sealed class NsfFile
{
    public const int HeaderSize = 0x80;

    public byte Version { get; private init; }
    public int TotalSongs { get; private init; }
    /// <summary>1-based starting song, as stored in the header.</summary>
    public int StartingSong { get; private init; }
    public ushort LoadAddress { get; private init; }
    public ushort InitAddress { get; private init; }
    public ushort PlayAddress { get; private init; }
    public string Title { get; private init; } = "";
    public string Artist { get; private init; } = "";
    public string Copyright { get; private init; } = "";
    /// <summary>Play routine period in microseconds for NTSC (normally 16639, about 60.1 Hz).</summary>
    public ushort NtscSpeedMicros { get; private init; }
    public ushort PalSpeedMicros { get; private init; }
    /// <summary>Initial values for the eight 4 KB bank registers ($5FF8-$5FFF).</summary>
    public byte[] InitialBanks { get; private init; } = new byte[8];
    public bool IsBankswitched { get; private init; }
    /// <summary>Header byte $7A: bit 0 = PAL, bit 1 = dual NTSC/PAL.</summary>
    public byte RegionFlags { get; private init; }
    public ExpansionChips Chips { get; private init; }
    /// <summary>The program data that follows the header.</summary>
    public byte[] Data { get; private init; } = Array.Empty<byte>();

    public bool IsPalOnly => (RegionFlags & 0x03) == 0x01;

    public static NsfFile Load(string path) => Parse(File.ReadAllBytes(path));

    public static NsfFile Parse(byte[] bytes)
    {
        if (bytes.Length < HeaderSize)
            throw new InvalidDataException("File is too short to be an NSF.");
        if (bytes[0] != 'N' || bytes[1] != 'E' || bytes[2] != 'S' || bytes[3] != 'M' || bytes[4] != 0x1A)
            throw new InvalidDataException("Not an NSF file (missing NESM header).");

        var banks = bytes[0x70..0x78];
        int dataLength = bytes.Length - HeaderSize;

        // NSF2 files can store a data length at $7D-$7F, with metadata after it.
        if (bytes[5] >= 2)
        {
            int declared = bytes[0x7D] | (bytes[0x7E] << 8) | (bytes[0x7F] << 16);
            if (declared > 0 && declared <= dataLength) dataLength = declared;
        }

        return new NsfFile
        {
            Version = bytes[5],
            TotalSongs = bytes[6],
            StartingSong = Math.Max((int)bytes[7], 1),
            LoadAddress = U16(bytes, 0x08),
            InitAddress = U16(bytes, 0x0A),
            PlayAddress = U16(bytes, 0x0C),
            Title = Text(bytes, 0x0E),
            Artist = Text(bytes, 0x2E),
            Copyright = Text(bytes, 0x4E),
            NtscSpeedMicros = U16(bytes, 0x6E),
            InitialBanks = banks,
            IsBankswitched = banks.Any(b => b != 0),
            PalSpeedMicros = U16(bytes, 0x78),
            RegionFlags = bytes[0x7A],
            Chips = (ExpansionChips)bytes[0x7B],
            Data = bytes.AsSpan(HeaderSize, dataLength).ToArray(),
        };
    }

    private static ushort U16(byte[] b, int i) => (ushort)(b[i] | (b[i + 1] << 8));

    private static string Text(byte[] b, int offset)
    {
        var span = b.AsSpan(offset, 32);
        int end = span.IndexOf((byte)0);
        if (end < 0) end = span.Length;
        // Old rips sometimes contain Shift-JIS; Latin-1 keeps the bytes visible without throwing.
        return Encoding.Latin1.GetString(span[..end]).Trim();
    }
}
