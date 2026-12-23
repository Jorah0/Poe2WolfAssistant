using Poe2Assistant.Core.Advising;

namespace Poe2Assistant.Tests;

public sealed class GameWindowSearchTests
{
    sealed class FakeDesktop
    {
        public List<(nint Hwnd, uint Pid)> Windows = [];
        public Dictionary<uint, string> Names = [];
        public HashSet<nint> Minimised = [];
        public bool GameProcessRunning;
        public int NameLookups, ProcessScans;

        public GameWindowSearch Search() => new(
            () => Windows,
            pid => { NameLookups++; return Names.GetValueOrDefault(pid); },
            () => { ProcessScans++; return GameProcessRunning; },
            h => !Minimised.Contains(h));
    }

    [Fact]
    public void FindsTheGamesWindow_AndLooksEachProcessNameUpOnlyOnce()
    {
        var d = new FakeDesktop { Windows = [(10, 1), (20, 2)], Names = { [1] = "explorer", [2] = "PathOfExileSteam" } };
        var s = d.Search();
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal((nint)20, s.Find(out var seen));
            Assert.True(seen);
        }
        Assert.Equal(2, d.NameLookups); // cached: the window list is cheap, the per-process lookup is not
        Assert.Equal(0, d.ProcessScans);  // never the full process list while a window is there
    }

    [Fact]
    public void GameClosed_NeverListsEveryProcess()
    {
        var d = new FakeDesktop { Windows = [(10, 1)], Names = { [1] = "explorer" } };
        var s = d.Search();
        for (var i = 0; i < 10; i++) { Assert.Null(s.Find(out var seen)); Assert.False(seen); }
        Assert.Equal(0, d.ProcessScans);
    }

    [Fact]
    public void Minimised_IsStillRunning()
    {
        var d = new FakeDesktop { Windows = [(20, 2)], Names = { [2] = "PathOfExile_x64" }, Minimised = { 20 } };
        Assert.Null(d.Search().Find(out var seen));
        Assert.True(seen);
        Assert.Equal(0, d.ProcessScans);
    }

    [Fact]
    public void WindowGone_AfterTheGameWasSeen_AsksTheProcessListUntilTheProcessIsGone()
    {
        var d = new FakeDesktop { Windows = [(20, 2)], Names = { [2] = "PathOfExile" } };
        var s = d.Search();
        s.Find(out _);
        d.Windows = []; // a loading screen swapping windows, or the game closing
        d.GameProcessRunning = true;
        Assert.Null(s.Find(out var seen));
        Assert.True(seen); // still running: not "closed"
        d.GameProcessRunning = false;
        Assert.Null(s.Find(out seen));
        Assert.False(seen);
        var scans = d.ProcessScans;
        s.Find(out _);
        Assert.Equal(scans, d.ProcessScans); // closed now: back to the cheap window check only
    }

    [Fact]
    public void AProcessIdWhoseWindowWentAway_IsForgottenAtOnce()
    {
        var d = new FakeDesktop { Windows = [(20, 2)], Names = { [2] = "PathOfExile" } };
        var s = d.Search();
        s.Find(out _);
        d.Windows = [];
        s.Find(out _);
        (d.Windows, d.Names[2]) = ([(30, 2)], "notepad"); // Windows gave the closed game's id to another program
        Assert.Null(s.Find(out var seen));
        Assert.False(seen);
    }

    [Fact]
    public void AReusedProcessId_IsLookedUpAgainSoon()
    {
        var d = new FakeDesktop { Windows = [(20, 2)], Names = { [2] = "notepad" } };
        var s = d.Search();
        s.Find(out _);
        d.Names[2] = "PathOfExile"; // the id now belongs to the game
        nint? found = null;
        for (var i = 0; i < GameWindowSearch.ForgetEvery && found is null; i++) found = s.Find(out _);
        Assert.Equal((nint)20, found);
    }
}
