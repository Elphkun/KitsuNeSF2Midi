# NsfToMidi

A modern rebuild of NSF2MIDI: converts NES music files (.nsf) to MIDI, with an optional
cleanup pass for sheet music (planned).

## Status

Steps 1 and 2 of 4 are done.

1. **NSF player core** (done). Parses NSF headers, emulates the 6502 with bankswitching,
   runs INIT/PLAY each frame, and logs every sound register write.
2. **MIDI conversion** (done). Models the APU's envelopes, length counters, triangle linear
   counter and sweep units, then turns each channel into MIDI notes.
3. **Cleanup / quantize pass** for notation software.
4. **VRC6 expansion audio, then a GUI.**

## Projects

- `src/NsfToMidi.Core`: the library.
  - `Emulation/`: the 6502 CPU.
  - `Nsf/`: NSF loading, the player, frame decoding, the WAV preview.
  - `Apu/`: the sound chip register model (envelopes, counters, sweep, frame counter).
  - `Conversion/`: note extraction and MIDI conversion.
  - `Midi/`: a small Standard MIDI File writer.
- `src/NsfToMidi.Cli`: the `nsf2midi` command line tool.
- `tests/NsfToMidi.Tests`: xUnit tests. The CPU is checked instruction by instruction
  against the standard `nestest` log, and every song in `test-files/` is smoke tested.

## Command line

Songs are numbered from 1.

```
nsf2midi convert "test-files\Mega_Man_2.nsf" --song 2 --seconds 120
nsf2midi convert "test-files\Mega_Man_2.nsf" --all --out C:\some\folder
nsf2midi info  "test-files\Mega_Man_2.nsf"
nsf2midi notes "test-files\Mega_Man_2.nsf" --song 2 --seconds 10
nsf2midi log   "test-files\Mega_Man_2.nsf" --song 2 --seconds 2
nsf2midi wav   "test-files\Mega_Man_2.nsf" --song 2 --seconds 30 --out preview.wav
```

- `convert` writes MIDI (default 120 seconds per song, since NSFs don't store song length).
  `--no-bend` drops pitch bend, `--no-expression` drops volume changes inside notes.
- `info` prints the header.
- `notes` prints what each channel plays, frame by frame (only rows that change).
  Pitches show cents off, e.g. `A#4-7` is 7 cents flat (vibrato shows up this way).
- `log` prints the raw register writes: frame, CPU cycle within the frame, address, value.
- `wav` renders a rough audio preview to check the player reads the music right. It is
  not an accurate NES sound emulator (no DPCM samples, envelopes or sweeps).

In Visual Studio, set `NsfToMidi.Cli` as the startup project and put the arguments in
Project Properties > Debug > Command line arguments.

## How the MIDI is laid out

| Track | MIDI channel | Program (GM) | Notes |
|---|---|---|---|
| Pulse 1 | 1 | 81 Square Lead | |
| Pulse 2 | 2 | 81 Square Lead | |
| Triangle | 3 | 34 Fingered Bass | |
| Noise | 10 (drums) | | hi-hat / snare / kick by noise pitch, cowbell for metallic mode |
| DPCM | 10 (drums) | | each distinct sample gets its own drum key |

- Velocity is the note's peak volume, and volume changes inside a note (envelopes, fades)
  are CC11 expression. Both use a square-root curve, because NES volume is linear in
  amplitude while MIDI loudness is roughly squared. The original NSF2MIDI does the same.
- Vibrato and slides are pitch bend, with the bend range set to 24 semitones (RPN 0), so big sweeps fit.
- Tempo is a fixed 120 BPM, so the timing is exact in seconds but the bar lines don't
  line up with the music yet. Tempo detection comes in step 3.

Note rules: a new note starts when a channel turns on, when the pitch jumps by half a
semitone or more between samples, when the volume rises again after decaying, or (on the
pulse channels) when the driver restarts the note on the chip. Restarts are ignored for a
channel whose driver restarts on most frames anyway. Noise hits follow the same rules
minus restarts, so a rattle that changes noise pitch while fading stays one hit. Fast
runs of tiny steps in one direction (hardware sweeps, triangle kick drums) are merged
back into one bending note.

## Test files

`test-files/` holds NSF rips used by the smoke tests. They are game music, so think about
whether you want them in a public repository. The tests skip any that are missing.
