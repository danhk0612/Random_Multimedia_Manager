using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Lifecycle;

internal enum FolderReply : byte { Accepted, Busy, Hidden, Invalid }

// Stable command identifiers for the local pipe. Legacy clients send only a directory path.
internal enum LaunchAction : byte
{
    Manager = 0, RandomFolder = 1, Player = 2, AddFolder = 3, OpenFile = 4,
    RandomFileFolder = 5, ManageFile = 6, AddFileFolder = 7, FavoriteFile = 8,
    ExcludeForPeriod = 9, ExcludeFile = 10
}

internal sealed record LaunchRequest(LaunchAction Action, WindowsPath? Target = null)
{
    internal static LaunchRequest Parse(string[] args, bool playerEntry = false)
    {
        if (args.Length == 0) return new(playerEntry ? LaunchAction.Player : LaunchAction.Manager);
        if (args is ["--player"]) return new(LaunchAction.Player);
        if (playerEntry && args.Length == 1) return WithPath(LaunchAction.OpenFile, args[0]);
        if (args.Length != 2) throw new ArgumentException("폴더나 파일 하나를 선택하세요.");
        return WithPath(args[0] switch
        {
            "--random-folder" => LaunchAction.RandomFolder,
            "--add-folder" => LaunchAction.AddFolder,
            "--open-file" => LaunchAction.OpenFile,
            "--random-file-folder" => LaunchAction.RandomFileFolder,
            "--manage-file" => LaunchAction.ManageFile,
            "--add-file-folder" => LaunchAction.AddFileFolder,
            "--favorite-file" => LaunchAction.FavoriteFile,
            "--exclude-for-period" => LaunchAction.ExcludeForPeriod,
            "--exclude-file" => LaunchAction.ExcludeFile,
            _ => throw new ArgumentException("지원하지 않는 명령입니다.")
        }, args[1]);
    }

    internal static LaunchRequest WithPath(LaunchAction action, string path)
    {
        if (path.Length > 32767 || !Enum.IsDefined(action) || action is LaunchAction.Manager or LaunchAction.Player)
            throw new ArgumentException("파일이나 폴더 요청을 확인하세요.");
        var target = WindowsPath.Normalize(path);
        if (action is not (LaunchAction.RandomFolder or LaunchAction.AddFolder) &&
            !Scanning.LibraryScanner.TargetExtensions.Contains(Path.GetExtension(target.Path), StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("지원하는 만화 압축 파일이나 영상을 선택하세요.");
        return new(action, target);
    }
}

// A second launch must not open the same database or create another set of global keys.
// A zero-length request only activates the running instance.
internal sealed class FolderLaunch : IDisposable
{
    private const int MaxBytes = 32767 * 4 + 2;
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

    // Empty and unprefixed frames retain the original manager and random-folder protocol.
    // A leading NUL cannot appear in a normalized Windows path.
    private static byte[] Encode(LaunchRequest request)
    {
        if (request.Action == LaunchAction.Manager) return [];
        byte[] path = request.Target is null ? [] : Utf8.GetBytes(request.Target.Path);
        return request.Action == LaunchAction.RandomFolder ? path : [0, (byte)request.Action, .. path];
    }

    private static LaunchRequest Decode(byte[] body)
    {
        if (body.Length == 0) return new(LaunchAction.Manager);
        if (body[0] != 0) return LaunchRequest.WithPath(LaunchAction.RandomFolder, Utf8.GetString(body));
        if (body.Length < 2) throw new ArgumentException("실행 명령이 없습니다.");
        var action = (LaunchAction)body[1];
        if (action == LaunchAction.Player && body.Length == 2) return new(action);
        return LaunchRequest.WithPath(action, Utf8.GetString(body.AsSpan(2)));
    }

    internal FolderLaunch(string channel)
    {
        server = new NamedPipeServerStream(channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
    }

    internal static async Task<FolderReply> SendAsync(string channel, LaunchRequest request)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".", channel, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(timeout.Token);
        var path = Encode(request);
        await client.WriteAsync(BitConverter.GetBytes(path.Length), timeout.Token);
        if (path.Length != 0) await client.WriteAsync(path, timeout.Token);
        byte[] response = new byte[1];
        await client.ReadExactlyAsync(response, timeout.Token);
        return (FolderReply)response[0];
    }

    // Start on the WPF dispatcher so admission, privacy and close checks run on the UI thread.
    internal async Task ListenAsync(Func<LaunchRequest, FolderReply> receive)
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
                    reply = receive(Decode(body));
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
