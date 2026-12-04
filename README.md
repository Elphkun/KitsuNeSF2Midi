# KitsuNeSF2Midi

A modern rebuild of NSF2MIDI: converts NES music files (.nsf) to MIDI, with an optional
cleanup pass for sheet music (planned).

## Status

Steps 1 to 4 are done, and the GUI is up (step 5).

1. **NSF player core** (done). Parses NSF headers, emulates the 6502 with bankswitching,
   runs INIT/PLAY each frame, and logs every sound register write.
2. **MIDI conversion** (done). Models the APU's envelopes, length counters, triangle linear
   counter and sweep units, then turns each channel into MIDI notes.
3. **Cleanup for sheet music** (done). Finds the beat grid, quantizes, simplifies, and
   writes MusicXML plus a quantized MIDI.
4. **VRC6 expansion audio** (done). Konami's VRC6 chip (Akumajou Densetsu,
   Madara, Esper Dream 2) adds two pulse channels with 8 duty settings and a sawtooth.
   They have no envelopes, so the register values are what you hear.
7. **Other expansion chips** (done). Each chip's channels get their own tracks and staves,
   after the 2A03's (and VRC6's):
   - **MMC5** (Just Breed, Metal Slader Glory): two more pulse channels, like the 2A03's
     but without the sweep. A channel parked at an ultrasonic period (below 8) is silent. (Koei's MMC5 games, such as Nobunaga's Ambition 2 and Romance
     of the Three Kingdoms 2, use the mapper but not its sound, so they play on the 2A03 only.)
   - **FDS** (Famicom Disk System games): one wavetable channel with a volume envelope.
     The pitch is the carrier's; frequency modulation (vibrato) is ignored. If a wave
     repeats inside its 64 steps (2 or 4 times), the note is written one or two octaves up,
     as it sounds. FDS rips run from RAM, and bankswitched ones copy banks into it.
   - **VRC7** (Lagrange Point): six FM channels. Notes follow key-on, and each channel
     is voiced with the GM program nearest the preset instrument it plays most
     (Violin, Guitar, Piano, Flute, Clarinet, Oboe, Trumpet, Organ, Horn, ...).
   - **Sunsoft 5B** (Gimmick!): three square channels. The 5B's noise and hardware
     envelope shapes are not modelled; envelope mode counts as full volume.
   - **Namco 163**: up to eight wavetable channels. Written from the spec but untested,
     since no N163 rip was available.
   VRC7 and 5B volumes are written as "15 minus attenuation", since both chips step in
   3 dB and drivers treat them as a loudness scale.

5. **GUI** (first version). See below.
6. **Loops** (done). Finds where each song starts repeating, or where it ends. The MIDI is
   the intro plus the loop twice; the score writes the loop once between repeat signs.

## The app (`KitsuNeSF2Midi.exe`)

Set `NsfToMidi.Gui` as the startup project and run it (Avalonia, so it also runs on
macOS and Linux). Open an NSF with the button or drop it on the window.

- **Songs:** click one to preview it; checked songs are exported. "Stop where the song
  loops" (on by default) finds each song's loop; "Times through the loop in the MIDI" is
  1 to 4. The length box is used when no loop is found, or for every song when loop finding
  is off. PAL timing applies to every song.
- **Channels:** for each channel, whether it goes into the MIDI and into the score, and
  its staff: Auto, treble, treble 8va, bass, or a grand staff (treble and bass, split at
  middle C). The note next to it says what Auto picked.
- **Score detail:** Readable / Balanced / Detailed presets, or set each one yourself:
  grace notes, slide marks, arpeggios as chords or the landing note, how smoothed the
  dynamics are, and whether Auto may use two staves.
- **Rhythm grid:** force the step, steps per beat, time signature and bar offset when the
  detection is wrong for a song.
- **MIDI (as played):** pitch bend and CC11 expression on or off, and whether kicks and
  toms played on pitched channels go to the drums (on by default; affects the score too).
- **Preview:** a piano roll of the selected song. Outlines are the notes as played, filled
  blocks are the notes as they'll be written, so you can see what quantizing did. The loop
  is shaded orange between the repeat signs; after the backward repeat the roll is greyed
  (that part is only in the MIDI). It updates as you change settings.
- **Open score** opens the current song in your notation app (whatever opens .musicxml),
  and **Listen** plays a rough audio preview right in the app, with no file written. A bar
  shows the rendering progress, then the playing time. Press the button again (it reads
  Cancel, then Stop) to stop; picking another song stops it too. On systems other than
  Windows the preview opens in your audio player from a temp WAV instead.

## Projects

- `src/NsfToMidi.Core`: the library.
- `src/NsfToMidi.Gui`: the desktop app (Avalonia 11).
  - `Emulation/`: the 6502 CPU.
  - `Nsf/`: NSF loading, the player, frame decoding, the WAV preview.
  - `Apu/`: the sound chip register model (envelopes, counters, sweep, frame counter).
  - `Conversion/`: note extraction and MIDI conversion.
  - `Midi/`: a small Standard MIDI File writer.
  - `Notation/`: beat grid detection, quantizing, key finding, MusicXML and quantized MIDI.
- `src/NsfToMidi.Cli`: the `nsf2midi` command line tool.
- `tests/NsfToMidi.Tests`: xUnit tests. The CPU is checked instruction by instruction
  against the standard `nestest` log, and every song in `test-files/` is smoke tested.

## Command line

Songs are numbered from 1.

```
nsf2midi convert "test-files\Mega_Man_2.nsf" --song 2
nsf2midi convert "test-files\Mega_Man_2.nsf" --song 2 --loops 3
nsf2midi convert "test-files\Mega_Man_2.nsf" --song 2 --seconds 120
nsf2midi convert "test-files\Mega_Man_2.nsf" --all --out C:\some\folder
nsf2midi convert "test-files\Mega_Man_2.nsf" --song 3 --seconds 60 --sheet
nsf2midi info  "test-files\Mega_Man_2.nsf"
nsf2midi notes "test-files\Mega_Man_2.nsf" --song 2 --seconds 10
nsf2midi log   "test-files\Mega_Man_2.nsf" --song 2 --seconds 2
nsf2midi wav   "test-files\Mega_Man_2.nsf" --song 2 --seconds 30 --out preview.wav
```

- `convert` writes MIDI. NSFs don't store song length, so it plays each song for up to
  10 minutes and looks for where the music starts repeating exactly. The MIDI then has the
  intro and the loop twice (`--loops N` for another count), or stops just after a song that
  ends. If no loop is found it uses 120 seconds. `--seconds S` turns loop finding off and
  plays exactly S seconds.
  `--no-bend` drops pitch bend, `--no-expression` drops volume changes inside notes.
  `--sheet` also writes `<name>.musicxml` and `<name> (quantized).mid` (see below).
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
| VRC6 Pulse 1 | 4 | 81 Square Lead | only for VRC6 songs |
| VRC6 Pulse 2 | 5 | 81 Square Lead | only for VRC6 songs |
| Sawtooth | 6 | 82 Saw Lead | VRC6; loudness comes from the accumulator rate (42 = full) |
| MMC5 Pulse 1, 2 | next free | 81 Square Lead | only for MMC5 songs |
| FDS | next free | 83 Calliope Lead | only for FDS songs |
| VRC7 FM 1-6 | next free | nearest to its main preset | only for VRC7 songs |
| 5B Square A, B, C | next free | 81 Square Lead | only for Sunsoft 5B songs |
| N163 Wave 1-8 | next free | 81 Square Lead | only for Namco 163 songs |
| Noise | 10 (drums) | | hi-hat / snare / kick by noise pitch, cowbell for metallic mode |
| Kicks & toms | 10 (drums) | | drums the game plays on the triangle or pulses (see below) |
| DPCM | 10 (drums) | | each distinct sample gets its own drum key |

"Next free" means MIDI channel 4 onward (7 onward after VRC6), skipping 10, in the order
MMC5, FDS, VRC7, N163, 5B.

Many drivers (Sunsoft's, Capcom's, Konami's) play kicks and toms as a few frames of the
triangle or a pulse diving in pitch. Those blips are moved to a "Kicks & toms" drum track,
lined up with the noise or DPCM hit they're part of: kick when the dive bottoms out low, toms
higher up (a kick that starts with a frame or two high up, then drops, is still a kick). On
the triangle any dive of 1.2+ semitones within 8 frames counts; on a pulse it counts only as
a pattern (8+ of them, mostly on drum hits or at one pitch), so a melodic fall stays a note.
Some drivers also put a two- or three-frame triangle "click" under each snare; when the same
click lands on a noise or DPCM hit again and again, it becomes a snare (key 38) on this track.
`--keep-tonal-drums` (or the app's checkbox) leaves them as notes.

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

Tremolo: some drivers (Metal Slader Glory, Batman, Totally Rad) wobble a note's volume a step
up and down as it decays (9, 7, 8, 5, 6 ...), sometimes touching zero for a frame. A
channel that does this often (a one-step rise at least every 10 frames) is read as
tremolo: one-step rises and dips to silence of up to 2 frames stay inside the note,
unless the note comes back louder or at a new pitch.

## Sheet music (`--sheet`)

1. **Beat grid.** NES drivers move in rows of N frames (N can be fractional, e.g. 6.5,
   when a driver uses a tempo accumulator). The converter finds the step that the most
   note starts land on, picks the note value that gives a tempo between 60 and 200 BPM,
   and places bar lines where the strongest notes fall. A song that speeds up or slows
   down gets a tempo map (a new metronome mark at the bar where each change happens).
   **Triplets:** each beat is straight or triplet, whichever its notes sit on. Triplet
   beats get 3-brackets in the score and exact two-thirds timing in the quantized MIDI;
   a staff playing plain eighths under another staff's triplets keeps its eighths.
   `--no-triplets` (or the GUI checkbox) keeps every beat straight.
   **Swing:** a song that plays its pairs long-short all the way through (Batman song 6
   plays sixteenths 8 + 6 frames) is written as even notes under a "Swing 16ths (4:3)"
   marking; the quantized MIDI still plays them long-short. Triplets win where they fit
   clearly better. `--no-swing` (or the GUI checkbox) turns this off.
   **Timing slips:** some drivers run on a whole number of frames per step but now and
   then hold a step one frame longer, at no steady rate (Maniac Mansion song 7: 8-frame
   sixteenths with a stray 9 every so often). One fixed step drifts against that. The grid
   then follows instead: where a note lands a frame late and the next few agree, it steps
   with them, so the bars stay lined up (song 7 went from 82 % to 99 %). Slips are only
   used when they lift the fit clearly. `--no-slips` (or the GUI checkbox) keeps one step.
2. **Quantize.** Note starts and lengths snap to the grid; each channel is one voice.
3. **Simplify.** Vibrato and envelopes are dropped. Sweeps become falloff/doit marks
   (written at the pitch they start from), slides into a note become scoop/plop. Short
   notes leading into a held note become grace notes (also quick ornaments inside one
   step, like 3 frames then 5 on an 8-frame step); fast arpeggios become chords; fast
   two-note warbles become one note with a trill mark.
   Loudness becomes dynamics (pp to ff), smoothed so echoes and loud-soft accents don't add markings (a new level has to last a while).
4. **Meter.** Music repeats in whole bars, so the converter checks how often notes come
   back 2, 3, 4, 5, 6 and 7 beats later (and at multiples of those). The bar length the
   music repeats at best is the time signature: 4/4 by default, 3/4 or 5/4 or 7/4 only
   when that length is clearly stronger. Bar lines are then placed for that meter.
   One meter per song; mid-song changes aren't detected.
5. **Write.** MusicXML 4.0 with one part per channel, key signature from key finding,
   accidentals spelled from the key and the line (F# not Gb as G minor's leading tone,
   C# rising to D, Ab falling to G), each part in whichever clef needs fewer ledger lines,
   drum staves for noise and DPCM. The quantized MIDI has the real tempo, no bends.
6. **Repeats.** A looping song is written once: the intro, then the loop between repeat
   signs (the forward sign moves to the next bar line, which is fine since the music
   repeats from there). If the loop isn't a whole number of bars (the song has an odd bar
   somewhere), the last bar is written short with its own time signature, e.g. 7/8.
   A loop shorter than a bar is written once with "Loops back to bar N". A song that ends
   gets a final bar line.

The summary line shows the tempo, grid and fit. If the fit is poor (the song changes tempo,
or the driver's timing wobbles), or the bars are shifted, override the guesses:

- `--grid F` forces the step to F frames (e.g. `--grid 6.5`).
- `--units-per-beat N` sets how many steps make a quarter note (4 = steps are sixteenths).
- `--beats N` sets beats per bar, or `--meter 6/8` (also 9/8, 12/8, or any N/4) sets the whole time signature.
- `--bar-offset N` moves the bar lines by N steps.
- `--detail readable|balanced|detailed` sets how many marks the score gets.
- `--arpeggios chord|last` writes fast arpeggios as chords, or just the note they land on.
- `--staff single` keeps every part on one staff (by default very wide parts get two).
- `--no-triplets` writes every beat on the straight grid.
- `--no-swing` writes swung notes where they fall instead of even notes marked Swing.
- `--no-slips` keeps one fixed grid step even when the driver now and then adds a frame.

Things that still need a human: rhythms that mix even and late notes (Maniac Mansion
song 4 is written as triplets, which is exact but busy), tempo drifts that are neither a steady step nor whole-frame slips, and mid-song meter changes.

## Test files

`test-files/` holds NSF rips used by the smoke tests. They are game music, so think about
whether you want them in a public repository. The tests skip any that are missing.
