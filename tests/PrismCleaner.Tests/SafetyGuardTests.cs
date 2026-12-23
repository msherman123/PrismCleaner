using PrismCleaner.Core.Safety;
using static PrismCleaner.Core.Safety.RemovalPurpose;

namespace PrismCleaner.Tests;

public class SafetyGuardTests
{
    static readonly SafetyGuard Guard = new(FakePc.Paths(@"C:\"));
    const string Me = @"C:\Users\me", Local = Me + @"\AppData\Local", Roaming = Me + @"\AppData\Roaming";
    static SafetyVerdict Check(string path, string root, RemovalPurpose p = TempOrCache, RemovalMode m = RemovalMode.Permanent) => Guard.CheckPath(path, root, p, m);

    [Theory]
    [InlineData(Local + @"\Temp\a.tmp", Local + @"\Temp")]
    [InlineData(Local + @"\Temp\x\deep\b.dll", Local + @"\Temp")]
    [InlineData(@"C:\Windows\Temp\a.log", @"C:\Windows\Temp")]
    [InlineData(@"C:\Windows\MEMORY.DMP", @"C:\Windows")]
    [InlineData(@"C:\Windows\SoftwareDistribution\Download\ab\u.cab", @"C:\Windows\SoftwareDistribution\Download")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\WER\ReportArchive\r\Report.wer", @"C:\ProgramData\Microsoft\Windows\WER\ReportArchive")]
    [InlineData(Local + @"\Google\Chrome\User Data\Default\Cache\Cache_Data\data_1", Local + @"\Google\Chrome\User Data\Default\Cache")]
    [InlineData(Me + @"\.nuget\packages\x\1.0\x.dll", Me + @"\.nuget\packages")]
    public void Allows_known_junk(string path, string root) => Assert.Equal("", Check(path, root).Reason);

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Windows\Temporary\a.txt")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\Windows\WinSxS\a.dll")]
    [InlineData(@"C:\Windows\Installer\1a2b.msi")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Program Files (x86)\App\cache\x")]
    [InlineData(@"C:\ProgramData\Package Cache\x.msi")]
    [InlineData(@"C:\Users")]
    [InlineData(Me)]
    [InlineData(Me + @"\AppData")]
    [InlineData(Local)]
    [InlineData(Local + @"\Temp")]
    [InlineData(Roaming)]
    [InlineData(Me + @"\Documents")]
    [InlineData(Me + @"\Documents\Cache\report.docx")]
    [InlineData(Me + @"\OneDrive\a.tmp")]
    [InlineData(Me + @"\file.tmp")]
    [InlineData(@"C:\Users\other\AppData\Local\Temp\a.tmp")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"C:\$Recycle.Bin\S-1\$R1.txt")]
    [InlineData(Roaming + @"\Microsoft\Protect\key")]
    [InlineData(Roaming + @"\Microsoft\Credentials\abc")]
    [InlineData(Local + @"\Microsoft\Vault\abc")]
    [InlineData(Local + @"\PrismCleaner\prism.db")]
    [InlineData(Local + @"\Google\Chrome\User Data\Default\Login Data")]
    [InlineData(Local + @"\Google\Chrome\User Data\Default\Network\Cookies")]
    [InlineData(Local + @"\Google\Chrome\User Data\Default\Local Storage\leveldb\1.log")]
    [InlineData(Roaming + @"\Mozilla\Firefox\Profiles\x\key4.db")]
    [InlineData(Roaming + @"\Mozilla\Firefox\Profiles\x\logins.json")]
    [InlineData(Local + @"\Temp\passwords.kdbx")]
    [InlineData(Local + @"\Temp\repo\.git\config")]
    [InlineData(Me + @"\.ssh\id_ed25519")]
    public void Refuses_protected_places_even_when_the_scanned_folder_is_the_whole_drive(string path)
    {
        foreach (var purpose in new[] { TempOrCache, UnfinishedDownload, BuildOutput })
            Assert.False(Check(path, Path.GetPathRoot(path)!, purpose).Allowed, $"{purpose}: {path}");
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll")]
    [InlineData(@"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\ProgramData\App\x")]
    [InlineData(Local + @"\App\data.bin")]
    [InlineData(Roaming + @"\App\settings.json")]
    [InlineData(Me + @"\Documents")]
    [InlineData(Me)]
    [InlineData(@"C:\Users\other\Documents\a.txt")]
    [InlineData(@"C:\hiberfil.sys")]
    [InlineData(@"D:\")]
    [InlineData(Me + @"\Documents\passwords.kdbx")]
    public void Even_a_file_you_picked_yourself_is_refused_if_windows_or_an_app_needs_it(string path)
    {
        Assert.False(Check(path, Path.GetPathRoot(path)!, UserFile, RemovalMode.RecycleBin).Allowed);
        Assert.False(Check(path, Path.GetPathRoot(path)!, UserFileForGood, RemovalMode.Permanent).Allowed);
    }

    [Fact]
    public void Leftovers_are_whole_app_folders_and_only_go_to_the_recycle_bin()
    {
        Assert.True(Check(Roaming + @"\OldApp", Roaming, Leftover, RemovalMode.RecycleBin).Allowed);
        Assert.True(Check(@"C:\Program Files\OldApp", @"C:\Program Files", Leftover, RemovalMode.RecycleBin).Allowed);
        Assert.False(Check(Roaming + @"\OldApp", Roaming, Leftover, RemovalMode.Permanent).Allowed);
        foreach (var p in new[] { Roaming + @"\Microsoft", Local + @"\Packages", @"C:\Program Files\Common Files", @"C:\Windows\OldApp", @"C:\Program Files", Roaming + @"\OldApp\inner", Me + @"\Documents\OldApp", Local + @"\PrismCleaner", Local + @"\Temp" })
            Assert.False(Check(p, @"C:\", Leftover, RemovalMode.RecycleBin).Allowed, p);
    }

    [Fact]
    public void Test_mode_can_never_reach_outside_its_folder()
    {
        var g = new SafetyGuard(FakePc.Paths(@"C:\Fake") with { OnlyInside = @"C:\Fake" });
        foreach (var p in Enum.GetValues<RemovalPurpose>()) foreach (var m in Enum.GetValues<RemovalMode>()) Assert.False(g.CheckPath(@"D:\Photos\a.jpg", @"D:\", p, m).Allowed);
        Assert.True(g.CheckPath(@"C:\Fake\Users\me\Documents\a.jpg", @"C:\", UserFile, RemovalMode.RecycleBin).Allowed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a.tmp")]
    [InlineData(@"\Windows\Temp\a")]
    [InlineData(@"\\server\share\a.tmp")]
    [InlineData(@"\\?\C:\Windows\Temp\a")]
    [InlineData(@"\\.\C:\Windows\Temp\a")]
    [InlineData(@"C:/Windows/Temp/a")]
    [InlineData(@"C:\Windows\Temp\..\System32\a.dll")]
    [InlineData(@"C:\Windows\Temp\.\a")]
    [InlineData(@"C:\Windows\Temp\\a")]
    [InlineData(@"C:\Windows\Temp\a.")]
    [InlineData(@"C:\Windows\Temp\a ")]
    [InlineData(@"C:\Windows\Temp\*")]
    [InlineData(@"C:\Windows\Temp\a.txt:stream")]
    [InlineData(@"C:\Windows\Temp\a\")]
    public void Refuses_paths_that_are_not_plain(string path) => Assert.False(Check(path, @"C:\Windows\Temp").Allowed);

    [Fact]
    public void Refuses_anything_outside_the_scanned_folder()
    {
        Assert.False(Check(Local + @"\Temp\a.tmp", Local + @"\D3DSCache").Allowed);
        Assert.False(Check(Local + @"\D3DSCache2\a.tmp", Local + @"\D3DSCache").Allowed);
        Assert.False(Check(Local + @"\D3DSCache", Local + @"\D3DSCache").Allowed);
    }

    [Fact]
    public void Your_own_files_can_only_go_to_the_recycle_bin()
    {
        const string f = Me + @"\Documents\old.zip";
        Assert.True(Check(f, Me + @"\Documents", UserFile, RemovalMode.RecycleBin).Allowed);
        Assert.False(Check(f, Me + @"\Documents", UserFile, RemovalMode.Permanent).Allowed);
        Assert.False(Check(Me + @"\Documents", Me + @"\Documents", UserFile, RemovalMode.RecycleBin).Allowed);
        Assert.False(Check(@"C:\Program Files\App\big.dat", @"C:\Program Files", UserFile, RemovalMode.RecycleBin).Allowed);
    }

    [Fact]
    public void Unfinished_downloads_must_be_in_downloads_and_have_the_right_ending()
    {
        const string d = Me + @"\Downloads";
        Assert.True(Check(d + @"\movie.mp4.crdownload", d, UnfinishedDownload).Allowed);
        Assert.False(Check(d + @"\movie.mp4", d, UnfinishedDownload).Allowed);
        Assert.False(Check(Me + @"\Documents\x.part", Me + @"\Documents", UnfinishedDownload).Allowed);
        Assert.False(Check(d + @"\a.tmp", d).Allowed);
    }

    [Fact]
    public void Build_output_must_come_from_a_build_folder_outside_app_data()
    {
        Assert.True(Check(@"D:\Code\App\target", @"D:\Code\App\target", BuildOutput).Allowed);
        Assert.True(Check(@"D:\Code\App\target\debug\a.exe", @"D:\Code\App\target", BuildOutput).Allowed);
        Assert.True(Check(Me + @"\Documents\App\node_modules\x.js", Me + @"\Documents\App\node_modules", BuildOutput).Allowed);
        Assert.False(Check(@"D:\Code\App\src\main.rs", @"D:\Code\App\src", BuildOutput).Allowed);
        Assert.False(Check(Local + @"\Programs\Chat\node_modules\x.js", Local + @"\Programs\Chat\node_modules", BuildOutput).Allowed);
    }

    [Fact]
    public void A_link_inside_the_path_is_refused_at_the_moment_of_removal()
    {
        using var pc = new FakePc();
        var real = pc.File(@"Users\me\Documents\family.jpg");
        pc.Junction(@"Users\me\AppData\Local\Temp\link", Path.GetDirectoryName(real)!);
        var guard = new SafetyGuard(pc.Known);
        var through = Path.Combine(pc.Known.Temp, "link", "family.jpg");
        Assert.True(File.Exists(through));
        Assert.False(guard.CheckNow(through, pc.Known.Temp, TempOrCache, RemovalMode.Permanent).Allowed);
        Assert.False(guard.CheckNow(Path.Combine(pc.Known.Temp, "link"), pc.Known.Temp, TempOrCache, RemovalMode.Permanent).Allowed);
        var plain = pc.File(@"Users\me\AppData\Local\Temp\plain.tmp");
        Assert.Equal("", guard.CheckNow(plain, pc.Known.Temp, TempOrCache, RemovalMode.Permanent).Reason);
        Assert.False(guard.CheckNow(plain + "x", pc.Known.Temp, TempOrCache, RemovalMode.Permanent).Allowed);
    }

    [Theory]
    [InlineData(0x400000, true)] [InlineData(0x40000, true)] [InlineData(0x1000, true)] [InlineData(0x20, false)] [InlineData(0x80020, false)]
    public void Knows_a_cloud_only_file(int attributes, bool cloud) => Assert.Equal(cloud, SafetyGuard.IsCloudOnly((FileAttributes)attributes));

    [Fact]
    public void The_real_folders_on_this_pc_are_protected()
    {
        var k = KnownPaths.FromSystem(); var g = new SafetyGuard(k);
        foreach (var p in new[] { k.Windows, k.Profile, k.Local, k.Roaming, k.Temp, k.ProgramData, k.UsersRoot, k.OwnData }.Concat(k.ProgramFiles).Concat(k.UserFolders).Concat(k.CloudRoots))
            foreach (var purpose in Enum.GetValues<RemovalPurpose>())
                foreach (var mode in Enum.GetValues<RemovalMode>())
                    Assert.False(g.CheckPath(p, Path.GetPathRoot(p)!, purpose, mode).Allowed, p);
    }
}
