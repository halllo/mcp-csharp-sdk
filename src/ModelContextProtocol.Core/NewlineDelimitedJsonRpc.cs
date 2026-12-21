using ModelContextProtocol.Protocol;
using System.Net.ServerSentEvents;
using System.Text.Json;

namespace ModelContextProtocol;

/// <summary>Writes JSON-RPC messages as newline-delimited JSON, as the stdio and stream transports use.</summary>
internal static class NewlineDelimitedJsonRpc
{
    /// <summary>
    /// Writes <paramref name="message"/> and its terminating newline to <paramref name="stream"/> in a single write.
    /// </summary>
    /// <remarks>
    /// The message and its newline must not be split into separate writes that each observe
    /// <paramref name="cancellationToken"/>. Many streams check the token only when a write starts (for example the
    /// synchronous <see cref="FileStream"/> behind a .NET Framework process's standard input), so a write can complete
    /// after the token is canceled. A newline write that then observes the cancellation would leave the message
    /// unterminated, and the peer would read it and the next message as one unparseable line.
    /// </remarks>
    public static async Task WriteMessageAsync(Stream stream, JsonRpcMessage message, CancellationToken cancellationToken)
    {
        using var buffer = new PooledByteBufferWriter();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            JsonSerializer.Serialize(writer, message, McpJsonUtilities.JsonContext.Default.JsonRpcMessage);
        }

        buffer.GetSpan(1)[0] = (byte)'\n';
        buffer.Advance(1);

        await stream.WriteAsync(buffer.WrittenMemory, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
