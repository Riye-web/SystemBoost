// Authenticode check of the programs in a downloaded update (Windows only).
// WinVerifyTrust with WINTRUST_ACTION_GENERIC_VERIFY_V2 checks the embedded signature and its chain to a trusted root
// (revocation checked over the whole chain, no UI). The signer must then be the same publisher as the running app:
// the subject of the signing certificate (certificates are renewed about once a year, so the thumbprint is not
// compared). Only used when this build is signed (SignedBuild.Enforced); see PackageIntegrity.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace SystemBoost.App.Services.Update;

public static class SignedBuild
{
#if SB_SIGNED
    public const bool Enforced = true;
#else
    public const bool Enforced = false;
#endif
    /// The programs in a package whose signature is checked (paths inside the .nupkg).
    public static readonly string[] Programs = { "lib/app/SystemBoost.exe", "lib/app/sb_helper.exe" };
}

public static class Authenticode
{
    public static SignatureCheck Verify(string file)
    {
        if (!OperatingSystem.IsWindows()) return SignatureCheck.Invalid;
        if (!File.Exists(file)) return SignatureCheck.Missing;
        var fileInfo = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file };
        IntPtr pFile = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,                 // WTD_UI_NONE
                fdwRevocationChecks = 1,        // WTD_REVOKE_WHOLECHAIN
                dwUnionChoice = 1,              // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x80,             // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int r = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            return r switch
            {
                0 => SignatureCheck.Valid,
                unchecked((int)0x800B0100) => SignatureCheck.Unsigned,   // TRUST_E_NOSIGNATURE
                _ => SignatureCheck.Invalid,
            };
        }
        catch (Exception) { return SignatureCheck.Invalid; }
        finally { Marshal.FreeHGlobal(pFile); }
    }

    /// The subject of the certificate that signed the file, or null.
    public static string? Signer(string file)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return c.Subject;
        }
        catch (Exception) { return null; }
    }

    /// Valid and from the same publisher as `reference` (the running app).
    public static SignatureCheck VerifySamePublisher(string file, string reference)
    {
        var v = Verify(file);
        if (v != SignatureCheck.Valid) return v;
        var mine = Signer(reference);
        var theirs = Signer(file);
        if (mine == null) return SignatureCheck.Invalid;     // a signed build whose own signature cannot be read: refuse
        return string.Equals(mine, theirs, StringComparison.Ordinal) ? SignatureCheck.Valid : SignatureCheck.OtherPublisher;
    }

    /// Unpacks SignedBuild.Programs from a .nupkg into `tempDir` and checks each one.
    public static List<(string file, SignatureCheck check)> CheckPackage(string nupkg, string tempDir, string reference)
    {
        var res = new List<(string, SignatureCheck)>();
        Directory.CreateDirectory(tempDir);
        try
        {
            using var zip = ZipFile.OpenRead(nupkg);
            foreach (var inner in SignedBuild.Programs)
            {
                var entry = zip.GetEntry(inner);
                if (entry == null) { res.Add((inner, SignatureCheck.Missing)); continue; }
                var dest = Path.Combine(tempDir, Path.GetFileName(inner));
                entry.ExtractToFile(dest, overwrite: true);
                res.Add((inner, VerifySamePublisher(dest, reference)));
            }
        }
        catch (Exception) { res.Add((Path.GetFileName(nupkg), SignatureCheck.Invalid)); }
        finally { try { Directory.Delete(tempDir, true); } catch (Exception) { } }
        return res;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
