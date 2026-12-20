using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

namespace BDM.BrowserHost;

internal static class Program
{
    private const string HostPipeName = "BDM.BrowserBridge.v1";
    private const int MaximumMessageBytes = 1024 * 1024;
    private const int MaximumUrls = 20;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private static async Task<int> Main(string[] args)
    {
        BrowserReply reply;
        try
        {
            var request = await ReadNativeMessageAsync(Console.OpenStandardInput());
            ValidateRequest(request);
            reply = await ForwardToDesktopAsync(request, GetDesktopPath(args), CancellationToken.None);
        }
        catch (Exception)
        {
            // Never emit exception details: command lines/URLs may contain credentials.
            reply = new BrowserReply("rejected", false, "BDM n’a pas pu accepter le lien. Le téléchargement du navigateur reste inchangé.");
        }

        try { await WriteNativeMessageAsync(Console.OpenStandardOutput(), reply); }
        catch { /* The browser may have closed the native port. */ }
        return 0;
    }

    private static async Task<BrowserRequest> ReadNativeMessageAsync(Stream input)
    {
        var lengthBytes = new byte[4];
        await ReadExactlyAsync(input, lengthBytes);
        var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length is < 2 or > MaximumMessageBytes) throw new InvalidDataException();
        var body = new byte[length];
        await ReadExactlyAsync(input, body);
        return JsonSerializer.Deserialize<BrowserRequest>(body, JsonOptions) ?? throw new InvalidDataException();
    }

    private static void ValidateRequest(BrowserRequest request)
    {
        if (request.Version != 1 || request.Type != "add-downloads" || request.Urls is null || request.Urls.Count is < 1 or > MaximumUrls)
            throw new InvalidDataException();
        foreach (var value in request.Urls)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 8192 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !new[] { "http", "https", "ftp", "sftp", "magnet" }.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException();
        }
    }

    private static string GetDesktopPath(string[] args)
    {
        for (var index = 0; index + 1 < args.Length; index++)
            if (args[index] == "--bdm-path") return Path.GetFullPath(args[index + 1]);
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "BDM.exe"));
    }

    private static async Task<BrowserReply> ForwardToDesktopAsync(BrowserRequest request, string appPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(appPath))
            return new BrowserReply("rejected", false, "L’application BDM n’est pas installée dans le même dossier que son hôte navigateur.");

        var launched = false;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using var pipe = new NamedPipeClientStream(".", HostPipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(500, cancellationToken);
                await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(request, JsonOptions), cancellationToken);
                var responseBytes = await ReadFrameAsync(pipe, cancellationToken);
                var response = JsonSerializer.Deserialize<BrowserReply>(responseBytes, JsonOptions);
                return response ?? new BrowserReply("rejected", false, "Réponse invalide de BDM.");
            }
            catch (TimeoutException)
            {
                if (!launched && !IsDesktopRunning())
                {
                    var startInfo = new ProcessStartInfo { FileName = appPath, UseShellExecute = false, CreateNoWindow = true };
                    _ = Process.Start(startInfo);
                    launched = true;
                }
                await Task.Delay(250, cancellationToken);
            }
            catch (IOException)
            {
                await Task.Delay(250, cancellationToken);
            }
        }

        return new BrowserReply("rejected", false, "BDM ne répond pas. Le téléchargement du navigateur reste inchangé.");
    }

    private static bool IsDesktopRunning()
    {
        var processes = Process.GetProcessesByName("BDM");
        try { return processes.Length > 0; }
        finally { foreach (var process in processes) process.Dispose(); }
    }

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

    private static async Task WriteNativeMessageAsync(Stream output, BrowserReply reply)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(reply, JsonOptions);
        await WriteFrameAsync(output, body, CancellationToken.None);
        await output.FlushAsync();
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

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken = default)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    private sealed record BrowserRequest(int Version, string Type, string Source, List<string> Urls);
    private sealed record BrowserReply(string Type, bool Accepted, string Message);
}
