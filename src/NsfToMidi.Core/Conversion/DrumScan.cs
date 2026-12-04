using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Core.Conversion;

/// <summary>What one pitched channel still plays that sounds like drums.</summary>
/// <param name="Dives">Short notes that dive in pitch like a kick or tom but stayed notes (on a pulse, only those on a drum hit).</param>
/// <param name="Clicks">Triangle notes of two or three frames on a noise or DPCM hit (a snare's body) that stayed notes.</param>
/// <param name="Times">When each one starts, in seconds.</param>
/// <param name="Notes">How many notes the channel has in all.</param>
public sealed record DrumLeftover(string Channel, int Dives, int Clicks, List<double> Times, int Notes)
{
    public int Count => Dives + Clicks;

    /// <summary>Enough of them, and a big enough share of the channel, to be worth a look.</summary>
    public bool Flagged => Count >= DrumScan.MinLeftovers && Count >= Notes * DrumScan.MinShare;
}

/// <summary>
/// After <see cref="TonalDrums.Separate"/>, looks for what it left behind: triangle or pulse notes
/// that still sound like drums. Each one was kept as music by a rule in TonalDrums (too few of
/// them for a pattern, part of a longer note, a pulse fall that sounds like a slide, and so on),
/// so a song with many of them is one where those rules may need another look.
/// </summary>
public static class DrumScan
{
    /// <summary>Fewest leftovers in a channel to flag it.</summary>
    public const int MinLeftovers = 6;
    /// <summary>Share of a pitch's short triangle notes that must be on drum hits to count as leftover clicks.</summary>
    public const double ClickShare = 0.6;
    /// <summary>Smallest share of the channel's notes that must be leftovers to flag it.</summary>
    public const double MinShare = 0.03;

    /// <summary>Check every triangle and pulse channel of a song whose tonal drums were already separated.</summary>
    public static List<DrumLeftover> Find(SongNotes song)
    {
        double rate = song.FrameRate;
        var hitTimes = song.Drums.SelectMany(d => d.Hits).Select(h => h.Start).OrderBy(t => t).ToArray();
        var result = new List<DrumLeftover>();
        foreach (var ch in song.Tonal)
        {
            bool triangle = ch.Name == "Triangle";
            if (!triangle && !ch.Name.StartsWith("Pulse")) continue;
            if (ch.Notes.Count == 0) continue;

            var segs = ch.Notes.SelectMany(TonalDrums.Segments).ToList();
            var blips = TonalDrums.FindBlips(segs, rate);
            // On a pulse, a fall that sounds like music (a slide, an echo into the next note) is
            // music, and so is one away from the drums: many leads start each note with a quick
            // drop in pitch. A pulse dive counts only when it lands with a noise or DPCM hit, and
            // not when it's a held note falling off at its end.
            if (!triangle) blips.RemoveAll(b => !TonalDrums.IsDive(b, rate) || !TonalDrums.NearHit(hitTimes, b[0].Start, 2.5 / rate)
                                                || TonalDrums.FallOff(b, ch.Notes, rate));
            var times = blips.Select(b => b[0].Start).ToList();

            // Clicks are counted by pitch, as TonalDrums judges them: at one pitch, most of them on
            // drum hits. Short notes that only now and then meet a hit are a fast arpeggio or run.
            int clicks = 0;
            if (triangle)
            {
                var inBlips = blips.SelectMany(b => b).Select(x => x.Note).ToHashSet();
                foreach (var g in ch.Notes.Where(n => !inBlips.Contains(n) && (n.End - n.Start) * rate <= TonalDrums.ClickFrames)
                                          .GroupBy(n => n.Key))
                {
                    var on = g.Where(n => TonalDrums.NearHit(hitTimes, n.Start, 1.5 / rate)).ToList();
                    if (on.Count < g.Count() * ClickShare) continue;
                    clicks += on.Count;
                    times.AddRange(on.Select(n => n.Start));
                }
            }
            times.Sort();
            result.Add(new DrumLeftover(ch.Name, blips.Count, clicks, times, ch.Notes.Count));
        }
        return result;
    }

    /// <summary>
    /// Play a song and check it: the intro and one pass of the loop (or up to where it ends;
    /// <paramref name="fallbackSeconds"/> when neither is found).
    /// </summary>
    public static (List<DrumLeftover> Channels, LoopInfo Loop) Scan(NsfFile nsf, int song, bool pal = false, double fallbackSeconds = 120)
    {
        var log = new NsfPlayer(nsf).Run(song, SongExporter.FramesFor(nsf, ExportSettings.SearchSeconds, pal), pal);
        var loop = LoopFinder.Find(log);
        var notes = new MidiConverter(new ConversionOptions { TonalDrums = true }).ExtractNotes(log)
            .Trim(SongExporter.PlayEnd(loop, 1, fallbackSeconds));
        return (Find(notes), loop);
    }
}
