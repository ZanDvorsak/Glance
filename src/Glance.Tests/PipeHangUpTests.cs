using System.IO.Pipes;
using System.Text;
using Glance.Core.Control;

namespace Glance.Tests;

/// <summary>
/// A pipe client that gives up waiting for a reply must really stop waiting (fix-ci-flaky-tests). A pipe opened without
/// <see cref="PipeOptions.Asynchronous"/> reads synchronously: <c>ReadLineAsync()</c> without a token runs a blocking read on a
/// thread-pool thread that closing the pipe does not end, so the thread stays blocked, and the connection open, until the
/// other end writes. The server here never writes, so only a client that cancels its read hangs up.
/// </summary>
public class PipeHangUpTests
{
    private static string PipeName() => "glance-test-" + Guid.NewGuid().ToString("N");   // never a real pipe name

    /// <summary>Waits until the client end of <paramref name="server"/> is closed: a read then returns 0 bytes (or the pipe breaks).</summary>
    private static async Task<bool> ClientHungUp(NamedPipeServerStream server)
    {
        var buffer = new byte[256];
        using var giveUp = new CancellationTokenSource(TestWait.Generous);
        try
        {
            while (await server.ReadAsync(buffer, giveUp.Token) > 0) { }
            return true;
        }
        catch (IOException) { return true; }
        catch (OperationCanceledException) { return false; }
    }

    [Fact]
    public async Task The_control_client_hangs_up_when_the_tray_does_not_answer_in_time()
    {
        var name = PipeName();
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var connected = server.WaitForConnectionAsync();

        var send = Task.Run(() => ControlPipeClient.Send(name, ControlCommand.Status, 5000, 300));

        // a tray that reads the command and then never answers (its lock is held, say); it has to read, because a pipe
        // without a buffer completes the client's write only when the other end reads it
        await connected.WaitAsync(TestWait.Generous);
        using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
        Assert.Equal(ControlCommand.Status.Encode(), await reader.ReadLineAsync().WaitAsync(TestWait.Generous));
        Assert.True(await Task.WhenAny(send, Task.Delay(TestWait.Generous)) == send, "Send did not return although its reply timeout ran out");
        Assert.Null(await send);

        // before: Send returned, but its read kept running on a pool thread and kept the connection open until the tray
        // answered, holding one of the tray's four connections (and, on CI, one of the few pool threads)
        Assert.True(await ClientHungUp(server), "the client kept the connection open after it gave up");
    }
}
