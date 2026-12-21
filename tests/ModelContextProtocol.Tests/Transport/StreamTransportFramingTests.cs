using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ModelContextProtocol.Tests.Utils;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;

namespace ModelContextProtocol.Tests.Transport;

/// <summary>
/// A send canceled while its write is still pending must not leave a partial line behind: the peer would read that
/// message and the next one as a single unparseable line, and never answer the second.
/// </summary>
public class StreamTransportFramingTests(ITestOutputHelper testOutputHelper) : LoggedTest(testOutputHelper)
{
    [Fact]
    public async Task ClientSend_CanceledWhileWritePending_KeepsEachMessageOnItsOwnLine()
    {
        var serverInput = new GatedFirstWriteStream();
        var transport = new StreamClientTransport(serverInput, new Pipe().Reader.AsStream(), LoggerFactory);
        await using var session = await transport.ConnectAsync(TestContext.Current.CancellationToken);

        await SendCanceledThenNormalAsync(serverInput, session.SendMessageAsync);

        AssertOneMessagePerLine(serverInput.GetWrittenText());
    }

    [Fact]
    public async Task ServerSend_CanceledWhileWritePending_KeepsEachMessageOnItsOwnLine()
    {
        var output = new GatedFirstWriteStream();
        await using var transport = new StreamServerTransport(new Pipe().Reader.AsStream(), output, loggerFactory: LoggerFactory);

        await SendCanceledThenNormalAsync(output, transport.SendMessageAsync);

        AssertOneMessagePerLine(output.GetWrittenText());
    }

    private static async Task SendCanceledThenNormalAsync(
        GatedFirstWriteStream stream, Func<JsonRpcMessage, CancellationToken, Task> send)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // Start the first send, cancel it while its write is pending, then let the write finish, as a stream that
        // checks the token only when a write starts does.
        Task first = send(new JsonRpcRequest { Id = new RequestId(1), Method = "first" }, cts.Token);
        await stream.FirstWriteStarted.WaitAsync(TestContext.Current.CancellationToken);
        cts.Cancel();
        stream.ReleaseFirstWrite();

        // Whether the canceled send reports the cancellation doesn't matter here; what reached the stream does.
        try { await first; } catch (OperationCanceledException) { } catch (IOException) { }

        await send(new JsonRpcRequest { Id = new RequestId(2), Method = "second" }, TestContext.Current.CancellationToken);
    }

    private static void AssertOneMessagePerLine(string written)
    {
        Assert.EndsWith("\n", written);
        string[] lines = written.Split(['\n'], StringSplitOptions.RemoveEmptyEntries);

        // Each line must parse on its own as a single JSON-RPC message; concatenated messages don't.
        var methods = lines.Select(line => JsonNode.Parse(line)!["method"]!.GetValue<string>()).ToArray();
        Assert.Equal(["first", "second"], methods);
    }

    /// <summary>
    /// A write-only stream whose first write checks the token only on entry, then waits until the test releases it.
    /// </summary>
    private sealed class GatedFirstWriteStream : Stream
    {
        private readonly TaskCompletionSource<bool> _firstWriteStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _releaseFirstWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly MemoryStream _written = new();
        private int _writes;

        public Task FirstWriteStarted => _firstWriteStarted.Task;

        public void ReleaseFirstWrite() => _releaseFirstWrite.TrySetResult(true);

        public string GetWrittenText()
        {
            lock (_written)
            {
                return Encoding.UTF8.GetString(_written.ToArray());
            }
        }

        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Interlocked.Increment(ref _writes) == 1)
            {
                _firstWriteStarted.TrySetResult(true);
                await _releaseFirstWrite.Task.ConfigureAwait(false);
            }

            lock (_written)
            {
                _written.Write(buffer, offset, count);
            }
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
