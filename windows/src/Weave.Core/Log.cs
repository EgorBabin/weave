using System.Diagnostics;

namespace Weave.Core;

/// <summary>Minimal file logger: %LOCALAPPDATA%\Weave\logs\weave.log, rotated at 2 MB.</summary>
public static class Log
{
    private static readonly Lock Sync = new();
    private static string? _path;

    public static void Init(string directory)
    {
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, "weave.log");
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length > 2 * 1024 * 1024)
                File.Move(_path, _path + ".1", overwrite: true);
        }
        catch (IOException) { }
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? e = null) => Write("ERROR", e is null ? msg : $"{msg}: {e}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {msg}";
        Debug.WriteLine(line);
        if (_path is null) return;
        lock (Sync)
        {
            try { File.AppendAllText(_path, line + Environment.NewLine); }
            catch (IOException) { }
        }
    }
}
