// The parts of the app that are not under test, as small as Program.cs, Updater.cs and StartGuard.cs need them.
// Avalonia's "window" is Scenario.Window: what the app would do once its main window is open.
using System;

namespace Avalonia
{
    public class Application { }

    public sealed class AppBuilder
    {
        public static AppBuilder Configure<T>() where T : Application, new() => new();
        public AppBuilder UsePlatformDetect() => this;
        public AppBuilder LogToTrace() => this;
        public int StartWithClassicDesktopLifetime(string[] args) => SystemBoost.UpdateFlow.Tests.Scenario.Window();
    }
}

namespace Avalonia.Threading
{
    public sealed class Dispatcher
    {
        public static Dispatcher UIThread { get; } = new();
        public void Post(Action a) => a();
    }
}

namespace SystemBoost.App
{
    public sealed class App : Avalonia.Application { }
}

namespace SystemBoost.App.Services
{
    public static class Platform { public static string DataDir => Environment.GetEnvironmentVariable("SB_FLOW_DATA")!; }
    public static class FrameGenEngine { public static void RestoreDriverSettings() { } }
    public static class WindowsBoostBackend { public static void RestoreUserSettings() { } }
}

namespace SystemBoost.App.Services.Update
{
    public static class RemoteSwitches { public static FlagView View => FlagView.None; }
}
