using System.Net;
using Poe2Assistant.Core.Settings;
using Poe2Assistant.Core.Setup;

namespace Poe2Assistant.Tests;

public class FirstRunTests
{
    [Fact]
    public void Pull_progress_lines_from_ollama_are_read()
    {
        Assert.Equal(new PullProgress("pulling manifest", null, null, false), OllamaSetup.ParsePull("""{"status":"pulling manifest"}"""));
        Assert.Equal(25, OllamaSetup.ParsePull("""{"status":"pulling abc","digest":"abc","total":200,"completed":50}""")!.Percent);
        Assert.Null(OllamaSetup.ParsePull("""{"status":"pulling abc","digest":"abc","total":200}""")!.Percent); // nothing done yet
        Assert.True(OllamaSetup.ParsePull("""{"status":"success"}""")!.Done);
        Assert.Equal("pull model manifest: file does not exist", OllamaSetup.ParsePull("""{"error":"pull model manifest: file does not exist"}""")!.Error);
        Assert.Null(OllamaSetup.ParsePull("not json"));
        Assert.Null(OllamaSetup.ParsePull(""));
    }

    [Fact]
    public async Task Pulling_a_model_reports_progress_and_fails_loudly()
    {
        var stream = """
            {"status":"pulling manifest"}
            {"status":"pulling abc","digest":"abc","total":1000,"completed":500}
            {"status":"success"}
            """;
        var seen = new List<string>();
        await OllamaSetup.PullAsync(new FakeHttp().Reply(HttpStatusCode.OK, stream).Client(), "http://127.0.0.1:11434", "llama3.2",
            new Progress<string>(seen.Add), default);
        var bad = new FakeHttp().Reply(HttpStatusCode.OK, """{"error":"pull model manifest: file does not exist"}""");
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OllamaSetup.PullAsync(bad.Client(), "http://127.0.0.1:11434", "nope", new Progress<string>(_ => { }), default));
        Assert.Contains("file does not exist", e.Message);
    }

    [Fact]
    public void Setup_opens_by_itself_only_on_a_first_run_started_by_hand()
    {
        Assert.True(FirstRun.OpensOnStart(new AppSettings(), startedFromLogin: false));
        Assert.False(FirstRun.OpensOnStart(new AppSettings(), startedFromLogin: true)); // the Windows-login start stays quiet
        Assert.False(FirstRun.OpensOnStart(new AppSettings { SetupDone = true }, startedFromLogin: false));
    }

    [Fact]
    public void An_unsigned_file_is_not_taken_for_the_ollama_installer()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Path.GetTempPath(), $"p2a-fake-{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, "MZ not really a program");
        try { Assert.False(OllamaSetup.IsGenuineInstaller(path)); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Summary_lists_what_each_source_uses_and_its_fallback()
    {
        var s = new AppSettings { OllamaModel = "gemma3:12b" };
        var all = FirstRun.Summary(s, new SetupProbe(OllamaRunning: true, Models: ["gemma3:12b", "llama3.2:latest"], ClaudeAvailable: true,
            GggSignedIn: false, LogFound: true, PobLoaded: true));
        Assert.Contains(all, l => l.StartsWith("Routine tips: local AI (gemma3:12b) → Claude (low effort), up to $1.00/day → fixed rules"));
        Assert.Contains(all, l => l.StartsWith("Full report: Claude → local AI full review → fixed rules + Build math"));
        Assert.Contains(all, l => l.StartsWith("Character data: GGG live (not set up) → PoB code (loaded) → Character panel read → game log (found)"));

        var none = FirstRun.Summary(new AppSettings { PaidFallbackDailyUsd = 0 }, new SetupProbe(false, [], false, false, false, false));
        Assert.Contains(none, l => l.StartsWith("Routine tips: local AI (Ollama not running) → fixed rules"));
        Assert.Contains(none, l => l.StartsWith("Full report: Claude (not signed in) → local AI full review"));
        Assert.Contains(none, l => l.Contains("PoB code (none yet)") && l.Contains("game log (not found"));

        var half = FirstRun.Summary(s, new SetupProbe(true, ["gemma3:12b"], false, false, false, false));
        Assert.Contains(half, l => l.Contains("llama3.2") && l.Contains("missing")); // the in-game model is checked too
        Assert.DoesNotContain(all, l => l.Contains("missing"));
    }
}
