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
            Assert.Equal(0, log.OverrunFrames);
            Assert.Contains(ApuFrameDecoder.Decode(log), f => f.Pulse1.Audible || f.Pulse2.Audible || f.Triangle.Audible || f.Noise.Audible);
        }
    }

    [Fact]
    public void ParsesMegaMan2Header()
    {
        string path = Path.Combine(FindTestFiles(), "Mega_Man_2.nsf");
        if (!File.Exists(path)) return;
        var nsf = NsfFile.Load(path);
        Assert.Equal("Mega Man II", nsf.Title);
        Assert.Equal(24, nsf.TotalSongs);
        Assert.Equal(0x8000, nsf.LoadAddress);
        Assert.False(nsf.IsBankswitched);
        Assert.Equal(ExpansionChips.None, nsf.Chips);
    }

    // Walk up from the test binary to the solution folder.
    private static string FindTestFiles()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NsfToMidi.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? ".", "test-files");
    }
}
