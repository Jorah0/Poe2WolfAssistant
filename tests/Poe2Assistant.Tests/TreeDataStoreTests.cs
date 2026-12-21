using System.Net;
using Poe2Assistant.Core.Tree;

namespace Poe2Assistant.Tests;

public sealed class TreeDataStoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("p2a-tree").FullName;
    static readonly string Json = TestCodes.Fixture("tree-mini.json");
    const string Url = "https://raw.githubusercontent.com/PathOfBuildingCommunity/PathOfBuilding-PoE2/dev/src/TreeData/0_4/tree.json";

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task Downloads_then_caches_with_etag()
    {
        var http = new FakeHttp()
            .Reply(HttpStatusCode.OK, Json, r => r.Headers.ETag = new("\"abc\""))
            .Reply(HttpStatusCode.NotModified);
        var store = new TreeDataStore(http.Client(), _dir);

        var (tree, warning) = await store.GetAsync("0_4", default);
        Assert.Null(warning);
        Assert.Equal(10, tree.Nodes.Count);
        Assert.Equal(Url, http.Requests[0].Request.RequestUri!.ToString());
        Assert.True(File.Exists(Path.Combine(_dir, "0_4.json")));
        Assert.True(File.Exists(Path.Combine(_dir, "0_4.etag")));

        var (again, _) = await store.GetAsync("0_4", default);
        Assert.Equal("\"abc\"", http.Requests[1].Request.Headers.IfNoneMatch.Single().ToString());
        Assert.Equal(10, again.Nodes.Count);
    }

    [Fact]
    public async Task Network_failure_uses_cache()
    {
        File.WriteAllText(Path.Combine(_dir, "0_4.json"), Json);
        var store = new TreeDataStore(new FakeHttp().Throw(new HttpRequestException("offline")).Client(), _dir);
        var (tree, _) = await store.GetAsync("0_4", default);
        Assert.Equal(10, tree.Nodes.Count);
    }

    [Fact]
    public async Task Missing_version_falls_back_to_newest_cached_with_warning()
    {
        File.WriteAllText(Path.Combine(_dir, "0_4.json"), Json);
        File.WriteAllText(Path.Combine(_dir, "1_0.json"), Json);
        var store = new TreeDataStore(new FakeHttp().Reply(HttpStatusCode.NotFound).Client(), _dir);
        var (_, warning) = await store.GetAsync("0_1", default);
        Assert.Equal("tree data 0_1 not found, using 1_0", warning);
    }

    [Fact]
    public async Task Missing_version_without_any_cache_throws()
    {
        var store = new TreeDataStore(new FakeHttp().Reply(HttpStatusCode.NotFound).Client(), _dir);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetAsync("0_1", default));
    }
}
