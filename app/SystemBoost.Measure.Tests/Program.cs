// 실제 게임 측정 tests. dotnet run --project app/SystemBoost.Measure.Tests -c Release  ->  exit code 1 when a check fails.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SystemBoost.App.Services.Measure;

namespace SystemBoost.Measure.Tests;

internal sealed class CheckFailed : Exception
{
    public CheckFailed(string message) : base(message) { }
}

internal static class T
{
    public static int Passed, Failed;

    public static void Test(string name, Action body)
    {
        try { body(); Passed++; Console.WriteLine("ok    " + name); }
        catch (Exception e) { Failed++; Console.WriteLine("FAIL  " + name + ": " + e.Message); }
    }

    public static void Check(bool ok, string what) { if (!ok) throw new CheckFailed(what); }

    public static void Equal<TV>(TV expected, TV actual, string what)
    {
        if (!EqualityComparer<TV>.Default.Equals(expected, actual)) throw new CheckFailed($"{what}: expected {expected}, got {actual}");
    }

    public static void Near(double expected, double? actual, double tol, string what)
    {
        if (actual is not double a || Math.Abs(a - expected) > tol) throw new CheckFailed($"{what}: expected {expected}, got {actual?.ToString() ?? "null"}");
    }
}

internal static class Program
{
    private static int Main()
    {
        StatsTests.Run();
        SessionTests.Run();
        BenchTests.Run();
        MatrixTests.Run();
        OverviewTests.Run();
        OwnWindowsTests.Run();
        Console.WriteLine($"{T.Passed} passed, {T.Failed} failed");
        return T.Failed == 0 ? 0 : 1;
    }
}
