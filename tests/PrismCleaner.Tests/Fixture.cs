using System.Diagnostics;
using PrismCleaner.Core.Safety;

namespace PrismCleaner.Tests;

/// <summary>A throwaway folder tree that looks like a small PC. Everything the tests touch is inside it.</summary>
public sealed class FakePc : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("prism-test-").FullName;
    public KnownPaths Known { get; }
    public static readonly DateTime Now = DateTime.UtcNow;

    public FakePc()
    {
        Root = LongPath.Expand(Root);
        string P(string p) => Path.Combine(Root, p);
        Known = Paths(Root) with { OnlyInside = Root };
        foreach (var d in new[] { Known.Windows, Known.Local, Known.LocalLow, Known.Roaming, Known.Temp, Known.Downloads, P(@"Users\me\Documents"), P(@"Program Files"), P("ProgramData") }) Directory.CreateDirectory(d);
    }

    public static KnownPaths Paths(string r)
    {
        string P(string p) => Path.Combine(r, p);
        return new()
        {
            Windows = P("Windows"), ProgramFiles = [P("Program Files"), P("Program Files (x86)")], ProgramData = P("ProgramData"), UsersRoot = P("Users"), Profile = P(@"Users\me"),
            Local = P(@"Users\me\AppData\Local"), LocalLow = P(@"Users\me\AppData\LocalLow"), Roaming = P(@"Users\me\AppData\Roaming"), Temp = P(@"Users\me\AppData\Local\Temp"),
            Downloads = P(@"Users\me\Downloads"), UserFolders = [P(@"Users\me\Desktop"), P(@"Users\me\Documents"), P(@"Users\me\Downloads"), P(@"Users\me\Pictures")],
            CloudRoots = [P(@"Users\me\OneDrive")], OwnData = P(@"Users\me\AppData\Local\PrismCleaner"),
        };
    }

    public string File(string relative, int bytes = 100, double ageHours = 1000)
    {
        var p = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        System.IO.File.WriteAllBytes(p, new byte[bytes]);
        System.IO.File.SetCreationTimeUtc(p, Now.AddHours(-ageHours)); System.IO.File.SetLastWriteTimeUtc(p, Now.AddHours(-ageHours));
        return p;
    }

    public void Junction(string relative, string target)
    {
        var link = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    public void Dispose()
    {
        // Remove links first so that clearing up never reaches what they point to
        foreach (var d in Directory.GetDirectories(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
            if (Directory.Exists(d) && new DirectoryInfo(d).LinkTarget is not null) Directory.Delete(d);
        Directory.Delete(Root, true);
    }
}
