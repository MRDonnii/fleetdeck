using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;

namespace Fleetdeck.Desktop;

/// <summary>
/// Single-instance IPC pr. bruger:
/// - macOS og Linux: Unix domain socket (<c>app.sock</c>)
/// - Windows: Named Pipe (<c>FleetdeckDesktopSingleInstance</c>)
/// </summary>
public static class SingleInstance
{
    public const string WindowsPipeName = "FleetdeckDesktopSingleInstance";
    private static Socket? _unixListener;
    private static CancellationTokenSource? _cts;

    private static string UnixSocketPath =>
        Path.Combine(PlatformHost.Current.RuntimeDir, "app.sock");

    public static bool HandOff(string message)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var client = new NamedPipeClientStream(".", WindowsPipeName, PipeDirection.Out);
                client.Connect(400);
                var data = Encoding.UTF8.GetBytes(message);
                client.Write(data, 0, data.Length);
                client.Flush();
                return true;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        try
        {
            using var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            s.Connect(new UnixDomainSocketEndPoint(UnixSocketPath));
            s.Send(Encoding.UTF8.GetBytes(message));
            return true;
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            return false;
        }
    }

    public static void Listen(Action<string> onMessage)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        if (OperatingSystem.IsWindows())
        {
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            WindowsPipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        await server.WaitForConnectionAsync(ct);
                        var buf = new byte[128];
                        var n = await server.ReadAsync(buf, ct);
                        if (n > 0) onMessage(Encoding.UTF8.GetString(buf, 0, n));
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }, ct);
            return;
        }

        try
        {
            var sockPath = UnixSocketPath;
            Directory.CreateDirectory(Path.GetDirectoryName(sockPath)!);
            if (File.Exists(sockPath)) File.Delete(sockPath);
            var listener = _unixListener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(sockPath));
            listener.Listen(4);
            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        using var c = await listener.AcceptAsync(ct);
                        var buf = new byte[128];
                        var n = await c.ReceiveAsync(buf, SocketFlags.None, ct);
                        if (n > 0) onMessage(Encoding.UTF8.GetString(buf, 0, n));
                    }
                    catch (OperationCanceledException) { return; }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { return; }
                }
            }, ct);
        }
        catch (Exception e) when (e is SocketException or IOException or UnauthorizedAccessException) { }
    }

    public static void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _unixListener?.Dispose(); } catch { }
        _unixListener = null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                if (File.Exists(UnixSocketPath)) File.Delete(UnixSocketPath);
            }
            catch { }
        }
    }
}
