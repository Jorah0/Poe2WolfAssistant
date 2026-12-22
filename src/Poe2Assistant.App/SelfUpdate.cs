using System.Diagnostics;
using Poe2Assistant.Core;
using Poe2Assistant.Core.Agent;

namespace Poe2Assistant.App;

/// <summary>
/// Installs a newer release the player chose from the tray. The installer must carry an intact Authenticode signature
/// from the same certificate that signed this running copy; anything else opens the release page instead.
/// </summary>
static class SelfUpdate
{
    const long MaxInstaller = 300L * 1024 * 1024;

    /// <summary>Returns null once the installer has started (the app should exit), else why it didn't.</summary>
    public static async Task<string?> InstallAsync(Release r, CancellationToken ct)
    {
        if (r.InstallerUrl is not { } url || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            return "This release has no installer to download.";
        if (Environment.ProcessPath is not { } self || Authenticode.VerifiedSigner(self) is not { } mine)
            return "This copy of PoE2 Assistant isn't code-signed, so a download can't be checked.";

        var file = Path.Combine(Path.GetTempPath(), $"Poe2Assistant-Setup-{string.Concat(r.Version.Where(c => char.IsLetterOrDigit(c) || c == '.'))}.exe");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            await Web.DownloadAsync(http, u.AbsoluteUri, file, MaxInstaller, ct);
        }
        catch (FetchException e) { return "Download failed: " + e.Message; }

        // The signer is the certificate Windows verified the signature with, so a certificate merely copied into the
        // file can't stand in for ours.
        if (Authenticode.VerifiedSigner(file) is not { } theirs) { TryDelete(file); return "The downloaded installer's signature is missing or broken."; }
        if (theirs.Thumbprint != mine.Thumbprint) { TryDelete(file); return "The installer is signed by a different certificate."; }
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        return null;
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
