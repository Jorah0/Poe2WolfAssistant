using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;

namespace Poe2Assistant.Core;

/// <summary>
/// Who signed a program, taken from the signature Windows verified: the certificate WinVerifyTrust checked the
/// signature with (its provider data's signer chain), never a certificate merely included in the file. A root Windows
/// doesn't trust (the product's own certificate is never added to a trusted list) still counts, so the caller must
/// compare the signer with the one it expects.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Authenticode
{
    /// <summary>The verified signer, or null when the file has no intact signature.</summary>
    public static X509Certificate2? VerifiedSigner(string path)
    {
        var pPath = Marshal.StringToHGlobalUni(path);
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var data = new TrustData
        {
            cbStruct = (uint)Marshal.SizeOf<TrustData>(),
            dwUIChoice = 2,          // WTD_UI_NONE
            fdwRevocationChecks = 0, // WTD_REVOKE_NONE
            dwUnionChoice = 1,       // WTD_CHOICE_FILE
            pFile = pFile,
            dwStateAction = 1,       // WTD_STATEACTION_VERIFY: keep the state so the signer can be read
            dwProvFlags = 0x1000,    // WTD_CACHE_ONLY_URL_RETRIEVAL: no network
        };
        try
        {
            Marshal.StructureToPtr(new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = pPath }, pFile, false);
            var result = WinVerifyTrust(-1, ref action, ref data); // INVALID_HANDLE_VALUE: no UI
            if (result is not (0 or CertEUntrustedRoot or CertEChaining) || data.hWVTStateData == 0) return null;

            var prov = WTHelperProvDataFromStateData(data.hWVTStateData);
            var signer = prov == 0 ? 0 : WTHelperGetProvSignerFromChain(prov, 0, false, 0);
            var cert = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
            if (cert == 0) return null;
            var context = Marshal.ReadIntPtr(cert, IntPtr.Size); // CRYPT_PROVIDER_CERT { DWORD cbStruct; PCCERT_CONTEXT pCert; ... }
            return context == 0 ? null : new X509Certificate2(context); // copies the certificate
        }
        finally
        {
            if (data.hWVTStateData != 0)
            {
                data.dwStateAction = 2; // WTD_STATEACTION_CLOSE
                WinVerifyTrust(-1, ref action, ref data);
            }
            Marshal.FreeHGlobal(pFile);
            Marshal.FreeHGlobal(pPath);
        }
    }

    const int CertEUntrustedRoot = unchecked((int)0x800B0109), CertEChaining = unchecked((int)0x800B010A);

    [StructLayout(LayoutKind.Sequential)]
    struct FileInfo { public uint cbStruct; public nint pcwszFilePath, hFile, pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint cbStruct;
        public nint pPolicyCallbackData, pSIPClientData;
        public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public nint pFile;
        public uint dwStateAction;
        public nint hWVTStateData, pwszURLReference;
        public uint dwProvFlags, dwUIContext;
        public nint pSignatureSettings;
    }

    [DllImport("wintrust.dll")]
    static extern int WinVerifyTrust(nint hwnd, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll")]
    static extern nint WTHelperProvDataFromStateData(nint hStateData);

    [DllImport("wintrust.dll")]
    static extern nint WTHelperGetProvSignerFromChain(nint pProvData, uint idxSigner, [MarshalAs(UnmanagedType.Bool)] bool fCounterSigner, uint idxCounterSigner);

    [DllImport("wintrust.dll")]
    static extern nint WTHelperGetProvCertFromChain(nint pSgnr, uint idxCert);
}
