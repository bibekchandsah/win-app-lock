using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Services.FaceLock;

public sealed record FaceLockRemoteUnlockResult(bool Ok, string Message);

/// <summary>
/// Asks the Face Unlock background service to unlock Windows at the lock screen with the saved
/// Face Unlock sign-in. The password stays between the SYSTEM service and LogonUI; AppLock only
/// sends the request and gets an OK or a refusal.
/// </summary>
public static class FaceLockRemoteUnlock
{
    private const string PipeName = "AppLockFaceUnlock";

    public static async Task<FaceLockRemoteUnlockResult> RequestAsync(CancellationToken ct = default)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);

            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(8));
                await pipe.ConnectAsync(connect.Token).ConfigureAwait(false);
            }

            var request = Encoding.UTF8.GetBytes("remote-unlock\n");
            await pipe.WriteAsync(request, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);

            string reply;
            using (var read = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                read.CancelAfter(TimeSpan.FromSeconds(10));
                using var buffer = new MemoryStream();
                var chunk = new byte[256];
                while (true)
                {
                    int count = await pipe.ReadAsync(chunk, read.Token).ConfigureAwait(false);
                    if (count <= 0) break;
                    buffer.Write(chunk, 0, count);
                }
                reply = Encoding.UTF8.GetString(buffer.ToArray());
            }

            var lines = reply.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
            var head = lines.Length > 0 ? lines[0].Trim() : string.Empty;
            if (string.Equals(head, "OK", StringComparison.OrdinalIgnoreCase))
            {
                return new FaceLockRemoteUnlockResult(true,
                    "Unlock sent. The PC unlocks at the lock screen in a moment.");
            }

            var reason = lines.Length > 1 ? string.Join(' ', lines[1..]).Trim() : string.Empty;
            if (reason.Length == 0)
            {
                reason = string.Equals(head, "DENY", StringComparison.OrdinalIgnoreCase)
                    ? "The PC refused the remote unlock."
                    : "Face Unlock did not answer the remote unlock request.";
            }

            return new FaceLockRemoteUnlockResult(false, reason);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new FaceLockRemoteUnlockResult(false,
                "The Face Unlock service did not answer. Make sure Face Unlock is on and the service is running.");
        }
        catch (Exception ex)
        {
            return new FaceLockRemoteUnlockResult(false,
                "Face Unlock is not ready for remote unlock. " + ex.Message);
        }
    }
}
