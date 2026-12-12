// Version order for update decisions: 0.9.0-beta.2 < 0.9.0-beta.10 < 0.9.0 < 0.9.1-dev.3 < 0.9.1.
// SemVer 2.0 precedence on "major.minor.patch[-pre][+build]"; build metadata is ignored, numeric pre-release parts
// compare as numbers. Unreadable text sorts below every real version (never treated as newer).
using System;

namespace SystemBoost.App.Services.Update;

public static class AppVersionOrder
{
    public static int Compare(string? a, string? b)
    {
        var pa = Parse(a); var pb = Parse(b);
        if (pa == null || pb == null) return pa == null ? (pb == null ? 0 : -1) : 1;
        for (int i = 0; i < 3; i++) if (pa.Value.core[i] != pb.Value.core[i]) return pa.Value.core[i].CompareTo(pb.Value.core[i]);
        var (xa, xb) = (pa.Value.pre, pb.Value.pre);
        if (xa.Length == 0 || xb.Length == 0) return xa.Length == 0 ? (xb.Length == 0 ? 0 : 1) : -1;   // a release beats its pre-releases
        for (int i = 0; i < Math.Min(xa.Length, xb.Length); i++)
        {
            bool na = long.TryParse(xa[i], out var ia), nb = long.TryParse(xb[i], out var ib);
            int c = na && nb ? ia.CompareTo(ib) : na ? -1 : nb ? 1 : string.CompareOrdinal(xa[i], xb[i]);
            if (c != 0) return c;
        }
        return xa.Length.CompareTo(xb.Length);
    }

    public static bool Newer(string? a, string? than) => Compare(a, than) > 0;

    /// "0.9.0-beta.2" -> "beta"; "0.9.0" -> "".
    public static string PreTag(string? v)
    {
        var p = Parse(v);
        return p == null || p.Value.pre.Length == 0 ? "" : p.Value.pre[0].ToLowerInvariant();
    }

    public static bool IsValid(string? v) => Parse(v) != null;

    private static (long[] core, string[] pre)? Parse(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim();
        if (v.StartsWith('v') || v.StartsWith('V')) v = v[1..];
        int plus = v.IndexOf('+');
        if (plus >= 0) v = v[..plus];
        int dash = v.IndexOf('-');
        var core = (dash >= 0 ? v[..dash] : v).Split('.');
        var pre = dash >= 0 ? v[(dash + 1)..].Split('.') : Array.Empty<string>();
        if (core.Length != 3) return null;
        var n = new long[3];
        for (int i = 0; i < 3; i++) if (!long.TryParse(core[i], System.Globalization.NumberStyles.None, null, out n[i])) return null;
        foreach (var s in pre) if (s.Length == 0) return null;
        return (n, pre);
    }
}
