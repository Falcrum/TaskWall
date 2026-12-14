using TaskWall;
using Xunit;

namespace TaskWall.Tests;

public class StartLogicTests
{
    const long Main = 0x10001, Second = 0x20002;

    [Fact]
    public void ClosedLongAgoOpensHere() => Assert.Equal(StartClick.Open, StartLogic.Click(false, 10_000, Main, Second));

    [Fact]
    public void NeverSeenOpens() => Assert.Equal(StartClick.Open, StartLogic.Click(false, double.MaxValue, 0, Main));

    [Fact]
    public void OpenOnThisMonitorCloses() => Assert.Equal(StartClick.Close, StartLogic.Click(true, 10_000, Second, Second));

    [Fact]
    public void JustClosedHereByThisClickStaysShut() => Assert.Equal(StartClick.None, StartLogic.Click(false, 120, Second, Second));

    [Fact]
    public void JustClosedOnAnotherMonitorOpensHere() => Assert.Equal(StartClick.Open, StartLogic.Click(false, 120, Main, Second));

    [Fact]
    public void OpenOnAnotherMonitorComesHere() => Assert.Equal(StartClick.Open, StartLogic.Click(true, 10_000, Main, Second));

    [Fact]
    public void UnknownMonitorActsAsBefore()
    {
        // where Start stands is not known (0): the old toggle – close it, leave it shut right after
        Assert.Equal(StartClick.Close, StartLogic.Click(true, 10_000, 0, Second));
        Assert.Equal(StartClick.None, StartLogic.Click(false, 120, 0, Second));
        Assert.Equal(StartClick.None, StartLogic.Click(false, 120, Main, 0));
    }

    [Fact]
    public void WindowEndsAtTheLimit() => Assert.Equal(StartClick.Open, StartLogic.Click(false, StartLogic.ClosedByClickMs, Second, Second));
}
