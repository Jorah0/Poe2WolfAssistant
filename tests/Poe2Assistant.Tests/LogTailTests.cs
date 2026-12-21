using System.Diagnostics;
using Poe2Assistant.Core.Logs;

namespace Poe2Assistant.Tests;

public sealed class LogTailTests : IDisposable
{
    readonly string _path = Path.Combine(Path.GetTempPath(), $"p2a-client-{Guid.NewGuid():N}.txt");
    public void Dispose() => File.Delete(_path);

    void Append(string s) { using var f = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite); f.Write(System.Text.Encoding.UTF8.GetBytes(s)); }

    [Fact]
    public void Starts_at_end_of_a_large_file_without_reading_history()
    {
        using (var f = new FileStream(_path, FileMode.Create)) f.SetLength(50L * 1024 * 1024);
        var tail = new LogTail(_path);
        var sw = Stopwatch.StartNew();
        Assert.Empty(tail.ReadNew());
        Assert.True(sw.ElapsedMilliseconds < 200, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Returns_only_complete_new_lines()
    {
        File.WriteAllText(_path, "old line\n");
        var tail = new LogTail(_path);
        Assert.Empty(tail.ReadNew());
        Append("a\r\nb\npart");
        Assert.Equal(new[] { "a", "b" }, tail.ReadNew());
        Append("ial\n");
        Assert.Equal(new[] { "partial" }, tail.ReadNew());
        Assert.Empty(tail.ReadNew());
    }

    [Fact]
    public void Restarts_from_beginning_after_truncation()
    {
        File.WriteAllText(_path, "old line 1\nold line 2\n");
        var tail = new LogTail(_path);
        tail.ReadNew();
        File.WriteAllText(_path, "x\n");
        Assert.Equal(new[] { "x" }, tail.ReadNew());
    }

    [Fact]
    public void Missing_file_returns_nothing_and_retries() => Assert.Empty(new LogTail(_path + ".none").ReadNew());

    [Fact]
    public void Does_not_block_a_writer_holding_the_file()
    {
        File.WriteAllText(_path, "");
        var tail = new LogTail(_path);
        tail.ReadNew();
        using var writer = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        writer.Write("z\n"u8); writer.Flush();
        Assert.Equal(new[] { "z" }, tail.ReadNew());
    }
}
