using Poe2Assistant.Core;
using Poe2Assistant.Core.Auras.Screen;
using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Tests;

public sealed class ReadGateTests
{
    static readonly DateTimeOffset T0 = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    const uint C = 0x43, P = 0x50, One = 0x31, Z = 0x5A;
    static ReadGate Gate() => new(new Dictionary<uint, ReadKind> { [C] = ReadKind.Panel, [P] = ReadKind.Tree, [One] = ReadKind.Hud });

    [Fact]
    public void OnePress_IsOneRead_AndAHeldKeyIsStillOnePress()
    {
        var g = Gate();
        Assert.NotNull(g.KeyDown(One, T0, gameInFront: true));
        for (var i = 1; i < 40; i++) Assert.Null(g.KeyDown(One, T0.AddMilliseconds(500 * i), true)); // Windows repeats a held key
        g.KeyUp(One);
        Assert.NotNull(g.KeyDown(One, T0.AddMinutes(1), true));
    }

    [Fact]
    public void OtherKeys_AndOtherPrograms_NeverRead()
    {
        var g = Gate();
        Assert.Null(g.KeyDown(Z, T0, true));
        Assert.Null(g.KeyDown(C, T0, gameInFront: false));
        g.KeyUp(C);
        Assert.NotNull(g.KeyDown(C, T0.AddSeconds(1), true));
    }

    [Fact]
    public void KeysHeldWhenTheGameComesToTheFront_DoNotRead()
    {
        var g = Gate();
        g.KeyDown(C, T0, gameInFront: false); // pressed in another program, still held after Alt+Tab
        Assert.Null(g.KeyDown(C, T0.AddSeconds(1), true));
    }

    [Fact]
    public void APanelIsReadOnceItHasOpened_ThePlayHudAtOnce()
    {
        Assert.Equal(TimeSpan.Zero, Gate().KeyDown(One, T0, true)!.Delay);
        Assert.True(Gate().KeyDown(C, T0, true)!.Delay > TimeSpan.Zero);
        Assert.True(Gate().KeyDown(P, T0, true)!.Delay > TimeSpan.Zero);
    }

    [Fact]
    public void MashingKeysInAFight_IsCappedSoTheGameKeepsItsFrames()
    {
        var g = Gate();
        var reads = 0;
        for (var ms = 0; ms < 1000; ms += 20) { if (g.KeyDown(One, T0.AddMilliseconds(ms), true) is not null) reads++; g.KeyUp(One); }
        Assert.InRange(reads, 3, 5);
    }

    [Fact]
    public void OpeningAPanel_IsNeverLostToTheCap()
    {
        var g = Gate();
        g.KeyDown(One, T0, true);
        Assert.Equal(ReadKind.Panel, g.KeyDown(C, T0.AddMilliseconds(10), true)!.Kind);
    }
}

public sealed class PanelCheckTests
{
    static IReadOnlyList<(Stat, double)> Keep(PanelCheck c, bool pressed, params (Stat, double)[] stats) => c.Accept(stats, pressed);

    [Fact]
    public void ImpossibleValues_AreMisreads_EvenOnTheHotkey()
    {
        var c = new PanelCheck();
        Assert.Equal([(Stat.Life, 1500)], Keep(c, true, (Stat.Life, 1500), (Stat.FireRes, 754), (Stat.Block, 230), (Stat.Mana, -5)));
        Assert.Equal([(Stat.ChaosRes, -60)], Keep(c, true, (Stat.ChaosRes, -60)));
    }

    [Fact]
    public void ASuddenJump_WaitsForASecondReadThatAgrees()
    {
        var c = new PanelCheck();
        Keep(c, false, (Stat.Life, 1500), (Stat.FireRes, 75));
        Assert.Equal([(Stat.FireRes, 74)], Keep(c, false, (Stat.Life, 15000), (Stat.FireRes, 74))); // "1,500" read as "15,000"
        Assert.Equal([(Stat.Life, 1510), (Stat.FireRes, 74)], Keep(c, false, (Stat.Life, 1510), (Stat.FireRes, 74)));
    }

    [Fact]
    public void ARealGearSwap_IsTakenOnTheNextRead()
    {
        var c = new PanelCheck();
        Keep(c, false, (Stat.Armour, 9000), (Stat.ColdRes, 75));
        Assert.Empty(Keep(c, false, (Stat.Armour, 1200), (Stat.ColdRes, -10)));
        Assert.Equal([(Stat.Armour, 1200), (Stat.ColdRes, -10)], Keep(c, false, (Stat.Armour, 1200), (Stat.ColdRes, -10)));
    }

    [Fact]
    public void TheHotkey_IsTheOwnersWord_AndSkipsTheWait()
    {
        var c = new PanelCheck();
        Keep(c, false, (Stat.Armour, 9000));
        Assert.Equal([(Stat.Armour, 1200)], Keep(c, true, (Stat.Armour, 1200)));
    }

    [Fact]
    public void SmallNumbers_MayDoubleWithoutAWait()
    {
        var c = new PanelCheck();
        Keep(c, false, (Stat.EnergyShield, 12));
        Assert.Equal([(Stat.EnergyShield, 40)], Keep(c, false, (Stat.EnergyShield, 40)));
    }
}
