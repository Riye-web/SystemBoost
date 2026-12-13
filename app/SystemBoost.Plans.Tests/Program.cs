// Plans and status tests. dotnet run --project app/SystemBoost.Plans.Tests -c Release  ->  exit code 1 when a check fails.
//   -- --markdown   prints the free vs paid comparison from PlanMatrix and PlanRules instead.
using System;
using System.Collections.Generic;
using System.IO;

namespace SystemBoost.Plans.Tests;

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

    /// app/SystemBoost.App, found upwards from the test's output folder (source checks read the app's files).
    public static string AppDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "SystemBoost.App");
            if (File.Exists(Path.Combine(p, "SystemBoost.App.csproj"))) return p;
        }
        throw new CheckFailed("app/SystemBoost.App not found");
    }
}

internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length > 0 && args[0] is "--markdown" or "markdown") { Console.Write(PlanTests.Markdown()); return 0; }
        PlanTests.Run();
        FgPlanTests.Run();
        HelperTests.Run();
        SupportTests.Run();
        Console.WriteLine($"{T.Passed} passed, {T.Failed} failed");
        return T.Failed == 0 ? 0 : 1;
    }
}
