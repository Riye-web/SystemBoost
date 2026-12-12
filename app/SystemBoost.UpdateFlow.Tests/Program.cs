// dotnet run --project app/SystemBoost.UpdateFlow.Tests -c Release  ->  exit code 1 when a check fails.
// One program, three parts: the tests (Entry.Main, Tests.cs), the app they start (SB_FLOW_DO is set: the app's own
// Program.Main with Scenario.Window as its window) and Update.exe (a copy under that name: notes its arguments).
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemBoost.App.Services;
using SystemBoost.App.Services.Update;

namespace SystemBoost.UpdateFlow.Tests;

internal static class Entry
{
    private static int Main(string[] args)
    {
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "Update", StringComparison.OrdinalIgnoreCase))
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "update-calls.txt"), string.Join("|", args) + "\n");
            return 0;
        }
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        if (Environment.GetEnvironmentVariable("SB_FLOW_DO") == null) return Tests.Run();
        if (Environment.GetEnvironmentVariable("SB_FLOW_GITHUB") is { Length: > 0 } g) Updater.GitHubRepos = g.Split(' ');
        StartGuard.Ask = text => { Console.WriteLine("ASKED " + text.Replace("\n", " ")); return Environment.GetEnvironmentVariable("SB_FLOW_ANSWER") == "yes"; };
        StartGuard.Tell = text => Console.WriteLine("TOLD " + text.Replace("\n", " "));
        SystemBoost.App.Program.Main(args);
        return 0;
    }
}

internal static class Scenario
{
    public static int Window()
    {
        var what = Environment.GetEnvironmentVariable("SB_FLOW_DO")!;
        if (what == "crash") Environment.Exit(3);   // before the main window opens
        StartGuard.Reached();                       // App.axaml.cs: main.Opened
        if (what is "check" or "background") Updater.CheckAndDownloadAsync(userAsked: what == "check").Wait();
        if (what == "target") Console.WriteLine("TARGET " + Updater.RollbackTarget());
        if (what.StartsWith("rollback ")) Console.WriteLine("ROLLBACK " + Updater.RollbackAsync(what[9..], "test").Result);
        Console.WriteLine("STATE " + JsonSerializer.Serialize(new { State = Updater.State.ToString(), Version = Updater.NewVersion, Updater.Error }));
        Updater.ApplyOnExit();                      // MainWindow.Shutdown
        return 0;
    }
}
