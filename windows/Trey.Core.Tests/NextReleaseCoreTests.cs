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
}
