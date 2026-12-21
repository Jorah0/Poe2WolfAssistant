using Poe2Assistant.Core.Pob;

namespace Poe2Assistant.Tests;

public class PobCodeTests
{
    static readonly string Xml = TestCodes.Fixture("pob-witch.xml");
    static readonly string Code = TestCodes.Encode(Xml);

    [Fact]
    public void Decodes_build_header_and_active_spec()
    {
        var b = PobCode.Decode(Code);
        Assert.Equal(47, b.Level);
        Assert.Equal("Witch", b.ClassName);
        Assert.Equal("Blood Mage", b.AscendancyName);
        Assert.Equal("0_4", b.TreeVersion);
        Assert.Equal(new HashSet<int> { 54447, 4, 16, 30, 11578 }, b.AllocatedNodes);
    }

    [Fact]
    public void Decodes_player_stats()
    {
        var b = PobCode.Decode(Code);
        Assert.Equal(1480, b.PlayerStats["Life"]);
        Assert.Equal(75, b.PlayerStats["FireResist"]);
        Assert.Equal(-12, b.PlayerStats["ChaosResist"]);
        Assert.Equal(18400.5, b.PlayerStats["CombinedDPS"]);
    }

    [Fact]
    public void Decodes_items_of_active_set_without_modrange_noise()
    {
        var b = PobCode.Decode(Code);
        Assert.Equal(3, b.Items.Count);
        Assert.Equal("Body Armour", b.Items[0].Slot);
        Assert.StartsWith("Rarity: RARE", b.Items[0].Text);
        Assert.Contains("+30% to Fire Resistance", b.Items[0].Text);
        Assert.DoesNotContain("ModRange", b.Items[0].Text);
        Assert.DoesNotContain(b.Items, i => i.Text.Contains("Unused Unique"));
    }

    [Fact]
    public void Decodes_skill_groups_and_main_group()
    {
        var b = PobCode.Decode(Code);
        Assert.Equal(2, b.Skills.Count);
        Assert.False(b.Skills[0].IsMain);
        Assert.True(b.Skills[1].IsMain);
        Assert.Equal(new[] { "Fireball", "Fire Infusion" }, b.Skills[1].Gems);
    }

    [Fact]
    public void Ignores_surrounding_and_embedded_whitespace()
    {
        var spaced = "  \n" + Code[..20] + "\n" + Code[20..] + "\r\n";
        Assert.Equal(PobCode.Decode(Code).Fingerprint, PobCode.Decode(spaced).Fingerprint);
    }

    [Theory]
    [InlineData("https://pobb.in/abc")]
    [InlineData("http://pastebin.com/xyz")]
    public void Rejects_links_with_clear_message(string link) =>
        Assert.Contains("not a link", Assert.Throws<PobCodeException>(() => PobCode.Decode(link)).Message);

    [Fact]
    public void Rejects_non_base64() => Assert.Throws<PobCodeException>(() => PobCode.Decode("not base64!!"));

    [Fact]
    public void Rejects_xml_that_is_not_a_build() =>
        Assert.Throws<PobCodeException>(() => PobCode.Decode(TestCodes.Encode("<notpob/>")));

    [Fact]
    public void Rejects_empty() => Assert.Throws<PobCodeException>(() => PobCode.Decode("   "));

    [Fact]
    public void Fingerprint_is_stable_and_changes_with_tree_or_items()
    {
        var a = PobCode.Decode(Code).Fingerprint;
        Assert.Equal(a, PobCode.Decode(TestCodes.Encode(Xml)).Fingerprint);
        Assert.NotEqual(a, PobCode.Decode(TestCodes.Encode(Xml.Replace("54447,4,16", "54447,4,17"))).Fingerprint);
        Assert.NotEqual(a, PobCode.Decode(TestCodes.Encode(Xml.Replace("Doom Shell", "Doom Cloak"))).Fingerprint);
    }
}
