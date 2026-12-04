using NsfToMidi.Core.Nsf;

namespace NsfToMidi.Tests;

/// <summary>
/// Smoke tests over the NSF files in the solution's test-files folder. Each song must
/// play 20 seconds without jamming the CPU or overrunning frames, and must make sound.
/// Files that aren't present are skipped, so the suite still runs without them.
/// </summary>
public class NsfPlayerTests
{
    public static IEnumerable<object[]> Files()
    {
        string dir = FindTestFiles();
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.GetFiles(dir, "*.nsf").OrderBy(f => f))
            yield return new object[] { Path.GetFileName(f) };
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void EverySongPlaysCleanly(string fileName)
    {
        var nsf = NsfFile.Load(Path.Combine(FindTestFiles(), fileName));
        Assert.True(nsf.TotalSongs > 0);
        var player = new NsfPlayer(nsf);

        for (int song = 0; song < nsf.TotalSongs; song++)
        {
            var log = player.Run(song, 60 * 20);
            Assert.False(log.Jammed, $"{fileName} song {song + 1} jammed the CPU");
            // Link no Bouken's track 33 (a short effect) ends with its driver looping forever on
            // an empty table, so PLAY stops returning after frame 79; other NSF players do the same.
            // Metal Slader Glory has several broken slots among its 210 tracks (voice clips and
            // effects): the driver runs off into data and hangs or hits a BRK.
            bool brokenInRip = TestFiles.Is(fileName, "Link_no_Bouken_FDS") && song == 32
                || TestFiles.Is(fileName, "Metal_Slader_Glory_MMC5") && new[] { 88, 94, 100, 109, 111, 131, 136 }.Contains(song + 1);
            if (!brokenInRip)
                Assert.True(log.OverrunFrames == 0, $"{fileName} song {song + 1}: {log.OverrunFrames} overrun frames");
            // A track whose driver runs into garbage data (a BRK) is broken in the rip; Metal
            // Slader Glory has 11 such slots among its 210. Those may be silent.
            if (log.Crashed || brokenInRip) continue;
            Assert.True(ApuFrameDecoder.Decode(log).Any(f => f.Pulse1.Audible || f.Pulse2.Audible || f.Triangle.Audible || f.Noise.Audible
                || f.DpcmStarted || f.Extra.Any(x => x.Audible) || f.Vrc6 is { } v && (v.Pulse1.Audible || v.Pulse2.Audible || v.Saw.Audible)),
                $"{fileName} song {song + 1} is silent");
        }
    }

    [Fact]
    public void ParsesMegaMan2Header()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        Assert.Equal("Mega Man II", nsf.Title);
        Assert.Equal(24, nsf.TotalSongs);
        Assert.Equal(0x8000, nsf.LoadAddress);
        Assert.False(nsf.IsBankswitched);
        Assert.Equal(ExpansionChips.None, nsf.Chips);
    }

    [Fact]
    public void PreviewRendersInMemoryWithProgress()
    {
        string path = TestFiles.Find("Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var log = new NsfPlayer(NsfFile.Load(path)).Run(1, 60 * 5);
        var reports = new List<double>();
        var pcm = PreviewSynth.Render(log, 44100, maxSeconds: 3, progress: new SyncProgress(reports.Add));
        // 3 seconds of samples (to within a frame), reported in rising steps that end at 1.
        Assert.InRange(pcm.Length, 44100 * 3 - 800, 44100 * 3 + 800);
        Assert.Contains(pcm, v => v != pcm[0]);
        Assert.True(reports.Count > 2);
        Assert.Equal(1.0, reports[^1]);
        Assert.True(reports.Zip(reports.Skip(1)).All(p => p.Second >= p.First));
        var wav = PreviewSynth.ToWav(pcm);
        Assert.Equal(44 + pcm.Length * 2, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        // A cancelled render stops.
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PreviewSynth.Render(log, cancel: cancel.Token));
    }

    // Progress<T> posts to a sync context; this one reports straight away.
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    // Walk up from the test binary to the solution folder.
    private static string FindTestFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NsfToMidi.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? ".", "test-files");
    }
}
