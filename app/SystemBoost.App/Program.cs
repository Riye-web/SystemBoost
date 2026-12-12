using Avalonia;
using System;

namespace SystemBoost.App;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // Must run first: handles install / update / uninstall hooks of the Velopack installer and exits
        // early when it was started for one of them. Does nothing in Steam or dev builds.
        var velopack = Velopack.VelopackApp.Build();
        if (OperatingSystem.IsWindows())
            velopack.OnBeforeUninstallFastCallback(_ =>
            {
                Services.FrameGenEngine.RestoreDriverSettings();   // first: no prompt, at most 10 s
                Services.WindowsBoostBackend.RestoreUserSettings();
            });
        velopack.Run();
        // A version that keeps failing to start after an update: offer the previous one (Services/Update/StartGuard.cs).
        // Before the window is built, so a failure there is still caught. App.axaml.cs calls Reached.
        if (OperatingSystem.IsWindows())
        {
            Services.Update.StartGuard.AtStart();
            Services.Update.StartGuard.SimulateCrashIfAsked();
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
