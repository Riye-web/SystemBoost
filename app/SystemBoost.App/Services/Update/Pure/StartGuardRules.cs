// Start guard: notices a version that keeps failing to start after an update and offers to go back.
//
//   at start      OnStart records {version, time, reached=false}; when the version differs from the last one recorded,
//                 the last one becomes Previous (the version to go back to). Coming from a version that kept no
//                 records, BeforeRecords supplies it.
//   main window   MarkReached sets reached=true on this start.
//   crash loop    ShouldOffer: this start is the CrashStarts-th start in a row of this version that has not reached the
//                 main window, all within Window, the version came by an update (a Previous exists and differs), and
//                 the person has not already said no for this version.
// The records hold versions and times only, in <DataDir>\update\starts.json.
using System;
using System.Collections.Generic;
using System.Linq;

namespace SystemBoost.App.Services.Update;

public sealed record StartRecord(string Version, DateTime AtUtc, bool Reached);

public sealed record StartGuardState(List<StartRecord> Starts, string? Current, string? Previous, string? DeclinedFor,
                                     string? RolledBackFrom = null)
{
    public static StartGuardState Fresh => new(new List<StartRecord>(), null, null, null);
}

public static class StartGuardRules
{
    public const int CrashStarts = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    public const int Keep = 20;

    public static StartGuardState OnStart(StartGuardState s, string version, DateTime nowUtc)
    {
        var starts = s.Starts.ToList();
        starts.Add(new StartRecord(version, nowUtc, false));
        if (starts.Count > Keep) starts = starts.Skip(starts.Count - Keep).ToList();
        string? prev = s.Previous;
        if (s.Current != null && !string.Equals(s.Current, version, StringComparison.OrdinalIgnoreCase)) prev = s.Current;
        return s with { Starts = starts, Current = version, Previous = prev };
    }

    /// The version to go back to when no start of an earlier version was recorded: those before 0.9.0 wrote no starts.json,
    /// but the agreement record names the version it was accepted in. An older version there means one of them ran on this PC;
    /// if that exact version is no longer published, the last one before 0.9.0. Nothing recorded: null (a first install).
    public static string? BeforeRecords(string? agreedIn, string version)
    {
        if (!AppVersionOrder.IsValid(agreedIn) || AppVersionOrder.Compare(agreedIn, version) >= 0) return null;
        var v = UpdateKeys.BeforeSigning.ContainsKey(agreedIn!) ? agreedIn! : UpdateKeys.LastUnsigned;
        return AppVersionOrder.Compare(v, version) < 0 ? v : null;
    }

    public static StartGuardState MarkReached(StartGuardState s, string version)
    {
        var starts = s.Starts.ToList();
        int i = starts.Count - 1;   // this start is the last record
        if (i >= 0 && string.Equals(starts[i].Version, version, StringComparison.OrdinalIgnoreCase))
            starts[i] = starts[i] with { Reached = true };
        return s with { Starts = starts };
    }

    /// Call after OnStart: the last CrashStarts records are this version, none reached the main window, the first of
    /// them no more than Window before now.
    public static bool CrashLoop(StartGuardState s, string version, DateTime nowUtc)
    {
        if (s.Starts.Count < CrashStarts) return false;
        var last = s.Starts.Skip(s.Starts.Count - CrashStarts).ToList();
        if (last.Any(r => r.Reached || !string.Equals(r.Version, version, StringComparison.OrdinalIgnoreCase))) return false;
        var first = last[0].AtUtc;
        return nowUtc >= first && nowUtc - first <= Window;
    }

    public static string? RollbackTarget(StartGuardState s, string version) =>
        s.Previous != null && !string.Equals(s.Previous, version, StringComparison.OrdinalIgnoreCase)
        && AppVersionOrder.IsValid(s.Previous) ? s.Previous : null;

    public static bool ShouldOffer(StartGuardState s, string version, DateTime nowUtc) =>
        CrashLoop(s, version, nowUtc) && RollbackTarget(s, version) != null
        && !string.Equals(s.DeclinedFor, version, StringComparison.OrdinalIgnoreCase);

    public static StartGuardState Declined(StartGuardState s, string version) => s with { DeclinedFor = version };
}
