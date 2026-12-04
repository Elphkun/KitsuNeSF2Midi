using NsfToMidi.Core.Apu;
using System.Globalization;
using NsfToMidi.Core.Conversion;
using NsfToMidi.Core.Notation;
using NsfToMidi.Core.Nsf;

// nsf2midi command line tool.
//   nsf2midi convert <file.nsf> [--song N | --all] [--seconds S] [--out file.mid|folder] [--no-bend] [--no-expression]
//                    [--sheet] [--grid F] [--units-per-beat N] [--beats N] [--bar-offset N]
//     --sheet also writes "<name>.musicxml" and "<name> (quantized).mid" for notation software.
//     --grid F forces the grid step to F frames, --units-per-beat how many steps make a quarter,
//     --beats the beats per bar, --bar-offset which step a bar starts on.
//     --meter N/D                          force the time signature, e.g. 3/4, 6/8, 12/8.
//     --detail readable|balanced|detailed  how many marks the score gets (default balanced;
//                                          detailed also writes trills out note by note).
//     --keep-tonal-drums                   leave kicks/toms played on the triangle or pulses as notes
//                                          (by default they move to a "Kicks & toms" drum part).
//     --no-triplets                        keep every beat on the straight grid (no triplets).
//     --no-swing                           write swung (long-short) pairs where they fall, not as even notes marked Swing.
//     --no-slips                           keep one fixed grid step, even if the driver now and then holds a step a frame longer.
//     --arpeggios chord|last               fast arpeggios as chords, or just the note they land on.
//     --staff auto|single                  single = never split a part onto two staves.
//     --parts "Pulse 1,Triangle"           export only these channels (MIDI and score); --exclude leaves channels out.
//     --part-staff "Pulse 2=grand"         staff for one part: auto, treble, treble8va, bass, bass8vb, grand (repeatable).
//     --split-at C4                        lowest note on the treble staff of a grand staff (default C4).
//     --strict-split                       on a grand staff, don't keep runs near the split on one staff.
//     --part-files                         also write each part as its own "<name> - <part>.musicxml".
//     --min-seconds N                      skip songs shorter than N seconds before they repeat or stop
//                                          (sound effects; a looping alarm counts as short). Default: keep all.
//     By default convert finds where the song loops: the MIDI is the intro plus the loop twice
//     (--loops N to change), the score is one pass with repeat signs. --seconds S turns this off
//     and plays a fixed length instead.
//   nsf2midi scan  <file.nsf|folder> [--song N] [--min-seconds N] [--verbose]
//     Lists the songs whose triangle or pulses still sound like drums after the tonal-drum rules
//     (kicks, toms, snare clicks left as notes). Writes no files. --verbose lists every song.
//   nsf2midi info  <file.nsf>
//   nsf2midi log   <file.nsf> [--song N] [--seconds S]      raw register writes
//   nsf2midi notes <file.nsf> [--song N] [--seconds S]      per-frame decoded pitches
//   nsf2midi wav   <file.nsf> [--song N] [--seconds S] [--out file.wav]   rough audio preview
// Songs are numbered from 1, like in NSF players.

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: nsf2midi <convert|scan|info|log|notes|wav> <file.nsf> [--song N | --all] [--seconds S] [--pal] [--out path] [--no-bend] [--no-expression]");
    return 1;
}

string command = args[0].ToLowerInvariant();
string path = args[1];
int? songArg = null;
double? secondsArg = null;
bool pal = false, all = false, bend = true, expression = true, sheet = false, tonalDrums = true;
double? gridFrames = null;
int? unitsPerBeat = null, beatsPerBar = null, barOffset = null;
int loops = 2;
bool triplets = true, swing = true, slips = true;
int beatType = 4;
string? outPath = null;
string detail = "balanced", arpeggios = "chord", staffArg = "auto";
double minSeconds = 0;
bool verbose = false;
var onlyParts = new List<string>();
var midiExclude = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var userExclude = new List<string>();
var partStaves = new Dictionary<string, StaffMode>(StringComparer.OrdinalIgnoreCase);
int splitAt = 60;
bool strictSplit = false, partFiles = false;

for (int i = 2; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--song": songArg = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--seconds": secondsArg = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--all": all = true; break;
        case "--loops": loops = Math.Clamp(int.Parse(args[++i], CultureInfo.InvariantCulture), 1, 16); break;
        case "--no-bend": bend = false; break;
        case "--no-expression": expression = false; break;
        case "--no-triplets": triplets = false; break;
        case "--no-swing": swing = false; break;
        case "--no-slips": slips = false; break;
        case "--keep-tonal-drums": tonalDrums = false; break;
        case "--sheet": sheet = true; break;
        case "--grid": gridFrames = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--units-per-beat": unitsPerBeat = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--beats": beatsPerBar = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--meter":
        {
            var parts = args[++i].Split('/');
            beatsPerBar = int.Parse(parts[0], CultureInfo.InvariantCulture);
            beatType = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 4;
            if (beatType is not (4 or 8)) { Console.Error.WriteLine("--meter: the bottom number must be 4 or 8"); return 1; }
            break;
        }
        case "--bar-offset": barOffset = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--detail": detail = args[++i].ToLowerInvariant(); break;
        case "--arpeggios": arpeggios = args[++i].ToLowerInvariant(); break;
        case "--staff": staffArg = args[++i].ToLowerInvariant(); break;
        case "--parts": onlyParts.AddRange(NameList(args[++i])); break;
        case "--exclude": userExclude.AddRange(NameList(args[++i])); break;
        case "--part-staff":
        {
            var kv = args[++i].Split('=', 2);
            if (kv.Length != 2 || SongExporter.ParseStaff(kv[1]) is not { } mode)
            { Console.Error.WriteLine("--part-staff: use \"Name=mode\", mode one of auto, treble, treble8va, bass, bass8vb, grand"); return 1; }
            partStaves[kv[0].Trim()] = mode;
            break;
        }
        case "--split-at":
            if (SongExporter.ParseKey(args[++i]) is not { } splitKey) { Console.Error.WriteLine("--split-at: use a note like C4 or Bb3, or a MIDI key"); return 1; }
            splitAt = splitKey;
            break;
        case "--strict-split": strictSplit = true; break;
        case "--part-files": partFiles = true; break;
        case "--min-seconds": minSeconds = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "--verbose": verbose = true; break;
        case "--pal": pal = true; break;
        case "--out": outPath = args[++i]; break;
        default: Console.Error.WriteLine($"Unknown option {args[i]}"); return 1;
    }
}

if (command == "scan") return Scan();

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
        var settings = new ExportSettings
        {
            Seconds = seconds,
            DetectLoop = secondsArg == null,
            MidiLoops = loops,
            Pal = pal,
            Midi = new ConversionOptions { PitchBend = bend, Expression = expression, TonalDrums = tonalDrums, ExcludeChannels = midiExclude },
            Sheet = new Quantizer.Options
            {
                UnitFrames = gridFrames, UnitsPerQuarter = unitsPerBeat, BeatsPerBar = beatsPerBar, BeatType = beatType, BarPhase = barOffset,
                Arpeggios = arpeggios == "last" ? ArpeggioStyle.LastNote : ArpeggioStyle.Chord,
                Trills = detail != "detailed",
                Triplets = triplets,
                Swing = swing,
                Slips = slips,
            },
            Notation = detail switch
            {
                "readable" => NotationOptions.Readable,
                "detailed" => NotationOptions.Detailed,
                _ => NotationOptions.Balanced,
            },
            WriteMusicXml = sheet,
            WriteQuantizedMidi = sheet,
            MinSeconds = minSeconds,
            WritePartFiles = sheet && partFiles,
        };
        settings.Notation.AutoGrandStaff = staffArg != "single";
        settings.Notation.GrandStaffSplit = splitAt;
        if (strictSplit) settings.Notation.GrandStaffBand = 0;
        foreach (var (name, mode) in partStaves) settings.Staves[name] = mode;
        string baseName = Path.GetFileNameWithoutExtension(path);
        var songs = all ? Enumerable.Range(0, nsf.TotalSongs) : new[] { song };

        foreach (int s in songs)
        {
            string target;
            if (all || (outPath != null && Directory.Exists(outPath)))
                target = Path.Combine(outPath ?? Path.GetDirectoryName(Path.GetFullPath(path))!, $"{baseName} - {s + 1:D2}.mid");
            else
                target = outPath ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $"{baseName} - {s + 1:D2}.mid");
            string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, Path.GetFileNameWithoutExtension(target));

            var a = SongExporter.Analyze(nsf, s, settings);
            if (SongExporter.IsShort(a.Loop, settings.MinSeconds))
            {
                Console.WriteLine($"Song {s + 1}: skipped, {SongExporter.UniqueSeconds(a.Loop):F1} s before it {(a.Loop.Kind == LoopKind.Ends ? "stops" : "repeats")}");
                continue;
            }
            if (onlyParts.Count > 0 || userExclude.Count > 0 || partStaves.Count > 0)
            {
                var names = SongExporter.ChannelNames(a.AllNotes);
                foreach (var n in onlyParts.Concat(userExclude).Concat(partStaves.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
                    if (!names.Contains(n, StringComparer.OrdinalIgnoreCase))
                        Console.Error.WriteLine($"Song {s + 1}: no channel \"{n}\" (it has {string.Join(", ", names)})");
                midiExclude.Clear();
                settings.SheetExclude.Clear();
                var everyChannel = a.AllNotes.Tonal.Select(t => t.Name).Concat(a.AllNotes.Drums.Select(d => d.Name));
                foreach (var n in everyChannel.Where(n => userExclude.Contains(n, StringComparer.OrdinalIgnoreCase) ||
                                                   onlyParts.Count > 0 && !onlyParts.Contains(n, StringComparer.OrdinalIgnoreCase)))
                {
                    midiExclude.Add(n);
                    settings.SheetExclude.Add(n);
                }
                a = SongExporter.Requantize(nsf, a, settings);
            }
            SongExporter.Export(nsf, a, stem, settings);
            var results = new MidiConverter(settings.Midi).BuildTracks(a.Notes, "").Results;
            Console.WriteLine($"Song {s + 1}: {string.Join(", ", results.Select(r => $"{r.Name} {r.NoteCount}"))} -> {stem}.mid");
            if (settings.DetectLoop)
                Console.WriteLine($"  Length: {a.Loop}; MIDI is {a.MidiEnd:F1} s");

            if (sheet)
            {
                var q = a.Sheet;
                string keyName = SongExporter.KeyName(q.KeyFifths, q.KeyIsMinor);
                Console.WriteLine($"  Sheet: {q.Grid}, key {keyName}, {q.OffGridNotes} notes off the grid -> {stem}.musicxml");
                if (SongExporter.TempoChanges(q) is { } tempo)
                    Console.WriteLine($"  Tempo: changes {q.Grid.Sections.Count - 1} times: {tempo}");
                if (q.MeterScores != null)
                    Console.WriteLine($"  Meter: {q.Grid.Meter} sensed (repetition by bar length: {string.Join(", ", q.MeterScores.OrderBy(k => k.Key).Select(k => $"{k.Key}={k.Value:F2}"))})");
                if (q.RepeatStartUnit != null)
                    Console.WriteLine($"  Repeat: bars {q.BarNumber(q.RepeatStartUnit.Value)}-{q.BarNumber(q.RepeatEndUnit!.Value - 1)}" +
                                      (RepeatMarks.ShortLastBar(q) is { } sb ? $" (the loop isn't whole bars: the last bar is {sb.Beats}/{sb.BeatType})" : ""));
                else if (q.EndText != null) Console.WriteLine($"  Repeat: the loop is shorter than a bar; the score ends with \"{q.EndText}\"");
                if (q.Grid.Fit < 0.85)
                    Console.WriteLine(q.Grid.HasTempoChanges
                        ? "  Warning: the grid fits poorly even with the tempo changes; try --grid to force a step."
                        : "  Warning: the grid fits poorly. The tempo may change mid-song; try --grid to force a step.");
            }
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
                          (log.Jammed ? ", CPU JAMMED" : "") + (log.Crashed ? ", driver crashed (BRK): the rest is silent" : ""));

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
            var decoded = ApuFrameDecoder.Decode(log).ToList();
            bool vrc6 = decoded.Count > 0 && decoded[0].Vrc6 != null;
            Console.WriteLine($"{"frame",6}  {"pulse1",-12}{"pulse2",-12}{"triangle",-12}{"noise",-8}{"dpcm",-6}" +
                              (vrc6 ? $"{"vrc6 p1",-12}{"vrc6 p2",-12}{"saw",-12}" : "") +
                              string.Concat(decoded.Count > 0 ? decoded[0].ExtraChannels.Select(c => $"{c.Name,-14}") : Array.Empty<string>()));
            string prev = "";
            foreach (var fr in decoded)
            {
                string row = $"{Pulse(fr.Pulse1, log.CpuClock),-12}{Pulse(fr.Pulse2, log.CpuClock),-12}{Tri(fr.Triangle, log.CpuClock),-12}{Noise(fr.Noise),-8}{(fr.DpcmStarted ? "hit" : ""),-6}";
                if (fr.Vrc6 is { } v)
                    row += $"{Pulse(v.Pulse1, log.CpuClock),-12}{Pulse(v.Pulse2, log.CpuClock),-12}" +
                           $"{(v.Saw.Audible ? $"{ApuFrameDecoder.NoteName(ApuFrameDecoder.MidiNote(ApuFrameDecoder.SawFrequency(v.Saw.Period, log.CpuClock)))} v{v.Saw.Volume}" : "-"),-12}";
                foreach (var x in fr.Extra)
                    row += $"{(x.Audible ? $"{ApuFrameDecoder.NoteName(ApuFrameDecoder.MidiNote(ExpansionChip.Hz(x)))} v{x.Volume}" : "-"),-14}";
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

// nsf2midi scan: report the songs where drums are still played as triangle or pulse notes.
int Scan()
{
    string[] files;
    if (Directory.Exists(path)) files = Directory.GetFiles(path, "*.nsf").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    else if (File.Exists(path)) files = new[] { path };
    else { Console.Error.WriteLine($"Can't find {path}"); return 1; }
    if (files.Length == 0) { Console.Error.WriteLine($"No .nsf files in {path}"); return 1; }

    int scanned = 0, flagged = 0, skipped = 0;
    foreach (var file in files)
    {
        NsfFile f;
        try { f = NsfFile.Load(file); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Can't read {file}: {e.Message}");
            continue;
        }
        bool header = false;
        var songs = songArg is int one ? new[] { one - 1 } : Enumerable.Range(0, f.TotalSongs);
        foreach (int s in songs)
        {
            if (s < 0 || s >= f.TotalSongs) continue;
            var (channels, loop) = DrumScan.Scan(f, s, pal);
            if (SongExporter.IsShort(loop, minSeconds)) { skipped++; continue; }
            scanned++;
            var hits = channels.Where(c => c.Flagged).ToList();
            if (hits.Count > 0) flagged++;
            if (hits.Count == 0 && !verbose) continue;
            if (!header) { Console.WriteLine(Path.GetFileName(file)); header = true; }
            var shown = verbose ? channels.Where(c => c.Count > 0).ToList() : hits;
            if (shown.Count == 0) { Console.WriteLine($"  Song {s + 1}: clean"); continue; }
            foreach (var c in shown)
            {
                string what = string.Join(", ", new[] { (c.Dives, "dive"), (c.Clicks, "click") }
                    .Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}{(x.Item1 == 1 ? "" : "s")}"));
                string at = string.Join(", ", c.Times.Take(4).Select(Clock)) + (c.Times.Count > 4 ? ", ..." : "");
                Console.WriteLine($"  Song {s + 1}: {c.Channel} {what} left as notes (of {c.Notes}){(c.Flagged ? "" : ", not flagged")}; at {at}");
            }
        }
    }
    Console.WriteLine($"{scanned} songs scanned, {flagged} flagged" + (skipped > 0 ? $", {skipped} skipped as short" : "") + ".");
    return 0;
}

static string Clock(double t) { int d = (int)Math.Round(t * 10); return $"{d / 600}:{d % 600 / 10:00}.{d % 10}"; }

static string Pulse(ChannelState c, double clock) =>
    c.Audible ? $"{ApuFrameDecoder.NoteName(ApuFrameDecoder.MidiNote(ApuFrameDecoder.PulseFrequency(c.Period, clock)))} v{c.Volume}" : "-";

static string Tri(ChannelState c, double clock) =>
    c.Audible ? ApuFrameDecoder.NoteName(ApuFrameDecoder.MidiNote(ApuFrameDecoder.TriangleFrequency(c.Period, clock))) : "-";

static string Noise(ChannelState c) => c.Audible ? $"n{c.Period:X} v{c.Volume}" : "-";

static IEnumerable<string> NameList(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
