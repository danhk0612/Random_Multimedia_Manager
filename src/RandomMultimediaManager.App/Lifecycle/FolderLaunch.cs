using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Lifecycle;

internal enum FolderReply : byte { Accepted, Busy, Hidden, Invalid }

// A second launch must not open the same database or create another set of global keys.
// A zero-length request only activates the running instance.
internal sealed class FolderLaunch : IDisposable
{
    internal const string Option = "--random-folder";
    private const int MaxBytes = 32767 * 4;
    private readonly NamedPipeServerStream server;
    private readonly CancellationTokenSource stop = new();
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string Channel
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            using var process = Process.GetCurrentProcess();
            return $"RandomMultimediaManager-{user.User!.Value}-{process.SessionId}";
        }
    }

    internal static WindowsPath? Parse(string[] args)
    {
        if (args.Length == 0 || args[0] != Option) return null;
        if (args.Length != 2 || args[1].Length > 32767) throw new ArgumentException("폴더 하나를 선택하세요.");
        return WindowsPath.Normalize(args[1]);
    }

    internal FolderLaunch(string channel)
    {
        server = new NamedPipeServerStream(channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
    }

    internal static async Task<FolderReply> SendAsync(string channel, WindowsPath? folder)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".", channel, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(timeout.Token);
        var path = folder is null ? Array.Empty<byte>() : Utf8.GetBytes(folder.Path);
        await client.WriteAsync(BitConverter.GetBytes(path.Length), timeout.Token);
        if (path.Length != 0) await client.WriteAsync(path, timeout.Token);
        byte[] response = new byte[1];
        await client.ReadExactlyAsync(response, timeout.Token);
        return (FolderReply)response[0];
    }

    // Start on the WPF dispatcher so admission, privacy and close checks run on the UI thread.
    internal async Task ListenAsync(Func<WindowsPath?, FolderReply> receive)
    {
        var token = stop.Token;
        while (!token.IsCancellationRequested)
        {
            bool connected = false;
            try
            {
                await server.WaitForConnectionAsync(token);
                connected = true;
                using var client = CancellationTokenSource.CreateLinkedTokenSource(token);
                client.CancelAfter(TimeSpan.FromSeconds(5));
                byte[] header = new byte[4];
                await server.ReadExactlyAsync(header, client.Token);
                int length = BitConverter.ToInt32(header);
                if (length is < 0 or > MaxBytes) continue;
                byte[] body = new byte[length];
                await server.ReadExactlyAsync(body, client.Token);
                client.Token.ThrowIfCancellationRequested();
                FolderReply reply;
                try
                {
                    var path = length == 0 ? null : Parse([Option, Utf8.GetString(body)]);
                    reply = receive(path);
                }
                catch (ArgumentException) { reply = FolderReply.Invalid; }
                await server.WriteAsync(new byte[] { (byte)reply }, client.Token);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) when (token.IsCancellationRequested) { return; }
            catch (IOException) { /* A launcher exited before the reply. Keep accepting requests. */ }
            finally
            {
                // IsConnected can already be false after a truncated request.
                if (connected && !token.IsCancellationRequested) server.Disconnect();
            }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        server.Dispose();
        stop.Dispose();
    }
}
