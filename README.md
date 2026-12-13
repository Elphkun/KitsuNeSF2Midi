# KitsuNeSF2Midi

KitsuNeSF2Midi turns NES and Famicom music (`.nsf` files) into MIDI, and can also write
sheet music from it: a MusicXML score and a quantized MIDI that you can open in MuseScore,
Finale, Dorico or any other notation app.

It is a modern rebuild of the classic **NSF2MIDI** converter, with two goals that pull in
different directions: keep every detail of what the sound chip plays (data fidelity), and
produce a score a person can actually read and play (readability). The app lets you choose
where to land between the two, song by song.

It comes in two parts:

- **KitsuNeSF2Midi**, a desktop app with a piano roll preview and live playback.
- **nsf2midi**, a command line tool for batch work and scripting.

Both use the same conversion library, so they give the same results for the same settings.

## Features

**Sound chips.** The NES's own 2A03 (two pulses, triangle, noise, DPCM samples) and every
Famicom expansion chip in the NSF format:

| Chip | Example games | Channels |
|---|---|---|
| 2A03 | every NES game | Pulse 1, Pulse 2, Triangle, Noise, DPCM |
| Konami VRC6 | Akumajou Densetsu, Madara, Esper Dream 2 | 2 pulses (8 duty settings), sawtooth |
| Nintendo MMC5 | Just Breed, Metal Slader Glory | 2 pulses |
| Famicom Disk System | Metroid, Zelda II (Link no Bouken) | 1 wavetable |
| Konami VRC7 | Lagrange Point | 6 FM voices |
| Sunsoft 5B | Gimmick! | 3 squares |
| Namco 163 | Megami Tensei II (N106) | up to 8 wavetables |

**MIDI as played.** One track per channel, with vibrato and slides as pitch bend and
envelopes and fades as CC11 expression. Kicks and toms that a game plays as quick pitch
dives on the triangle or a pulse are moved to the drum track (this can be turned off).

**Sheet music.** From the same song it can write:

- a **MusicXML** score, one part per channel, with key signature, sensible accidentals,
  clefs, dynamics, grace notes, slide marks, trills and drum staves;
- a **quantized MIDI**, where every note sits on the beat grid at the song's real tempo.

To get there it:

- finds the **beat grid** and tempo, including songs that change tempo partway through;
- writes **triplets** where the notes fall in threes, and **swing** as even notes under a
  Swing marking;
- follows **timing slips**, where a driver now and then holds a step one frame longer, so
  the bar lines stay in place;
- senses the **time signature** (4/4, 3/4, 5/4, 7/4), and takes compound meters
  (6/8, 9/8, 12/8) when you set them;
- finds where the song **loops** and writes the loop once between **repeat signs**.

**Desktop app.** Song list, per-channel MIDI and score choices, staff and clef per channel,
a **Readable / Balanced / Detailed** setting for how much the score shows, rhythm grid
overrides, a piano roll that shows notes as played and as written, and a **Listen** button
that plays the song in the app with a progress bar.

## Getting started

### What you need

- The [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
- Visual Studio 2022 (with the ".NET desktop development" workload) if you want an IDE,
  or just the `dotnet` command line.
- Some `.nsf` files. Rips of most NES and Famicom soundtracks are easy to find online.

The app is built on [Avalonia](https://avaloniaui.net/), so it runs on Windows, macOS
and Linux. Live playback inside the app is Windows only; elsewhere **Listen** opens the
preview in your own audio player.

### Build in Visual Studio

1. Open `NsfToMidi.sln`.
2. Right-click **NsfToMidi.Gui** and choose **Set as Startup Project**.
3. Press F5. The app opens as KitsuNeSF2Midi.

To run the command line tool from Visual Studio instead, make **NsfToMidi.Cli** the
startup project and put its arguments in *Project Properties > Debug > Command line
arguments*.

### Build from the command line

```
dotnet build -c Release
dotnet run --project src/NsfToMidi.Gui
dotnet run --project src/NsfToMidi.Cli -- convert "Mega Man 2.nsf" --song 2 --sheet
```

To make a standalone build you can copy to another PC:

```
dotnet publish src/NsfToMidi.Gui -c Release -r win-x64 --self-contained -o publish/app
dotnet publish src/NsfToMidi.Cli -c Release -r win-x64 --self-contained -o publish/cli
```

Use `osx-arm64`, `osx-x64` or `linux-x64` in place of `win-x64` for other systems.

## Using the app

Open an NSF with **Open NSF...** or drop it on the window.

- **Songs.** Click a song to preview it; checked songs are exported (**All** / **None**
  check or clear them all). **Stop where the song loops** (on by default) finds each song's
  loop. **Times through the loop in the MIDI** is 1 to 4. When no loop is found, or loop
  finding is off, the length box sets how long to play. **PAL timing** plays every song at
  the PAL speed. **Hide under N s** hides sound effects and jingles: each song's length is
  measured in the background (shown next to it in the list) as how long it plays before it
  repeats or stops, so a looping alarm counts as short. Hidden songs aren't exported.
- **Save to.** The folder exports go to (the NSF's own folder until you pick another), and
  which files to write: **MIDI (as played)**, **Score (MusicXML)** and **MIDI (quantized)**.
  **Each part as its own score** also writes one MusicXML file per part, like band parts
  (`Mega_Man_2 - 03 - Pulse 1.musicxml`), with the same bar numbers as the full score.
  **Export checked songs** writes them; press it again to cancel.
- **Channels.** For each channel: whether it goes into the MIDI, whether it goes into the
  score, and its staff: Auto, Treble, Treble 8va, Bass, Grand staff (treble and bass) or
  Bass 8vb (for very low parts; Auto never picks it). The note beside it says what Auto
  chose. **Only** exports just that channel, in both the MIDI and the score; press it again,
  or **All channels**, to bring every channel back. The rhythm grid and key are still worked
  out from the whole song, so a part on its own lines up with the full score.
- **Score detail.** **Readable** keeps the page clean for playing; **Detailed** writes
  everything the chip does; **Balanced** sits between. Or set each part yourself (the preset
  then reads Custom): grace notes, slides as scoop / fall marks, fast warbles as trills,
  arpeggios as the landing note only, how much the dynamics are smoothed, and whether Auto
  may put very wide parts on two staves. **Two staves split at** sets the lowest note on the
  treble staff (middle C by default). **Keep runs near the split on one staff** (on by
  default) leaves notes within a major third of the split on the staff the line is already
  on, so a run around middle C gets a ledger line or two instead of hopping between staves.
  Across 207 test songs this halved the hops (3,816 to 2,024).
- **Rhythm grid.** The detected step, steps per beat, time signature and first bar line,
  each of which you can override when the bars look wrong. **Other steps to try** lists
  alternatives with their fit, and **Back to automatic** undoes your changes. Checkboxes
  turn triplets, swing and timing-slip following on or off.
- **MIDI (as played).** Pitch bend for vibrato and slides, CC11 expression for volume
  changes, and whether kicks and toms played on pitched channels go to the drums (this
  affects the score too).
- **Preview.** A piano roll of the selected song. Outlines are the notes as played; filled
  blocks are the notes as they will be written, so you can see what quantizing did. The
  loop is shaded orange between the repeat signs, and the part after the backward repeat
  (which is only in the MIDI) is greyed. It updates as you change settings.
- **Open score** opens the selected song's score in your notation app (whatever opens
  `.musicxml` files).
- **Listen** plays a rough audio preview of the song, with nothing written to disk. A bar
  shows the rendering progress, then the playing time. Press the button again (it reads
  Cancel, then Stop) to stop; choosing another song stops it too.

## Command line

```
nsf2midi <command> <file.nsf> [options]
```

Songs are numbered from 1, as in NSF players. Without `--song`, the NSF's starting song
is used.

| Command | What it does |
|---|---|
| `convert` | Writes MIDI, and with `--sheet` also the score and quantized MIDI. |
| `scan` | Lists the songs whose triangle or pulses still sound like drums. Takes an NSF or a folder of them. Writes no files. |
| `info` | Prints the header: title, artist, song count, speed, region, expansion chips. |
| `notes` | Prints what each channel plays, frame by frame (only rows that change). Pitches show cents off, so `A#4-7` is 7 cents flat; vibrato shows up this way. |
| `log` | Prints the raw sound register writes: frame, CPU cycle in the frame, address, value. |
| `wav` | Renders a rough audio preview to a WAV file. |

### Examples

```
nsf2midi convert "Mega Man 2.nsf" --song 2
nsf2midi convert "Mega Man 2.nsf" --song 2 --loops 3
nsf2midi convert "Mega Man 2.nsf" --all --out C:\Music\MegaMan2
nsf2midi convert "Mega Man 2.nsf" --song 8 --sheet --detail readable
nsf2midi convert "Maniac Mansion.nsf" --song 3 --sheet --meter 12/8 --units-per-beat 2
nsf2midi convert "Akumajou Densetsu.nsf" --song 2 --sheet --parts "VRC6 Pulse 2" --part-staff "VRC6 Pulse 2=grand"
nsf2midi convert "Metal Slader Glory.nsf" --all --min-seconds 15
nsf2midi scan  C:\NSF
nsf2midi info  "Mega Man 2.nsf"
nsf2midi notes "Mega Man 2.nsf" --song 2 --seconds 10
nsf2midi wav   "Mega Man 2.nsf" --song 2 --seconds 30 --out preview.wav
```

Files are named `<nsf name> - NN.mid` (plus `.musicxml` and ` (quantized).mid` with
`--sheet`) and go next to the NSF unless `--out` names a file or folder.

### Options for every command

| Option | Meaning |
|---|---|
| `--song N` | Which song (from 1). |
| `--seconds S` | Play exactly S seconds. For `convert` this turns loop finding off. Other commands default to 10 s. |
| `--pal` | Use PAL timing. |
| `--out path` | Output file, or a folder for `convert`. |

### Options for `convert`

NSFs don't store how long a song is, so by default `convert` plays each song for up to
10 minutes and looks for where the music starts repeating exactly. The MIDI then holds the
intro and the loop twice, or stops just after a song that ends. If no loop is found it
plays 120 seconds.

| Option | Meaning |
|---|---|
| `--all` | Convert every song in the file. |
| `--loops N` | Times through the loop in the MIDI (1 to 16, default 2). |
| `--no-bend` | No pitch bend (vibrato and slides are dropped). |
| `--no-expression` | No CC11 volume changes inside notes. |
| `--keep-tonal-drums` | Leave kicks and toms played on the triangle or pulses as notes on their channel. |
| `--sheet` | Also write `<name>.musicxml` and `<name> (quantized).mid`. |
| `--parts "Pulse 1,Triangle"` | Export only these channels (MIDI and score). Names ignore case; a name the song doesn't have is reported with the list of names it does have. |
| `--exclude "Noise,DPCM"` | Leave these channels out of the MIDI and the score. |
| `--min-seconds N` | Skip songs shorter than N seconds, for packs full of sound effects. The length is how long a song plays before it repeats or stops, so a looping alarm counts as short even though it never ends. Off by default. |

### Score options (with `--sheet`)

| Option | Meaning |
|---|---|
| `--detail readable\|balanced\|detailed` | How many marks the score gets (default balanced). Detailed also writes trills out note by note. |
| `--arpeggios chord\|last` | Fast arpeggios as the chord they outline, or just the note they land on. |
| `--staff auto\|single` | `single` never splits a part onto two staves. |
| `--part-staff "Name=mode"` | Staff for one part: `auto`, `treble`, `treble8va`, `bass`, `bass8vb` or `grand`. Repeat it for more parts. |
| `--split-at C4` | Lowest note on the treble staff of a grand staff (a note name like `Bb3`, or a MIDI key). |
| `--strict-split` | On a grand staff, split exactly at the split note instead of keeping runs near it on one staff. |
| `--part-files` | Also write each part as its own `<name> - <part>.musicxml`. |
| `--grid F` | Force the grid step to F frames, e.g. `--grid 6.5`. |
| `--units-per-beat N` | How many steps make a beat (4 means steps are sixteenths). |
| `--beats N` | Beats per bar. |
| `--meter N/D` | Whole time signature, e.g. `3/4`, `6/8`, `12/8`. D must be 4 or 8. |
| `--bar-offset N` | Move the bar lines by N steps. |
| `--no-triplets` | Keep every beat on the straight grid. |
| `--no-swing` | Write swung notes where they fall, not as even notes marked Swing. |
| `--no-slips` | Keep one fixed grid step even when the driver now and then adds a frame. |

`convert --sheet` prints a summary for each song: the tempo, grid step and how well the
notes fit it, the key, the sensed meter, any tempo changes, and which bars repeat. When the
fit is poor it says so; that's the time to try `--grid`, `--units-per-beat` or `--meter`.

### The `scan` command

Many drivers play kicks, toms and snare bodies on the triangle or a pulse. By default
`convert` moves them to a "Kicks & toms" drum part, but some can slip through and stay
as short notes. `scan` plays each song (the intro and one pass of the loop), applies
the same rules, and lists only the songs where enough is left over to be worth a look:

```
nsf2midi scan C:\NSF --min-seconds 15
Gremlins_2.nsf
  Song 8: Triangle 7 dives left as notes (of 33); at 0:00.5, 0:01.1, 0:05.8, 0:06.5, ...
...
Strider.nsf
  Song 14: Triangle 8 dives left as notes (of 165); at 0:16.2, 0:16.4, 0:16.6, 0:16.8, ...
438 songs scanned, 8 flagged, 378 skipped as short.
```

A *dive* is a short note that falls in pitch like a kick or tom (on a pulse, only one that
lands with a noise or DPCM hit counts, since many leads start notes with a quick drop). A
*click* is a two- or three-frame triangle note on a noise or DPCM hit, like a snare's body,
counted only at a pitch where most such notes land on hits (otherwise it's a fast arpeggio).
A channel is flagged with at least 6 of them that are also at least 3 % of its notes. The
times help you find them in the `notes` output or the app's piano roll.

| Option | Meaning |
|---|---|
| `--song N` | Scan only song N of each file. |
| `--min-seconds N` | Leave out songs shorter than N seconds (see `convert`). |
| `--verbose` | List every song, with its leftovers even when they're too few to flag. |

## How the MIDI is laid out

| Track | MIDI channel | Program (GM) | Notes |
|---|---|---|---|
| Pulse 1, Pulse 2 | 1, 2 | 81 Square Lead | |
| Triangle | 3 | 34 Fingered Bass | |
| VRC6 Pulse 1, 2 | 4, 5 | 81 Square Lead | VRC6 songs only |
| Sawtooth | 6 | 82 Saw Lead | VRC6 songs only |
| MMC5 Pulse 1, 2 | next free | 81 Square Lead | MMC5 songs only |
| FDS | next free | 83 Calliope Lead | FDS songs only |
| VRC7 FM 1-6 | next free | nearest to the preset it plays most | VRC7 songs only |
| N163 Wave 1-8 | next free | 81 Square Lead | Namco 163 songs only |
| 5B Square A, B, C | next free | 81 Square Lead | Sunsoft 5B songs only |
| Noise | 10 (drums) | | hi-hat, snare or kick by noise pitch; cowbell for the metallic mode |
| Kicks & toms | 10 (drums) | | drums played on the triangle or pulses (see below) |
| DPCM | 10 (drums) | | each distinct sample gets its own drum key |

"Next free" means channel 4 onward (7 onward with VRC6), skipping 10, in the order shown.

- **Velocity** is the note's peak volume, and volume changes inside a note are CC11
  expression. Both use a square-root curve, because NES volume is linear in amplitude while
  MIDI loudness is roughly squared. The original NSF2MIDI does the same.
- **Pitch bend** carries vibrato and slides, with the bend range set to 24 semitones
  (RPN 0) so big sweeps fit.
- **Tempo.** The as-played MIDI uses a fixed 120 BPM, so its timing is exact in seconds but
  its bar lines don't match the music. The quantized MIDI has the real tempo and bars.
- **Kicks and toms.** Many drivers (Sunsoft's, Capcom's, Konami's) play a kick or tom as a
  few frames of the triangle or a pulse diving in pitch. Those blips go to the "Kicks & toms"
  track, lined up with the noise or DPCM hit they belong to. Some drivers also put a short
  triangle click under each snare; when it keeps landing on drum hits it becomes a snare.
  On a pulse channel a dive only counts as a drum when it's a steady pattern, so a melodic
  fall stays a note. The pattern can be part of what the pulse plays: Lagrange Point's
  Pulse 1 plays kicks, hi-hat blips and quiet tails, and the kicks (8 or more dives from one
  pitch, on drum hits) still move. A dive straight on from a held note is that note falling
  off at its end (Maniac Mansion's bass), and stays. A pulse fall is also kept as music when it holds its pitch before
  dropping, steps down slowly by semitones (a chromatic run or slide), or is a quiet echo
  running into the next, louder note (Castlevania 3's pulses echo every note this way).
- **Expansion chips.** VRC7 and 5B volumes are written as "15 minus attenuation", since
  both chips step in 3 dB. FDS notes are written at the carrier's pitch (frequency
  modulation is ignored), an octave or two up when the wave repeats inside its 64 steps.
  A VRC7 channel gets the General MIDI program closest to its preset instrument (violin,
  guitar, piano, flute, clarinet, oboe, trumpet, organ, horn...).

## How the score is made

1. **Beat grid.** NES drivers move in rows of a fixed number of frames (sometimes
   fractional, like 6.5, when a driver uses a tempo accumulator). The converter finds the
   step most note starts land on, picks the note value that gives a tempo between 60 and
   200 BPM, and places bar lines where the strongest notes fall. Songs that change speed get
   a tempo map, with a new metronome mark at the bar where each change happens. Each beat is
   then written straight or as a triplet, whichever its notes sit on; steady long-short
   pairs become swing; and occasional one-frame slips are followed so the bars stay lined
   up (Maniac Mansion song 7 went from 82 % to 99 % fit).
2. **Quantize.** Note starts and lengths snap to the grid. Each channel is one voice.
3. **Simplify.** Vibrato and envelopes are dropped. Sweeps become fall / doit marks and
   slides into a note become scoops. Short notes leading into a held note become grace
   notes, fast arpeggios become chords, and fast two-note warbles become a trill. Loudness
   becomes dynamics from pp to ff, smoothed so echoes and accents don't flood the page.
4. **Meter.** Music repeats in whole bars, so the converter checks how often notes come
   back 2 to 7 beats later. 4/4 wins unless 3/4, 5/4 or 7/4 is clearly stronger. Compound
   meters (6/8, 9/8, 12/8) are not detected; set them in the app or with `--meter`.
5. **Write.** MusicXML 4.0, one part per channel. The key comes from key finding, and
   accidentals are spelled from the key and the line (F# rather than Gb as G minor's
   leading tone, C# rising to D, Ab falling to G). Each part gets the clef with the fewest
   ledger lines, or two staves when it jumps between bass and melody (notes near the split
   stay on the staff the line is on). Noise and DPCM get
   drum staves. Empty parts are left out.
6. **Repeats.** A looping song is written once: the intro, then the loop between repeat
   signs. If the loop isn't a whole number of bars, its last bar is written short with its
   own time signature (e.g. 7/8). A loop shorter than a bar is written once with "Loops
   back to bar N". A song that ends gets a final bar line.

## Limitations

- The **Listen** preview and the `wav` command are a rough check that the music is read
  right, not an accurate NES sound emulator (no DPCM samples, envelopes or sweeps).
- **Namco 163** is checked on Megami Tensei II (an N106 rip). Its driver reads $4800 to
  skip bytes, so reads of sound RAM are emulated too. Sunsoft 5B noise and hardware envelopes, and FDS frequency modulation, are not
  modelled.
- Some songs still need a human: rhythms that mix even and late notes (Maniac Mansion
  song 4 comes out as busy but exact triplets), tempo drifts that are neither a steady step
  nor whole-frame slips, and meter changes mid-song (one meter per song).
- A few rips have broken or hanging tracks; the converter writes whatever the driver plays.

If a song converts badly, please open an issue with the NSF's name and the song number.

## Project layout

```
NsfToMidi.sln
KitsuNeSF2Midi.ico
src/
  NsfToMidi.Core/        the conversion library
    Emulation/           the 6502 CPU
    Nsf/                 NSF loading, the player, frame decoding, the audio preview
    Apu/                 sound chip models: 2A03, VRC6 and the other expansion chips
    Conversion/          note extraction, loop finding, tonal drums and the drum scan, MIDI conversion
    Midi/                a small Standard MIDI File writer
    Notation/            beat grid, meter, quantizing, pitch spelling, repeats, MusicXML
  NsfToMidi.Gui/         the desktop app, KitsuNeSF2Midi.exe (Avalonia 11)
  NsfToMidi.Cli/         the command line tool, nsf2midi.exe
tests/
  NsfToMidi.Tests/       xUnit tests
```

The code keeps the working name NsfToMidi; the product is KitsuNeSF2Midi.

## Tests

```
dotnet test
```

or **Test > Run All Tests** in Visual Studio. The CPU is checked instruction by
instruction against the standard `nestest` log. The conversion and notation tests, and a
smoke test that plays every song, use NSF rips from a `test-files/` folder at the solution
root. That folder is not in the repository (the rips are game music), so put your own NSFs
there; tests whose files are missing are skipped.

## Credits

KitsuNeSF2Midi is a tribute to **NSF2MIDI**, the long-standing Japanese NSF-to-MIDI
converter (version 0.14, with its English translation), which many of us used for years to
study NES music. Its output was the reference for this rebuild: the velocity curve, note
splitting on restarts and the overall MIDI layout follow its lead, and everything past
that (expansion chips, loops, sheet music) builds on top.

Thanks also to the [NESdev wiki](https://www.nesdev.org/wiki/) for the NSF format and the
sound chip documentation this is built from, and to the authors of `nestest`.

## License

KitsuNeSF2Midi is released under the [MIT License](LICENSE): use it, change it, share it,
or build on it, as long as the copyright notice comes along. It comes with no warranty.

NES and Famicom are trademarks of Nintendo. Game music belongs to its owners; this tool
does not include any.
