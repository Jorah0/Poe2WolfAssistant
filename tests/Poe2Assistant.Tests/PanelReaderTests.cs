using Poe2Assistant.Core.Ocr;
using Poe2Assistant.Core.Stats;

namespace Poe2Assistant.Tests;

public sealed class PanelReaderTests
{
    static List<OcrWord> Words(string s, double dx = 0, double dy = 0) => s.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(w => w.Split(',')).Select(p => new OcrWord(p[4], double.Parse(p[0]) + dx, double.Parse(p[1]) + dy, double.Parse(p[2]), double.Parse(p[3]))).ToList();

    // what Windows OCR made of two real panels (x,y,w,h in 4K pixels), without the players' names
    const string PanelA = "787,255,177,35,—STRENGTH; 155,267,73,25,LEVEL; 237,267,28,25,81; 277,267,81,24,TITAN; 191,542,49,25,LIFE; "
        + "185,594,60,24,3111; 293,759,120,25,ARMOUR; 324,804,58,28,69%; 230,966,53,24,FIRE; 230,1082,151,25,LtCHTNtNC; 415,542,101,25,ENERGY; "
        + "524,542,95,25,SHIELD; 500,594,31,24,23; 610,758,112,25,EVASION; 468,966,58,28,75%; 536,966,77,31,(83%); 452,1082,58,28,75%; "
        + "520,1082,93,31,(106%); 776,543,83,23,MANA; 791,594,47,24,419; 792,966,73,25,COLD; 792,1082,92,25,CHAOS; 938,758,84,25,BLOCK; "
        + "1076,265,49,27,428; 1077,317,31,25,73; 1076,362,32,27,46; 1074,542,84,25,SPIRIT; 1092,594,46,22,100; 1033,966,57,27,75%; "
        + "1101,966,78,31,(S9%); 1034,1082,56,28,54%; 1101,1083,78,30,(54%); 1159,1268,57,23,3111";
    const string PanelB = "154,267,71,24,LEVEL; 234,267,31,28,96; 276,267,109,24,DEAOtYE; 192,542,48,23,LIFE; 185,593,62,26,2739; 294,758,117,23,ARMOUR; "
        + "325,804,57,26,21%; 229,1081,150,25,LIGHTNING; 827,265,134,25,STRENGTH; 828,314,131,22,DEXTERITY; 828,361,181,24,INTELLIGENCE; 1080,267,46,25,130; "
        + "1080,313,46,27,176; 1078,361,30,27,83; 1075,541,83,24,SPIRIT; 1092,593,45,25,115; 416,541,98,25,ENERGY; 523,541,94,24,SHIELD; 609,758,112,23,EVASION; "
        + "639,805,57,27,76%; 473,965,56,28,79%; 540,966,76,30,(S4%); 776,542,81,23,MANA; 792,591,48,27,756; 792,965,73,26,COLD; 792,1081,91,25,CHAOS; "
        + "938,758,86,24,BLOCK; 951,805,57,27,25%; 1020,965,58,28,79%; 1088,966,92,30,(104%); 1037,1080,56,29,23%; 1103,1082,76,30,(23%); 1163,1265,56,23,2739";

    static Dictionary<Stat, double> Read(List<OcrWord> w) => PanelReader.Read(w).ToDictionary(s => s.Stat, s => s.Value);

    [Fact]
    public void Reads_the_tiles_by_place_and_leaves_out_what_ocr_missed()
    {
        var a = Read(Words(PanelA));
        Assert.Equal(new Dictionary<Stat, double>
        {
            [Stat.Life] = 3111, [Stat.EnergyShield] = 23, [Stat.Mana] = 419, [Stat.Spirit] = 100, [Stat.PhysReduction] = 69,
            [Stat.FireRes] = 75, [Stat.ColdRes] = 75, [Stat.LightningRes] = 75, [Stat.ChaosRes] = 54,
            [Stat.Level] = 81, [Stat.Strength] = 428, [Stat.Dexterity] = 73, [Stat.Intelligence] = 46,
        }, a);
        var b = Read(Words(PanelB));
        Assert.Equal(2739, b[Stat.Life]);
        Assert.False(b.ContainsKey(Stat.EnergyShield)); // it shows 0, which OCR never reports: unknown, not 0
        Assert.False(b.ContainsKey(Stat.LightningRes));
        Assert.Equal((21, 76, 25), (b[Stat.PhysReduction], b[Stat.EvadeChance], b[Stat.Block]));
        Assert.Equal((79, 79, 23), (b[Stat.FireRes], b[Stat.ColdRes], b[Stat.ChaosRes]));
        Assert.Equal((96, 130, 176, 83), (b[Stat.Level], b[Stat.Strength], b[Stat.Dexterity], b[Stat.Intelligence]));
    }

    [Fact]
    public void A_panel_a_little_out_of_place_reads_the_same() =>
        Assert.Equal(Read(Words(PanelA)), Read(Words(PanelA, 15, -40)));

    [Fact]
    public void Armour_and_evasion_ratings_are_never_taken_from_the_percentages()
    {
        var a = Read(Words(PanelB));
        Assert.False(a.ContainsKey(Stat.Armour) || a.ContainsKey(Stat.Evasion));
    }

    [Theory]
    [InlineData("")]
    [InlineData("191,542,49,25,LIFE; 185,594,60,24,3111")] // one label alone
    [InlineData("191,542,49,25,Inventory; 415,542,101,25,Armour; 185,594,60,24,312; 500,594,31,24,280")]
    public void Anything_else_on_screen_gives_no_stats(string words) => Assert.Empty(PanelReader.Read(Words(words)));

    [Theory]
    [InlineData("75%", "(83%)", 75.0, true)]
    [InlineData("-20%", "(-20%)", -20.0, true)]
    [InlineData("54%", "(540K)", 54.0, false)] // brackets unreadable: usable only with a second reading
    [InlineData("7%", "(75%)", null, false)] // below the cap both numbers must agree
    [InlineData("80%", "(75%)", null, false)]
    [InlineData("540K", "(54%)", null, false)]
    public void Resistances_are_checked_against_their_brackets(string capped, string bracket, double? value, bool sure)
    {
        var w = Words(PanelA).Where(o => o.Text is not ("75%" or "(83%)") || o.X is not (468 or 536)).ToList();
        w.Add(new(capped, 468, 966, 58, 28));
        w.Add(new(bracket, 536, 966, 77, 31));
        var fire = PanelReader.Read(w).SingleOrDefault(s => s.Stat == Stat.FireRes);
        Assert.Equal((value, sure), (fire?.Value, fire?.Sure ?? false));
    }

    [Fact]
    public void Two_readings_must_not_contradict_each_other()
    {
        PanelStat[] a = [new(Stat.Life, 3111, false), new(Stat.Mana, 419, false), new(Stat.FireRes, 75, true), new(Stat.ColdRes, 40, false), new(Stat.ChaosRes, 9, false)];
        PanelStat[] b = [new(Stat.Life, 3111, false), new(Stat.Mana, 41, false), new(Stat.FireRes, 15, false), new(Stat.ChaosRes, 9, false)];
        Assert.Equal([(Stat.Life, 3111), (Stat.FireRes, 75), (Stat.ChaosRes, 9)], PanelReader.Merge(a, b));
        Assert.Equal([(Stat.Spirit, 100)], PanelReader.Merge([new(Stat.Spirit, 100, false)], []));
    }
}
