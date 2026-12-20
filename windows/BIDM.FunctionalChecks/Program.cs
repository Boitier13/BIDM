using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using BDM.Desktop;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static async Task<int> Main()
    {
        try
        {
            TestDownloadOptions();
            await TestSettingsRoundTripAsync();
            await TestRpcClientAsync();
            await TestBrowserPipeAsync();
            Console.WriteLine("All BDM functional checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Functional check failed: {exception}");
            return 1;
        }
    }

    private static void TestDownloadOptions()
    {
        var options = new DownloadOptions
        {
            MaxConnectionsPerServer = 100,
            MaxDownloadBytesPerSecond = 250_000,
            ContinueOnInterruption = false,
        }.ToAria2Options();

        Assert(options["max-connection-per-server"] == "16", "connection count is clamped");
        Assert(options["max-download-limit"] == "250000", "per-download speed limit is converted");
        Assert(options["continue"] == "false", "resume preference is converted");
    }

    private static async Task TestSettingsRoundTripAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), "BdmFunctionalChecks", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        try
        {
            var store = new SettingsStore(path);
            await store.SaveAsync(new BdmSettings
            {
                DownloadDirectory = Path.Combine(directory, "downloads"),
                CloseBehaviorIndex = 42,
                MaxConcurrentDownloads = 100,
                GlobalSpeedLimitBytesPerSecond = 42,
            });

            var loaded = await store.LoadAsync();
            Assert(loaded.Warning is null, "saved settings load without a warning");
            Assert(loaded.Settings.CloseBehaviorIndex == 2, "close behavior is normalized");
            Assert(loaded.Settings.MaxConcurrentDownloads == 20, "concurrent limit is bounded");
            Assert(loaded.Settings.GlobalSpeedLimitBytesPerSecond == 0, "unsupported global speed value falls back safely");
            Assert(loaded.Settings.DownloadDirectory == Path.Combine(directory, "downloads"), "download path round-trips");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task TestRpcClientAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var calls = new List<string>();
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stop.Token); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }

                using (client)
                {
                    var stream = client.GetStream();
                    var requestBytes = await ReadHttpBodyAsync(stream, stop.Token);
                    using var document = JsonDocument.Parse(requestBytes);
                    var root = document.RootElement;
                    var method = root.GetProperty("method").GetString()!;
                    var parameters = root.GetProperty("params");
                    Assert(parameters[0].GetString() == "token:" + RpcSecret, "RPC token is sent as the first parameter");
                    lock (calls) calls.Add(method);

                    object result = method switch
                    {
                        "aria2.getVersion" => new { version = "1.37.0", enabledFeatures = Array.Empty<string>() },
                        "aria2.addUri" => "0123456789abcdef",
                        "aria2.pause" => "0123456789abcdef",
                        "aria2.changeGlobalOption" => "OK",
                        _ => throw new InvalidOperationException($"Unexpected RPC method: {method}"),
                    };
                    var response = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        jsonrpc = "2.0",
                        id = root.GetProperty("id").GetInt64(),
                        result,
                    });
                    await WriteHttpResponseAsync(stream, response, stop.Token);
                }
            }
        }, stop.Token);

        try
        {
            using var rpc = new Aria2RpcClient(port, RpcSecret);
            var version = await rpc.GetVersionAsync();
            Assert(version.GetProperty("version").GetString() == "1.37.0", "version response is parsed");
            var gid = await rpc.AddUriAsync("https://example.invalid/test.bin", new Dictionary<string, string> { ["dir"] = Path.GetTempPath() });
            Assert(gid == "0123456789abcdef", "addUri returns a GID");
            Assert(await rpc.PauseAsync(gid) == gid, "pause returns its GID");
            Assert(await rpc.ChangeGlobalOptionAsync(new Dictionary<string, string> { ["max-concurrent-downloads"] = "4" }) == "OK", "global options are accepted");

            await AssertThrowsAsync<ArgumentException>(
                () => rpc.AddUriAsync("file:///secret.txt"),
                "unsupported URI schemes are rejected before RPC");
            await AssertThrowsAsync<ArgumentOutOfRangeException>(
                () => rpc.TellWaitingAsync(0, 1001),
                "oversized RPC pages are rejected");

            lock (calls)
            {
                Assert(calls.SequenceEqual(new[] { "aria2.getVersion", "aria2.addUri", "aria2.pause", "aria2.changeGlobalOption" }), "expected RPC methods were called in order");
            }
        }
        finally
        {
            stop.Cancel();
            listener.Stop();
            try { await server.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (TimeoutException) { throw new InvalidOperationException("RPC fake server did not stop promptly."); }
        }
    }

    private static async Task TestBrowserPipeAsync()
    {
        var handled = 0;
        await using var server = new BrowserMessageServer((request, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult(new BrowserBridgeReply("accepted", request.Urls.Count == 1, "received"));
        });
        server.Start();

        await SendInvalidPipeFrameAsync();
        var reply = await SendBrowserRequestAsync(new BrowserBridgeRequest(1, "add-downloads", "edge", ["https://example.invalid/file.bin"]));
        Assert(reply.Type == "accepted" && reply.Accepted, "valid browser message is accepted");
        Assert(Volatile.Read(ref handled) == 1, "invalid frame was rejected without stopping the bridge");
    }

    private static async Task SendInvalidPipeFrameAsync()
    {
        await using var client = await ConnectPipeAsync();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, 1);
        await client.WriteAsync(header);
        await client.FlushAsync();
    }

    private static async Task<BrowserBridgeReply> SendBrowserRequestAsync(BrowserBridgeRequest request)
    {
        await using var client = await ConnectPipeAsync();
        var body = JsonSerializer.SerializeToUtf8Bytes(request, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await client.WriteAsync(header);
        await client.WriteAsync(body);
        await client.FlushAsync();

        await client.ReadExactlyAsync(header);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        Assert(length is > 1 and < 1024 * 1024, "pipe response frame length is valid");
        var response = new byte[length];
        await client.ReadExactlyAsync(response);
        return JsonSerializer.Deserialize<BrowserBridgeReply>(response, JsonOptions)
            ?? throw new InvalidOperationException("The browser bridge returned an empty response.");
    }

    private static async Task<NamedPipeClientStream> ConnectPipeAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var client = new NamedPipeClientStream(".", BrowserMessageServer.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await client.ConnectAsync(500);
                return client;
            }
            catch (TimeoutException)
            {
                client.Dispose();
                await Task.Delay(50);
            }
            catch (IOException)
            {
                client.Dispose();
                await Task.Delay(50);
            }
        }
        throw new TimeoutException("Could not connect to the BDM browser pipe.");
    }

    private static async Task<byte[]> ReadHttpBodyAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new List<byte>();
        var buffer = new byte[1];
        while (header.Count < 16 * 1024)
        {
            await stream.ReadExactlyAsync(buffer, cancellationToken);
            header.Add(buffer[0]);
            var count = header.Count;
            if (count >= 4 && header[count - 4] == 13 && header[count - 3] == 10 && header[count - 2] == 13 && header[count - 1] == 10)
                break;
        }
        var text = Encoding.ASCII.GetString(header.ToArray());
        var contentLengthLine = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase));
        if (contentLengthLine is null || !int.TryParse(contentLengthLine.AsSpan("Content-Length:".Length).Trim(), out var length) || length is < 1 or > 1024 * 1024)
            throw new InvalidDataException("Invalid HTTP content length.");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        return body;
    }

    private static async Task WriteHttpResponseAsync(Stream stream, byte[] body, CancellationToken cancellationToken)
    {
        var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task AssertThrowsAsync<T>(Func<Task> action, string message) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException(message);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private const string RpcSecret = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
}
