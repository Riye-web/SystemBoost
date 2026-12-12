// Update system tests. dotnet run --project app/SystemBoost.Update.Tests -c Release  ->  exit code 1 when a check fails.
using System;
using System.Collections.Generic;

namespace SystemBoost.Update.Tests;

internal sealed class CheckFailed : Exception
{
    public CheckFailed(string message) : base(message) { }
}

internal static class T
{
    public static int Passed, Failed, Skipped;

    public static void Test(string name, Action body)
    {
        try { body(); Passed++; Console.WriteLine("ok    " + name); }
        catch (Exception e) { Failed++; Console.WriteLine("FAIL  " + name + ": " + e.Message); }
    }

    public static void Skip(string name, string why) { Skipped++; Console.WriteLine($"skip  {name}: {why}"); }

    public static void Check(bool ok, string what) { if (!ok) throw new CheckFailed(what); }

    public static void Equal<TV>(TV expected, TV actual, string what)
    {
        if (!EqualityComparer<TV>.Default.Equals(expected, actual)) throw new CheckFailed($"{what}: expected {expected}, got {actual}");
    }
}

internal static class Program
{
    private static int Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        VersionTests.Run();
        ChannelTests.Run();
        ManifestTests.Run();
        StartGuardTests.Run();
        FlagsTests.Run();
        AuthenticodeTests.Run();
        Console.WriteLine($"{T.Passed} passed, {T.Failed} failed" + (T.Skipped > 0 ? $", {T.Skipped} skipped" : ""));
        return T.Failed == 0 ? 0 : 1;
    }
}
