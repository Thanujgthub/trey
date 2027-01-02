using static Trey.Core.Tests.Rig;

namespace Trey.Core.Tests;

public class NextReleaseCoreTests
{
    [Fact]
    public async Task TextThatIsTooLongIsNotTaken()
    {
        await using var rig = new Rig();
        var engine = await rig.Connected();
        Assert.True(engine.SendText("short"));
        Assert.False(engine.SendText(new string('x', (1 << 20) + 1)));
        Assert.False(engine.SendText(""));
    }
}
