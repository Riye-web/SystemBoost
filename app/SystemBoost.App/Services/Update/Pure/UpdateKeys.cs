// What this build trusts when it looks for an update. The private halves never enter the repository or CI:
// tools/signing/owner_keys.mjs makes the pairs on the owner's PC and fills in the two public keys (and their copy in
// tools/signing/public-keys.json; server/license-worker/test_sign_keys.mjs fails when they differ).
//
//   Current     the key releases are signed with (ECDSA P-256, SubjectPublicKeyInfo, base64)
//   Next        the spare: its private half is only in the owner's encrypted backup. The first update signed with it
//               retires Current on that PC (UpdateManifest.cs), so a lost or leaked key is replaced by one release.
//   MinVersion  no version below this is installed, neither as an update nor when going back. Each signed manifest
//               carries the value of its release, and a PC keeps the highest one it has accepted.
// Both keys empty: no update is accepted at all. A release tag without keys fails in CI (test_sign_keys.mjs).
using System;
using System.Collections.Generic;

namespace SystemBoost.App.Services.Update;

public static class UpdateKeys
{
    public const string Current = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE3gAlhZBwVNB3xdq0h+S8568gOTKq8Fju2W41zLu8jZP6KF/4Wf5FNIpLI6zaLwLCplc65l6NtgyweuuPf2Gm0w==";
    public const string Next = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEkWYY0mOAkKHwx6DCctsO23IHwIJH2xe1g//SxDyw18HpEBJY2fPqk5DWlAvVvU+IS0DT/V+7+fe9kqSlOKl4Jg==";
    public const string MinVersion = "0.8.14";

    /// The releases from before manifests were signed: their full packages as published (SHA-256). Going back to one of
    /// them is accepted only with exactly these bytes. Nothing is ever added here; later releases are signed.
    public static readonly IReadOnlyDictionary<string, (string File, long Size, string Sha256)> BeforeSigning =
        new Dictionary<string, (string, long, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["0.8.22"] = ("SystemBoost-0.8.22-full.nupkg", 43831214, "c1f2c07ab8cc56ce748c78dd005e8ff17468d30ba2fad3f0f00a61fd80899c9a"),
            ["0.8.21"] = ("SystemBoost-0.8.21-full.nupkg", 43824736, "172ae78b5cb8c1a520840853c2ab9975da15127a932a7217b575dff5757b42d0"),
            ["0.8.20"] = ("SystemBoost-0.8.20-full.nupkg", 43901808, "1882032e5704a12502d0c0c0dd5a69b66a00f4022eafa8c0f9dcc8d6522b693d"),
            ["0.8.14"] = ("SystemBoost-0.8.14-full.nupkg", 43577699, "7ae4680fba9fc83ebced708495f373f5efbc9deff5234b6db7942351322319dd"),
        };

    /// The last release without a signed manifest: what was installed before the first version that has this file.
    public const string LastUnsigned = "0.8.22";
}
