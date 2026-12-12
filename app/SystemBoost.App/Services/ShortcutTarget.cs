// Whose shortcut is it? A Desktop "SystemBoost" shortcut can belong to another copy (an installed one next to a portable
// one): Settings shows and removes only the one that opens this copy. No Avalonia or Windows calls here:
// SystemBoost.Account.Tests compiles this file as it is.
using System;
using System.IO;

namespace SystemBoost.App.Services;

public static class ShortcutTarget
{
    /// target: what the shortcut opens ("" = not readable). exe: the program running now.
    /// Velopack keeps the app in <folder>\current and puts a starter with the same name in <folder>: both are this copy.
    public static bool IsThisCopy(string? target, string? exe)
    {
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(exe)) return false;
        if (Same(target, exe)) return true;
        var dir = Path.GetDirectoryName(exe);
        return dir != null && Path.GetFileName(dir).Equals("current", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(dir) is { } root &&
               Same(target, Path.Combine(root, Path.GetFileName(exe)));
    }

    private static bool Same(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }   // not a path
    }
}
