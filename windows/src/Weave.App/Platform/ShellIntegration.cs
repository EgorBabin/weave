using System.IO;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;
using Weave.Core;

namespace Weave.App.Platform;

/// <summary>
/// "Send to phone" from Explorer: a Send To shortcut (multi-select) and a classic context-menu verb.
/// Both run <c>Weave.exe --send &lt;files&gt;</c>; the new process hands the paths to the running
/// instance over a named pipe. The Windows 11 compact menu needs a packaged IExplorerCommand (MSIX build).
/// </summary>
public static class ShellIntegration
{
    public const string SendArg = "--send";
    private const string PipeName = "Weave.App.Send";
    private const string VerbKey = @"Software\Classes\*\shell\Weave.SendToPhone";

    public static void Register(string menuText)
    {
        var exe = Environment.ProcessPath!;
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(VerbKey))
            {
                key.SetValue("MUIVerb", menuText);
                key.SetValue("Icon", $"\"{exe}\",0");
                key.SetValue("MultiSelectModel", "Player");
                using var cmd = key.CreateSubKey("command");
                cmd.SetValue("", $"\"{exe}\" {SendArg} \"%1\"");
            }

            var sendTo = Environment.GetFolderPath(Environment.SpecialFolder.SendTo);
            var lnk = Path.Combine(sendTo, $"{menuText}.lnk");
            if (!File.Exists(lnk))
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = exe;
                sc.Arguments = SendArg;
                sc.IconLocation = $"{exe},0";
                sc.Save();
            }
        }
        catch (Exception e)
        {
            Log.Warn($"Shell integration failed: {e.Message}");
        }
    }

    /// <summary>Second instance: forwards file paths to the running one. Returns false if nobody listens.</summary>
    public static bool ForwardToRunningInstance(IEnumerable<string> paths)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            pipe.Connect(2000);
            using var w = new StreamWriter(pipe, Encoding.UTF8);
            foreach (var p in paths) w.WriteLine(p);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            return false;
        }
    }

    /// <summary>First instance: receives paths from Explorer launches and batches them (one transfer per burst).</summary>
    public static void Listen(Action<IReadOnlyList<string>> onFiles, CancellationToken ct)
    {
        var batch = new List<string>();
        Timer? flush = null;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(ct);
                    using var r = new StreamReader(server, Encoding.UTF8);
                    while (await r.ReadLineAsync(ct) is { } line)
                        if (File.Exists(line)) lock (batch) batch.Add(line);
                    // Explorer starts one process per file for the context-menu verb; collect for a moment.
                    flush?.Dispose();
                    flush = new Timer(_ =>
                    {
                        string[] files;
                        lock (batch) { files = [.. batch.Distinct()]; batch.Clear(); }
                        if (files.Length > 0) onFiles(files);
                    }, null, 600, Timeout.Infinite);
                }
                catch (OperationCanceledException) { break; }
                catch (IOException e) { Log.Warn($"Send pipe: {e.Message}"); }
            }
        }, ct);
    }
}
