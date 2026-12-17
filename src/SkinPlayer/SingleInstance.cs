using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SkinPlayer;

/// <summary>
/// One SMP at a time (for the same program file and data folder). Starting it again, or choosing something from the
/// taskbar button's right-click list, tells the one already running what to do. It must answer: one that hangs or is
/// closing doesn't keep a new one from starting.
/// </summary>
static class SingleInstance
{
    static string PipeName => "SkinPlayer-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((Environment.ProcessPath + "|" + Log.Folder).ToLowerInvariant())))[..16];
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);

    /// <summary>True when a running SMP did it.</summary>
    public static bool Tell(string what)
    {
        try
        {
            using var p = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            p.Connect(400); AllowSetForegroundWindow(-1); // the click was on us: pass on the right to come to the front
            var ask = Task.Run(async () =>
            {
                await p.WriteAsync(Encoding.UTF8.GetBytes(what + "\n")); await p.FlushAsync();
                using var r = new StreamReader(p, leaveOpen: true); return await r.ReadLineAsync();
            });
            return ask.Wait(4000) && ask.Result == "ok";
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or AggregateException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Listens for the next ones. <paramref name="handle"/> says whether it could be done.</summary>
    public static async void Listen(Func<string, Task<bool>> handle)
    {
        while (true)
        {
            try
            {
                using var p = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                await p.WaitForConnectionAsync().ConfigureAwait(false);
                using var stop = new CancellationTokenSource(3000); using var r = new StreamReader(p, leaveOpen: true);
                var what = await r.ReadLineAsync(stop.Token).ConfigureAwait(false); bool ok = what != null && await handle(what).ConfigureAwait(false);
                await p.WriteAsync(Encoding.UTF8.GetBytes(ok ? "ok\n" : "no\n")).ConfigureAwait(false); await p.FlushAsync().ConfigureAwait(false);
                p.WaitForPipeDrain();
            }
            catch (Exception ex) { Log.Write("second start: " + ex.Message); await Task.Delay(500).ConfigureAwait(false); }
        }
    }
}
