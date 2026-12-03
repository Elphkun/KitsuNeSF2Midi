using System.Globalization;
using NsfToMidi.Core.Conversion;
using NsfToMidi.Core.Nsf;

// nsf2midi command line tool.
//   nsf2midi convert <file.nsf> [--song N | --all] [--seconds S] [--out file.mid|folder] [--no-bend] [--no-expression]
//   nsf2midi info  <file.nsf>
//   nsf2midi log   <file.nsf> [--song N] [--seconds S]      raw register writes
//   nsf2midi notes <file.nsf> [--song N] [--seconds S]      per-frame decoded pitches
//   nsf2midi wav   <file.nsf> [--song N] [--seconds S] [--out file.wav]   rough audio preview
// Songs are numbered from 1, like in NSF players.

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: nsf2midi <convert|info|log|notes|wav> <file.nsf> [--song N | --all] [--seconds S] [--pal] [--out path] [--no-bend] [--no-expression]");
    return 1;
}

string command = args[0].ToLowerInvariant();
string path = args[1];
int? songArg = null;
double? secondsArg = null;
bool pal = false, all = false, bend = true, expression = true;
string? outPath = null;

for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--song": songArg = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--seconds": secondsArg = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--all": all = true; break;
        case "--no-bend": bend = false; break;
        case "--no-expression": expression = false; break;
        case "--pal": pal = true; break;
        case "--out": outPath = args[++i]; break;
        default: Console.Error.WriteLine($"Unknown option {args[i]}"); return 1;
    }
}

NsfFile nsf;
try { nsf = NsfFile.Load(path); }
catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"Can't read {path}: {e.Message}");
    return 1;
}

int song = (songArg ?? nsf.StartingSong) - 1;
double seconds = secondsArg ?? (command == "convert" ? 120 : 10);

int FramesFor(double secs)
{
    ushort speed = pal ? nsf.PalSpeedMicros : nsf.NtscSpeedMicros;
    double rate = speed == 0 ? (pal ? 50.0 : 60.1) : 1_000_000.0 / speed;
    return (int)Math.Ceiling(secs * rate);
}

switch (command)
{
    case "convert":
    {
        var converter = new MidiConverter(new ConversionOptions { PitchBend = bend, Expression = expression });
        var player = new NsfPlayer(nsf);
        string baseName = Path.GetFileNameWithoutExtension(path);
        var songs = all ? Enumerable.Range(0, nsf.TotalSongs) : new[] { song };

        foreach (int s in songs)
        {
            string target;
            if (all || (outPath != null && Directory.Exists(outPath)))
                target = Path.Combine(outPath ?? Path.GetDirectoryName(Path.GetFullPath(path))!, $"{baseName} - {s + 1:D2}.mid");
            else
                target = outPath ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $"{baseName} - {s + 1:D2}.mid");

            var log = player.Run(s, FramesFor(seconds), pal);
            var results = converter.Convert(log, $"{nsf.Title} - song {s + 1}", target);
            Console.WriteLine($"Song {s + 1}: {string.Join(", ", results.Select(r => $"{r.Name} {r.NoteCount}"))} -> {target}");
        }
        return 0;
    }

    case "info":
        Console.WriteLine($"Title:      {nsf.Title}");
        Console.WriteLine($"Artist:     {nsf.Artist}");
        Console.WriteLine($"Copyright:  {nsf.Copyright}");
        Console.WriteLine($"Songs:      {nsf.TotalSongs} (starts at {nsf.StartingSong})");
        Console.WriteLine($"Load/Init/Play: ${nsf.LoadAddress:X4} / ${nsf.InitAddress:X4} / ${nsf.PlayAddress:X4}");
        Console.WriteLine($"Speed:      NTSC {nsf.NtscSpeedMicros} us, PAL {nsf.PalSpeedMicros} us");
        Console.WriteLine($"Bankswitch: {(nsf.IsBankswitched ? string.Join(" ", nsf.InitialBanks.Select(b => b.ToString("X2"))) : "no")}");
        Console.WriteLine($"Region:     {(nsf.IsPalOnly ? "PAL" : (nsf.RegionFlags & 2) != 0 ? "NTSC/PAL" : "NTSC")}");
        Console.WriteLine($"Chips:      {(nsf.Chips == ExpansionChips.None ? "2A03 only" : nsf.Chips.ToString())}");
        return 0;

    case "log":
    case "notes":
    case "wav":
    {
        var player = new NsfPlayer(nsf);
        int frames = FramesFor(seconds);
        var log = player.Run(song, frames, pal);

        Console.WriteLine($"# {nsf.Title} - song {song + 1}/{nsf.TotalSongs}, {frames} frames at {log.FrameRate:F2} Hz, {log.Writes.Count} writes" +
                          (log.OverrunFrames > 0 ? $", {log.OverrunFrames} overrun frames" : "") +
                          (log.Jammed ? ", CPU JAMMED" : ""));

        if (command == "wav")
        {
            outPath ??= Path.ChangeExtension(path, null) + $" - song {song + 1}.wav";
            PreviewSynth.WriteWav(log, outPath);
            Console.WriteLine($"Wrote {outPath}");
        }
        else if (command == "log")
        {
            foreach (var w in log.Writes)
                Console.WriteLine($"{w.Frame,6} {w.Cycle,6}  ${w.Address:X4} <- ${w.Value:X2}");
        }
        else
        {
            Console.WriteLine($"{"frame",6}  {"pulse1",-12}{"pulse2",-12}{"triangle",-12}{"noise",-8}dpcm");
            string prev = "";
            foreach (var fr in ApuFrameDecoder.Decode(log))
            {
                string row = $"{Pulse(fr.Pulse1, log.CpuClock),-12}{Pulse(fr.Pulse2, log.CpuClock),-12}{Tri(fr.Triangle, log.CpuClock),-12}{Noise(fr.Noise),-8}{(fr.DpcmStarted ? "hit" : "")}";
                if (row != prev) Console.WriteLine($"{fr.Frame,6}  {row}");
                prev = row;
            }
        }
        return 0;
    }

    default:
        Console.Error.WriteLine($"Unknown command {command}");
        return 1;
}

static string Pulse(ChannelState c, double clock) =>
    c.Audible ? $"{ApuFrameDecoder.NoteName(ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(c.Period, clock)))} v{c.Volume}" : "-";

static string Tri(ChannelState c, double clock) =>
    c.Audible ? ApuFrameDecoder.NoteName(ApuFrameDecoder.MidiNote(ApuFrameDecoder.TriangleFrequency(c.Period, clock))) : "-";

static string Noise(ChannelState c) => c.Audible ? $"n{c.Period:X} v{c.Volume}" : "-";
