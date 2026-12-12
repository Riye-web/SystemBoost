// Ends an engine process this app started: asks it to quit, then ends it by its own handle. In a file of its own with
// no other dependency so app/SystemBoost.GameCompat.Tests can run it against a process that will not quit.
using System;
using System.ComponentModel;
using System.Diagnostics;

namespace SystemBoost.App.Services;

public static class EngineEnd
{
    /// Disposes p. Exited has been raised before this returns, also for an engine that had to be ended: a Process
    /// disposed right after Kill never raises it, and Exited is what puts the cursor and the game's frame limit back.
    public static void Stop(Process p, Action quit, int waitMs = 2000)
    {
        try
        {
            if (!p.HasExited)
            {
                quit();
                if (!p.WaitForExit(waitMs))
                {
                    p.Kill();
                    p.WaitForExit(waitMs);   // raises Exited
                }
            }
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }   // ending already
        p.Dispose();
    }
}
