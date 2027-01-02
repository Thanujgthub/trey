using System.Security.Cryptography;
using System.Text;
using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

public class NextReleaseCoreTests
{
    [Fact]
    public async Task AKeptPhotoIsMarkedAndNeverAProgram()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Bytes(1000);
        rig.Phone.Files["m-1"] = data;
        var kept = await engine.KeepAsync(new Shot("m-1", "photo.jpg.exe", "image/jpeg", data.Length, DateTimeOffset.Now, 1, 1, default, []));
        Assert.Equal("photo.jpg.exe.jpg", Path.GetFileName(kept));
        Assert.Contains("ZoneId=3", File.ReadAllText(kept + ":Zone.Identifier"));
    }

    [Fact]
    public async Task APhotoLoadedBeforeTheMarkIsMarkedWhenKept()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        var data = Bytes(1000);
        rig.Phone.Files["m-1"] = data;
        var shot = new Shot("m-1", "photo.jpg", "image/jpeg", data.Length, DateTimeOffset.Now, 1, 1, default, []);
        var cached = await engine.FetchAsync(shot);
        File.Delete(cached + ":Zone.Identifier");
        Assert.False(File.Exists(cached + ":Zone.Identifier"));
        var taken = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(cached, taken);

        var kept = await engine.KeepAsync(shot);
        Assert.Contains("ZoneId=3", File.ReadAllText(kept + ":Zone.Identifier"));
        Assert.Equal(taken, File.GetLastWriteTimeUtc(kept));
    }

    [Fact]
    public async Task TextThatIsTooLongIsNotTaken()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        Assert.True(engine.SendText("short"));
        Assert.False(engine.SendText(new string('x', (1 << 20) + 1)));
        Assert.False(engine.SendText(""));
    }

    [Theory]
    [InlineData("IMG_1.jpg", "image/jpeg", "IMG_1.jpg")]
    [InlineData("IMG_1.HEIC", "image/heic", "IMG_1.HEIC")]
    [InlineData("VID_1.mp4", "video/mp4", "VID_1.mp4")]
    [InlineData("raw.dng", "image/x-adobe-dng", "raw.dng")]
    [InlineData("a.jfif", "image/jpeg", "a.jfif")]
    [InlineData("a.ARW", "image/x-sony-arw", "a.ARW")]
    [InlineData("a.cr2", "image/x-canon-cr2", "a.cr2")]
    [InlineData("a.cr3", "image/x-canon-cr3", "a.cr3")]
    [InlineData("a.nef", "image/x-nikon-nef", "a.nef")]
    [InlineData("a.raf", "image/x-fuji-raf", "a.raf")]
    [InlineData("a.orf", "image/x-olympus-orf", "a.orf")]
    [InlineData("a.rw2", "image/x-panasonic-rw2", "a.rw2")]
    [InlineData("a.mpg", "video/mpeg", "a.mpg")]
    [InlineData("a.mpeg", "video/mpeg", "a.mpeg")]
    [InlineData("a.3g2", "video/3gpp2", "a.3g2")]
    [InlineData("a.mts", "video/mp2t", "a.mts")]
    [InlineData("a.m2ts", "video/mp2t", "a.m2ts")]
    [InlineData("a.wmv", "video/x-ms-wmv", "a.wmv")]
    [InlineData("photo.jpg.exe", "image/jpeg", "photo.jpg.exe.jpg")]
    [InlineData("clip.bat", "video/quicktime", "clip.bat.mov")]
    [InlineData("noext", "image/png", "noext.png")]
    [InlineData("odd.scr", "image/unheard-of", "odd.scr.jpg")]
    public void OnlyAPhotoOrVideoEnding(string name, string mime, string expected) =>
        Assert.Equal(expected, Names.MediaName(name, mime));

    static string Folder() => Path.Combine(AppContext.BaseDirectory, "t", Guid.NewGuid().ToString("N")[..12]);

    static string PinIn(string folder)
    {
        using var identity = Identity.LoadOrCreate(folder);
        return identity.Pin;
    }

    static string KeyIn(string folder) => File.ReadAllText(Path.Combine(folder, "identity.key"));

    static void Clean(params string[] folders)
    {
        foreach (var folder in folders.Where(Directory.Exists))
        {
            Identity.Delete(folder);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void AMovedFolderKeepsItsKey()
    {
        string from = Folder(), to = Folder();
        try
        {
            Directory.CreateDirectory(from);
            var pin = PinIn(from);
            Directory.Move(from, to);
            Assert.Equal(pin, PinIn(to));
        }
        finally { Clean(from, to); }
    }

    /// <summary>As 1.5.0 named it.</summary>
    static string OldName(string folder) =>
        "Trey " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(folder).ToLowerInvariant())))[..12];

    /// <summary>An identity the old way: the key under the old name, and no file naming it. Returns its pin.</summary>
    static string MakeOld(string folder)
    {
        Directory.CreateDirectory(folder);
        using var key = CngKey.Create(CngAlgorithm.ECDsaP256, OldName(folder));
        using var signer = new ECDsaCng(key);
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=Trey", signer, HashAlgorithmName.SHA256);
        using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        File.WriteAllBytes(Path.Combine(folder, "identity.cer"), made.RawData);
        return Identity.PinOf(made);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \n")]
    public void AnEmptyKeyFileIsAsGoodAsNone(string text)
    {
        var folder = Folder();
        try
        {
            var pin = MakeOld(folder);
            File.WriteAllText(Path.Combine(folder, "identity.key"), text);
            Assert.Equal(pin, PinIn(folder));
            Assert.Equal(OldName(folder), KeyIn(folder));
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void AnOldKeyIsUsedEvenIfItsNameCannotBeWritten()
    {
        var folder = Folder();
        try
        {
            var pin = MakeOld(folder);
            // A folder in the way of the file it writes first.
            Directory.CreateDirectory(Path.Combine(folder, "identity.key.tmp"));
            Assert.Equal(pin, PinIn(folder));
            Assert.False(File.Exists(Path.Combine(folder, "identity.key")));
        }
        finally { Clean(folder); }
    }

    [Fact]
    public async Task AKeyFileLockedForAMomentIsWaitedFor()
    {
        var folder = Folder();
        try
        {
            Directory.CreateDirectory(folder);
            var pin = PinIn(folder);
            Task<string> again;
            using (new FileStream(Path.Combine(folder, "identity.key"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                again = Task.Run(() => PinIn(folder));
                await Task.Delay(300);
                Assert.False(again.IsCompleted);
            }
            Assert.Equal(pin, await again);
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void AKeyFileThatStaysLockedNeverMakesANewKey()
    {
        var folder = Folder();
        try
        {
            Directory.CreateDirectory(folder);
            var pin = PinIn(folder);
            using (new FileStream(Path.Combine(folder, "identity.key"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert.Throws<IOException>(() => PinIn(folder));
            Assert.Equal(pin, PinIn(folder));
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void AKeyNamedAfterTheFolderIsKept()
    {
        string from = Folder(), to = Folder();
        var name = OldName(from);
        try
        {
            var pin = MakeOld(from);
            Assert.Equal(pin, PinIn(from));
            Assert.Equal(name, KeyIn(from));
            Directory.Move(from, to);
            Assert.Equal(pin, PinIn(to));
        }
        finally
        {
            Clean(from, to);
            if (CngKey.Exists(name)) CngKey.Open(name).Delete();
        }
    }

    [Fact]
    public void ACopiedFolderNeverTakesTheOtherOnesKey()
    {
        string one = Folder(), two = Folder();
        try
        {
            Directory.CreateDirectory(one);
            Directory.CreateDirectory(two);
            var pin = PinIn(one);
            var key = KeyIn(one);
            foreach (var file in Directory.GetFiles(one)) File.Copy(file, Path.Combine(two, Path.GetFileName(file)));
            File.Delete(Path.Combine(two, "identity.cer"));

            Assert.NotEqual(pin, PinIn(two));
            var other = KeyIn(two);
            Assert.NotEqual(key, other);
            Assert.Equal(pin, PinIn(one));

            Identity.Delete(two);
            Assert.False(CngKey.Exists(other));
            Assert.True(CngKey.Exists(key));
            Identity.Delete(one);
            Assert.False(CngKey.Exists(key));
            Assert.False(File.Exists(Path.Combine(one, "identity.key")));
        }
        finally { Clean(one, two); }
    }
}
