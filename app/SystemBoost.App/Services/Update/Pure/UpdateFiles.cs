// The update system's files under <DataDir>\update (settings and user data are elsewhere and never touched):
//   starts.json        StartGuardState (versions and times of the last starts)
//   flags.json         the last valid remote-switch envelope, exactly as received (checked again at every start)
//   flags-state.json   ETag, last check, highest revision accepted
//   history.log        one JSON line per event (checks, refusals, rollbacks), the last HistoryKeep kept
// Every write goes to a temporary file first and then replaces the old one.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SystemBoost.App.Services.Update;

public sealed class UpdateFiles
{
    public const int HistoryKeep = 300;
    // Korean stays readable in history.log (the default writer escapes every non-ASCII letter)
    private static readonly JsonSerializerOptions LogJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };   // a local text file, never HTML
    public string Dir { get; }
    public UpdateFiles(string dir) { Dir = dir; }

    private string P(string name) => Path.Combine(Dir, name);

    public T? Load<T>(string name) where T : class
    {
        try { return File.Exists(P(name)) ? JsonSerializer.Deserialize<T>(File.ReadAllText(P(name))) : null; }
        catch (Exception) { return null; }
    }

    public void Save<T>(string name, T value) => WriteAtomic(P(name), JsonSerializer.Serialize(value));

    public string? ReadText(string name)
    {
        try { return File.Exists(P(name)) ? File.ReadAllText(P(name)) : null; } catch (Exception) { return null; }
    }

    public void WriteText(string name, string text) => WriteAtomic(P(name), text);

    public void Log(string kind, string message)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var line = JsonSerializer.Serialize(new { at = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"), kind, message }, LogJson);
            var file = P("history.log");
            var lines = File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Length > 0).ToList() : new List<string>();
            lines.Add(line);
            WriteAtomic(file, string.Join("\n", lines.Skip(Math.Max(0, lines.Count - HistoryKeep))) + "\n");
        }
        catch (Exception) { }
    }

    public IReadOnlyList<string> History()
    {
        try { var f = P("history.log"); return File.Exists(f) ? File.ReadAllLines(f).Where(l => l.Length > 0).ToList() : new List<string>(); }
        catch (Exception) { return new List<string>(); }
    }

    /// The switches to use at start: the kept envelope when it still verifies, else none.
    public (FlagSet set, string log) LoadFlags(string publicKey, string appVersion)
    {
        var text = ReadText("flags.json");
        if (text == null) return (FlagSet.Empty, "");
        var res = FlagsUpdate.Evaluate(text, 0, 0, publicKey, appVersion);
        if (res.Accepted) return (res.Set!, "");
        return (FlagSet.Empty, "저장된 원격 설정을 쓰지 않았어요: " + res.Message);
    }

    private void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }
}
