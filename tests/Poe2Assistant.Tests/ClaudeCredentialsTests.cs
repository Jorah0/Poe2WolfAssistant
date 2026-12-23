using Poe2Assistant.Core.Advising;

namespace Poe2Assistant.Tests;

public sealed class ClaudeCredentialsTests
{
    [Fact]
    public void NothingFound_IsNotAvailable()
    {
        // the SDK builds a client without credentials and only fails at the first request
        Assert.False(ClaudeCredentials.Found(apiKey: null, authToken: null, profile: () => null));
    }

    [Fact]
    public void AnyOneSource_IsEnough()
    {
        Assert.True(ClaudeCredentials.Found("sk-ant-x", null, () => null));
        Assert.True(ClaudeCredentials.Found(null, "token", () => null));
        Assert.True(ClaudeCredentials.Found(null, null, () => new object())); // an "ant auth login" profile
    }

    [Fact]
    public void BrokenProfile_IsNotAvailable_AndDoesNotThrow()
    {
        Assert.False(ClaudeCredentials.Found(null, null, () => throw new InvalidOperationException("Profile 'x' not found")));
    }
}

public sealed class CoachModelTests
{
    [Fact]
    public void UntouchedDefault_SwitchesToTheTrainedCoach_WhenItIsInstalled()
    {
        Assert.Equal("poe2-coach", Poe2Assistant.Core.Setup.OllamaSetup.PreferCoach("llama3.2", ["llama3.2:latest", "poe2-coach:latest"], offered: false));
    }

    [Fact]
    public void AChosenModel_OrNoCoach_IsLeftAlone()
    {
        Assert.Null(Poe2Assistant.Core.Setup.OllamaSetup.PreferCoach("gemma3:12b", ["poe2-coach:latest"], false)); // the player picked it
        Assert.Null(Poe2Assistant.Core.Setup.OllamaSetup.PreferCoach("llama3.2", ["llama3.2:latest"], false));    // nothing to switch to
        Assert.Null(Poe2Assistant.Core.Setup.OllamaSetup.PreferCoach("poe2-coach", ["poe2-coach:latest"], false)); // already
        // switched once already: a player who went back to llama3.2 chose it, and keeps it
        Assert.Null(Poe2Assistant.Core.Setup.OllamaSetup.PreferCoach("llama3.2", ["poe2-coach:latest"], offered: true));
    }
}

public sealed class AgentHeadlineTests
{
    [Theory]
    [InlineData("Headline: Prioritize Chaos Resistance", "Prioritize Chaos Resistance")]
    [InlineData("**Headline:** Freeze nerfed", "Freeze nerfed")]
    [InlineData("## Freeze nerfed", "Freeze nerfed")]
    [InlineData("Headlines matter", "Headlines matter")] // not a label
    public void TheModelsLabelIsNotPartOfTheHeadline(string line, string headline) =>
        Assert.Equal(headline, Poe2Assistant.Core.Agent.UpdateAgent.SplitNote(line + "\nbody").Headline);

    [Fact]
    public void ALabelAloneOnItsLine_TakesTheNextLineAsTheHeadline()
    {
        var (headline, body) = Poe2Assistant.Core.Agent.UpdateAgent.SplitNote("**Headline:**\n\nBoss damage reduced\n- Freeze nerfed");
        Assert.Equal("Boss damage reduced", headline);
        Assert.Equal("- Freeze nerfed", body);
    }
}
