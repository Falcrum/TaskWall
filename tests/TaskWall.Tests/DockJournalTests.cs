using System;
using System.Linq;
using TaskWall;
using Xunit;

namespace TaskWall.Tests;

public class RingBufferTests
{
    [Fact]
    public void KeepsTheLastOnesOldestFirst()
    {
        var r = new RingBuffer<int>(3);
        Assert.Empty(r.Items());
        r.Add(1);
        r.Add(2);
        Assert.Equal(new[] { 1, 2 }, r.Items());
        r.Add(3);
        r.Add(4);
        r.Add(5);
        Assert.Equal(new[] { 3, 4, 5 }, r.Items());
        Assert.Equal(3, r.Count);
        Assert.Equal(5, r.Total);
        r.Clear();
        Assert.Empty(r.Items());
    }

    [Fact]
    public void SixtyOfMany()
    {
        var r = new RingBuffer<int>(60);
        for (int i = 0; i < 1000; i++) r.Add(i);
        Assert.Equal(Enumerable.Range(940, 60), r.Items());
    }
}

public class DockGestureTests
{
    [Fact]
    public void AQuickClickWhileGlidingIsNoDrag()
    {
        Assert.False(DockGesture.StartsDrag(10, 60));   // a few pixels at once: still the click
        Assert.False(DockGesture.StartsDrag(-20, 100));
        Assert.True(DockGesture.StartsDrag(10, 300));   // held a moment, then moved: a drag
        Assert.True(DockGesture.StartsDrag(30, 20));    // far at once: a drag
        Assert.False(DockGesture.StartsDrag(4, 1000));  // barely moved: never a drag
    }

    [Fact]
    public void ADragThatChangedNothingNearbyAndSoonIsTheClick()
    {
        Assert.True(DockGesture.DragIsClick(false, 12, 250));
        Assert.False(DockGesture.DragIsClick(true, 12, 250));   // reordered or put into a stack
        Assert.False(DockGesture.DragIsClick(false, 80, 250));  // let go far away
        Assert.False(DockGesture.DragIsClick(false, 12, 2000)); // a drag held long and brought back
    }
}

public class DockActionTests
{
    [Fact]
    public void ALineSaysWhatWasDecidedAndHowItWent()
    {
        var a = new DockAction
        {
            At = new DateTime(2026, 12, 9, 10, 5, 7, 123), Source = "click", Icon = "Firefox", Windows = 1, Decision = "up",
            Before = "TaskWall bar", Judged = "Code.exe (Chrome_WidgetWin_1) #1A", Target = "minimised", Path = "SetForegroundWindow",
            After = "firefox.exe (MozillaWindowClass) #2B", Ok = true,
        };
        var line = a.Format();
        Assert.StartsWith("10:05:07.123  OK", line);
        foreach (var part in new[] { "«Firefox»", "(1 window)", "→ up", "[minimised]", "via SetForegroundWindow", "front before: TaskWall bar", "judged by: Code.exe", "after: firefox.exe" })
            Assert.Contains(part, line);
    }

    [Fact]
    public void ReportCountsFailuresButNotNotes()
    {
        var actions = new[]
        {
            new DockAction { Source = "click", Ok = false, Error = "boom" },
            new DockAction { Source = "Explorer restarted", Note = true },
            new DockAction { Source = "Win+2", Ok = true },
        };
        var text = DockAction.Report(new[] { "TaskWall 0.0.0" }, actions, 75);
        Assert.Contains("the last 3 of 75", text);
        Assert.Contains("failed: 1", text);
        Assert.Contains("error: boom", text);
        Assert.Contains("--    Explorer restarted", text);
    }
}
