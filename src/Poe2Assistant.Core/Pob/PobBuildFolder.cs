using System.Xml;
using System.Xml.Linq;

namespace Poe2Assistant.Core.Pob;

/// <summary>
/// Path of Building (PoE2) saves each build as an XML file under Documents\Path of Building (PoE2)\Builds. The app
/// watches that folder: a save there (also right after PoB's "Import from website") is the freshest build.
/// </summary>
public static class PobBuildFolder
{
    // ponytail: PoB's default folder only; a custom build folder set inside PoB isn't followed (it lives in PoB's
    // Settings.xml next to its GGG sign-in tokens, which the app never reads).
    public static string Default =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Path of Building (PoE2)", "Builds");

    const long MaxBytes = 16 * 1024 * 1024;

    static readonly XmlReaderSettings Safe = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>
    /// The newest saved build whose class or ascendancy is <paramref name="className"/> (as the log names it, e.g.
    /// "Infernalist" or "Witch"); null when none matches or the class isn't known, so another character's build is
    /// never picked. PoB's own Settings.xml and linked files or folders are never opened.
    /// </summary>
    public static string? Pick(string folder, string? className)
    {
        if (!Directory.Exists(folder) || string.IsNullOrWhiteSpace(className)) return null;
        var files = new DirectoryInfo(folder).EnumerateFiles("*.xml",
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true });
        foreach (var f in files.Where(f => f.Length is > 0 and < MaxBytes && !f.Name.Equals("Settings.xml", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(f => f.LastWriteTimeUtc))
        {
            try
            {
                using var r = XmlReader.Create(f.FullName, Safe);
                var b = XDocument.Load(r).Root?.Element("Build");
                if (new[] { b?.Attribute("className")?.Value, b?.Attribute("ascendClassName")?.Value }
                    .Any(c => string.Equals(c, className, StringComparison.OrdinalIgnoreCase))) return f.FullName;
            }
            catch (Exception e) when (e is System.Xml.XmlException or IOException or UnauthorizedAccessException) { } // half-written or locked: skip
        }
        return null;
    }
}
