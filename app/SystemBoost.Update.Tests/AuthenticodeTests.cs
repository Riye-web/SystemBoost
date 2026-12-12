// Authenticode over real files (Windows only; skipped elsewhere): a Microsoft-signed program (dotnet.exe from the
// .NET install that runs these tests) and this test's own unsigned program, also packed the way vpk packs an app.
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SystemBoost.App.Services.Update;
using static SystemBoost.Update.Tests.T;

namespace SystemBoost.Update.Tests;

internal static class AuthenticodeTests
{
    public static void Run()
    {
        if (!OperatingSystem.IsWindows()) { Skip("Authenticode", "Windows only"); return; }
        var signed = FindSigned();
        var unsigned = Path.Combine(AppContext.BaseDirectory, "SystemBoost.Update.Tests.exe");
        if (signed == null) { Skip("Authenticode", "no Microsoft-signed dotnet.exe found"); return; }
        Test("a validly signed program passes WinVerifyTrust", () =>
        {
            Equal(SignatureCheck.Valid, Authenticode.Verify(signed), signed);
            Check(Authenticode.Signer(signed)?.Contains("Microsoft") == true, "signer " + Authenticode.Signer(signed));
        });
        Test("an unsigned program is Unsigned, a missing one Missing", () =>
        {
            Equal(SignatureCheck.Unsigned, Authenticode.Verify(unsigned), "unsigned");
            Equal(SignatureCheck.Missing, Authenticode.Verify(Path.Combine(AppContext.BaseDirectory, "nope.exe")), "missing");
        });
        Test("a program changed after signing is Invalid", () =>
        {
            var copy = Path.Combine(Path.GetTempPath(), "sbsig-" + Guid.NewGuid().ToString("N") + ".exe");
            try
            {
                var b = File.ReadAllBytes(signed);
                b[b.Length / 3] ^= 0x5A;   // inside the signed image, not the signature itself
                File.WriteAllBytes(copy, b);
                var r = Authenticode.Verify(copy);
                Check(r is SignatureCheck.Invalid or SignatureCheck.Unsigned, r.ToString());
            }
            finally { File.Delete(copy); }
        });
        Test("same publisher: Valid; unsigned running app: refused", () =>
        {
            Equal(SignatureCheck.Valid, Authenticode.VerifySamePublisher(signed, signed), "same");
            Equal(SignatureCheck.Invalid, Authenticode.VerifySamePublisher(signed, unsigned), "reference unsigned");
            Equal(SignatureCheck.Unsigned, Authenticode.VerifySamePublisher(unsigned, signed), "candidate unsigned");
        });
        Test("a package is checked program by program", () =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "sbpkg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var nupkg = Path.Combine(dir, "SystemBoost-0.9.0-full.nupkg");
                using (var z = ZipFile.Open(nupkg, ZipArchiveMode.Create))
                {
                    z.CreateEntryFromFile(signed, "lib/app/SystemBoost.exe");
                    z.CreateEntryFromFile(unsigned, "lib/app/sb_helper.exe");
                }
                var r = Authenticode.CheckPackage(nupkg, Path.Combine(dir, "x"), signed);
                Equal(2, r.Count, "two programs");
                Equal(SignatureCheck.Valid, r[0].check, "SystemBoost.exe");
                Equal(SignatureCheck.Unsigned, r[1].check, "sb_helper.exe");
                Check(!Directory.Exists(Path.Combine(dir, "x")), "unpacked copies removed");
                Check(!PackageIntegrity.Decide(new UpdateManifest("0.9.1", "win", "", "0.0.0", new[] { new SignedFile("p", "full", 1, "a") }), "p", "a", 1, 0, r).Ok, "verdict refuses");
                using (var z = ZipFile.Open(nupkg, ZipArchiveMode.Update)) z.GetEntry("lib/app/sb_helper.exe")!.Delete();
                Equal(SignatureCheck.Missing, Authenticode.CheckPackage(nupkg, Path.Combine(dir, "y"), signed)[1].check, "missing helper");
            }
            finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
        });
        Test("this build is not marked signed (SB_SIGNED off): unsigned updates keep working", () =>
            Check(!SignedBuild.Enforced, "SignedBuild.Enforced"));
    }

    private static string? FindSigned()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe"),
            Environment.ProcessPath ?? "",
        };
        return candidates.FirstOrDefault(c => c.Length > 0 && File.Exists(c) && Authenticode.Signer(c) != null);
    }
}
