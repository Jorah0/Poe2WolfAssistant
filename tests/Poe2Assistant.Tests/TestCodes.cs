using System.IO.Compression;
using System.Text;

namespace Poe2Assistant.Tests;

static class TestCodes
{
    /// <summary>Encodes XML the way PoB exports it: zlib deflate, base64url.</summary>
    public static string Encode(string xml)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal)) z.Write(Encoding.UTF8.GetBytes(xml));
        return Convert.ToBase64String(ms.ToArray()).Replace('+', '-').Replace('/', '_');
    }

    public static string Fixture(string name) => File.ReadAllText(Path.Combine("Fixtures", name));
}
