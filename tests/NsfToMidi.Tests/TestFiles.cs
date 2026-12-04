namespace NsfToMidi.Tests;

/// <summary>
/// Finds test NSFs in the solution's test-files folder. Names are matched loosely (letters
/// and digits only, ignoring case), so "Metroid_FDS.nsf" also finds "Metroid (FDS).nsf"
/// and "Legacy_of_the_Wizard.nsf" finds "Legacy of the Wizard - Dragon Slayer 4.nsf".
/// Returns a path that doesn't exist when there's no match, so tests can skip.
/// </summary>
internal static class TestFiles
{
    public static string Folder
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "NsfToMidi.sln"))) d = d.Parent;
            return Path.Combine(d?.FullName ?? ".", "test-files");
        }
    }

    public static string Key(string name) =>
        new string(Path.GetFileNameWithoutExtension(name).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    public static string Find(string name)
    {
        string exact = Path.Combine(Folder, name);
        if (File.Exists(exact) || !Directory.Exists(Folder)) return exact;
        string key = Key(name);
        var files = Directory.GetFiles(Folder, "*.nsf");
        return files.FirstOrDefault(f => Key(f) == key)
            ?? files.FirstOrDefault(f => Key(f).StartsWith(key))
            ?? exact;
    }

    /// <summary>True when <paramref name="file"/> is the rip named <paramref name="name"/>, however it is spelled.</summary>
    public static bool Is(string file, string name) => Key(file).StartsWith(Key(name));
}
