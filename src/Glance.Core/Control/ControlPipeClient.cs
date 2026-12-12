using System.IO.Pipes;
using System.Text;

namespace Glance.Core.Control;

/// <summary>Sends one <see cref="ControlCommand"/> over the tray app's control pipe and waits for the one-line reply.</summary>
public static class ControlPipeClient
{
    /// <summary>How long to wait for the runner to accept the connection.</summary>
    public const int ConnectTimeoutMs = 800;

    /// <summary>How the editor connects to its tray app: only to a pipe its own user serves.</summary>
    public const PipeOptions Options = PipeOptions.CurrentUserOnly;

    /// <summary>How long to wait for the reply to a short command (the editor calls some of these from the UI thread).</summary>
    public const int ReplyTimeoutMs = 800;

    /// <summary>
    /// LIVE gets a longer reply timeout than its connect timeout: the runner may hold its lock for about 2 s while it
    /// reopens the display, and it still applies the theme afterwards. Giving up earlier reported a failure that was not one.
    /// </summary>
    public const int LiveConnectTimeoutMs = 1000, LiveReplyTimeoutMs = 5000;

    /// <summary>Returns the reply, or null if the runner could not be reached or did not answer in time.</summary>
    public static string? Send(string pipeName, ControlCommand command) =>
        command.Verb == ControlVerb.Live
            ? Send(pipeName, command.Encode(), LiveConnectTimeoutMs, LiveReplyTimeoutMs)
            : Send(pipeName, command.Encode(), ConnectTimeoutMs, ReplyTimeoutMs);

    /// <summary>Tests: the same exchange with their own timeouts (generous ones, where the test is about the reply and not the timeout).</summary>
    internal static string? Send(string pipeName, ControlCommand command, int connectTimeoutMs, int replyTimeoutMs) =>
        Send(pipeName, command.Encode(), connectTimeoutMs, replyTimeoutMs);

    /// <summary>A last-resort bound on top of the reply timeout, in case cancelling the read does not complete.</summary>
    private const int CancelGraceMs = 1000;

    private static string? Send(string pipeName, string line, int connectTimeoutMs, int replyTimeoutMs)
    {
        try
        {
            // CurrentUserOnly: .NET checks that this user owns the server end, so another account that took the name gets nothing.
            // Anonymous: whoever serves the pipe can never act as this user (ImpersonateNamedPipeClient).
            // Asynchronous, and the read gets a token: only then does the reply timeout end the read. With a synchronous pipe the read
            // kept blocking a pool thread after Send gave up, and kept the connection (one of the tray's four) open until the tray answered.
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, Options | PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Anonymous);
            pipe.Connect(connectTimeoutMs);
            // No StreamWriter, and the reader leaves the pipe open: disposing a StreamWriter flushes the pipe, which throws once
            // the pipe is closed (by the reader) or broken (by the runner), and the catch below then turned every reply into null.
            pipe.Write(new UTF8Encoding(false).GetBytes(line + "\n"));
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            using var giveUp = new CancellationTokenSource(replyTimeoutMs);
            var task = reader.ReadLineAsync(giveUp.Token).AsTask();
            task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);   // observed when given up on
            return task.Wait(replyTimeoutMs + CancelGraceMs) ? task.Result : null;   // sync-wait: Result only after the bounded Wait; the BCL read never needs the caller
        }
        catch { return null; }
    }
}
