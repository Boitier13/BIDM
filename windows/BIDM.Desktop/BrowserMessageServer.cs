using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;

namespace BDM.Desktop;

public sealed record BrowserBridgeRequest(int Version, string Type, string Source, List<string> Urls);
public sealed record BrowserBridgeReply(string Type, bool Accepted, string Message);

/// <summary>Per-user named-pipe endpoint for the installed browser Native Messaging host.</summary>
public sealed class BrowserMessageServer : IAsyncDisposable
{
    public const string PipeName = "BDM.BrowserBridge.v1";
    private const int MaximumMessageBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<BrowserBridgeRequest, CancellationToken, Task<BrowserBridgeReply>> _handler;
    private readonly CancellationTokenSource _stop = new();
    private Task? _serverTask;

    public BrowserMessageServer(Func<BrowserBridgeRequest, CancellationToken, Task<BrowserBridgeReply>> handler) =>
        _handler = handler;

    public void Start()
    {
        if (_serverTask is not null) return;
        _serverTask = Task.Run(() => RunAsync(_stop.Token));
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    65_536,
                    65_536);
                await pipe.WaitForConnectionAsync(cancellationToken);
                var requestBytes = await ReadFrameAsync(pipe, cancellationToken);
                BrowserBridgeReply reply;
                try
                {
                    var request = JsonSerializer.Deserialize<BrowserBridgeRequest>(requestBytes, JsonOptions);
                    reply = request is null
                        ? Rejected("Requête navigateur invalide.")
                        : await _handler(request, cancellationToken);
                }
                catch (JsonException)
                {
                    reply = Rejected("Requête navigateur invalide.");
                }
                catch (Exception)
                {
                    // Keep the bridge alive and avoid forwarding exception details to browser clients.
                    reply = Rejected("BDM n’a pas pu traiter la demande navigateur.");
                }
                await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(reply, JsonOptions), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (InvalidDataException)
            {
                // Reject malformed/oversized frames but keep the single-instance bridge alive.
            }
            catch (IOException)
            {
                // A browser host may disconnect mid-message; never log request content.
            }
            catch (UnauthorizedAccessException)
            {
                // Another Windows identity is not permitted to use the current-user pipe.
            }
        }
    }

    private static BrowserBridgeReply Rejected(string message) => new("rejected", false, message);

    private static async Task<byte[]> ReadFrameAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await ReadExactlyAsync(stream, header, cancellationToken);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 2 or > MaximumMessageBytes) throw new InvalidDataException();
        var body = new byte[length];
        await ReadExactlyAsync(stream, body, cancellationToken);
        return body;
    }

    private static async Task WriteFrameAsync(Stream stream, byte[] body, CancellationToken cancellationToken)
    {
        if (body.Length > MaximumMessageBytes) throw new InvalidDataException();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header.AsMemory(), cancellationToken);
        await stream.WriteAsync(body.AsMemory(), cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_serverTask is not null)
        {
            try { await _serverTask.WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }
        _stop.Dispose();
    }
}
