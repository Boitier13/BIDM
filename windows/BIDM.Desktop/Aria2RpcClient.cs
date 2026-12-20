using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace BDM.Desktop;

/// <summary>Sanitized JSON-RPC failure. Server-provided messages are deliberately not exposed.</summary>
public sealed class Aria2RpcException : Exception
{
    public Aria2RpcException(string message, int? errorCode = null, HttpStatusCode? httpStatusCode = null)
        : base(message)
    {
        ErrorCode = errorCode;
        HttpStatusCode = httpStatusCode;
    }

    public int? ErrorCode { get; }
    public HttpStatusCode? HttpStatusCode { get; }
}

/// <summary>
/// Restricted, loopback-only aria2 JSON-RPC client. It does not log request/response bodies,
/// because RPC arguments and server errors may contain user URLs or credentials.
/// </summary>
public sealed class Aria2RpcClient : IDisposable
{
    private const int MaximumResponseBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly HashSet<string> AllowedDownloadOptions = new(StringComparer.Ordinal)
    {
        "dir", "out", "max-download-limit", "max-connection-per-server", "split",
        "continue", "check-integrity", "auto-file-renaming", "allow-overwrite",
        "seed-time", "seed-ratio", "bt-max-peers", "select-file", "pause",
    };
    private static readonly HashSet<string> AllowedGlobalOptions = new(StringComparer.Ordinal)
    {
        "max-concurrent-downloads", "max-overall-download-limit",
    };
    private static readonly string[] StatusKeys = [
        "gid", "status", "totalLength", "completedLength", "uploadLength", "bitfield",
        "downloadSpeed", "uploadSpeed", "infoHash", "numSeeders", "connections",
        "errorCode", "errorMessage", "files", "dir", "bittorrent",
    ];

    private readonly HttpClient _httpClient;
    private readonly string _secret;
    private readonly Uri _endpoint;
    private long _requestId;
    private bool _disposed;

    public Aria2RpcClient(int port, string secret)
    {
        if (port is < 1 or > IPEndPoint.MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port));
        if (string.IsNullOrWhiteSpace(secret) || secret.Length < 32)
            throw new ArgumentException("Un secret RPC aléatoire d’au moins 32 caractères est obligatoire.", nameof(secret));

        _secret = secret;
        _endpoint = new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), port, "/jsonrpc").Uri;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
        };
        _httpClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
    }

    public Task<JsonElement> GetVersionAsync(CancellationToken cancellationToken = default) =>
        CallAsync("aria2.getVersion", [], cancellationToken);

    public Task<JsonElement> GetGlobalStatAsync(CancellationToken cancellationToken = default) =>
        CallAsync("aria2.getGlobalStat", [], cancellationToken);

    public Task<JsonElement> TellActiveAsync(CancellationToken cancellationToken = default) =>
        CallAsync("aria2.tellActive", [StatusKeys], cancellationToken);

    public Task<JsonElement> TellWaitingAsync(int offset, int count, CancellationToken cancellationToken = default)
    {
        ValidatePage(offset, count);
        return CallAsync("aria2.tellWaiting", [offset, count, StatusKeys], cancellationToken);
    }

    public Task<JsonElement> TellStoppedAsync(int offset, int count, CancellationToken cancellationToken = default)
    {
        ValidatePage(offset, count);
        return CallAsync("aria2.tellStopped", [offset, count, StatusKeys], cancellationToken);
    }

    public Task<string> AddUriAsync(string uri, IReadOnlyDictionary<string, string>? options = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(uri) || uri.Length > 8192 || !Uri.TryCreate(uri, UriKind.Absolute, out var parsed) ||
            !new[] { "http", "https", "ftp", "sftp", "magnet" }.Contains(parsed.Scheme, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Le schéma de cette adresse n’est pas pris en charge.", nameof(uri));
        var safeOptions = ValidateOptions(options);
        return safeOptions is null
            ? CallStringAsync("aria2.addUri", [new[] { uri }], cancellationToken)
            : CallStringAsync("aria2.addUri", [new[] { uri }, safeOptions], cancellationToken);
    }

    public async Task<string> AddTorrentAsync(
        ReadOnlyMemory<byte> torrentData,
        IReadOnlyList<string>? webSeedUris = null,
        IReadOnlyDictionary<string, string>? options = null,
        CancellationToken cancellationToken = default)
    {
        if (torrentData.IsEmpty || torrentData.Length > MaximumResponseBytes)
            throw new ArgumentOutOfRangeException(nameof(torrentData), "Le fichier torrent est vide ou dépasse la limite autorisée.");
        var seeds = ValidateUris(webSeedUris);
        var safeOptions = ValidateOptions(options);
        var torrentBase64 = Convert.ToBase64String(torrentData.Span);
        var arguments = new List<object?> { torrentBase64 };
        if (seeds.Count > 0 || safeOptions is not null) arguments.Add(seeds);
        if (safeOptions is not null) arguments.Add(safeOptions);
        return await CallStringAsync("aria2.addTorrent", arguments.ToArray(), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> AddMetalinkAsync(
        ReadOnlyMemory<byte> metalinkData,
        IReadOnlyDictionary<string, string>? options = null,
        CancellationToken cancellationToken = default)
    {
        if (metalinkData.IsEmpty || metalinkData.Length > MaximumResponseBytes)
            throw new ArgumentOutOfRangeException(nameof(metalinkData), "Le fichier Metalink est vide ou dépasse la limite autorisée.");
        var data = Convert.ToBase64String(metalinkData.Span);
        var safeOptions = ValidateOptions(options);
        object?[] arguments = safeOptions is null ? [data] : [data, safeOptions];
        return await CallStringArrayAsync("aria2.addMetalink", arguments, cancellationToken);
    }

    public Task<string> PauseAsync(string gid, CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.pause", [RequireGid(gid)], cancellationToken);

    public Task<string> UnpauseAsync(string gid, CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.unpause", [RequireGid(gid)], cancellationToken);

    public Task<string> PauseAllAsync(CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.pauseAll", [], cancellationToken);

    public Task<string> UnpauseAllAsync(CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.unpauseAll", [], cancellationToken);

    public Task<int> ChangePositionAsync(string gid, int position, string how = "POS_SET", CancellationToken cancellationToken = default)
    {
        if (position < 0) throw new ArgumentOutOfRangeException(nameof(position));
        if (how is not ("POS_SET" or "POS_CUR" or "POS_END")) throw new ArgumentException("Mode de position invalide.", nameof(how));
        return CallIntAsync("aria2.changePosition", [RequireGid(gid), position, how], cancellationToken);
    }

    public Task<string> ChangeOptionAsync(string gid, IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
    {
        var safeOptions = ValidateOptions(options) ?? throw new ArgumentNullException(nameof(options));
        return CallStringAsync("aria2.changeOption", [RequireGid(gid), safeOptions], cancellationToken);
    }

    public Task<string> ChangeGlobalOptionAsync(IReadOnlyDictionary<string, string> options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count is < 1 or > 8) throw new ArgumentException("Le nombre d’options globales est invalide.", nameof(options));
        var safe = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in options)
        {
            if (!AllowedGlobalOptions.Contains(key) || value is null || value.Length > 128 || value.Any(char.IsControl))
                throw new ArgumentException("Une option globale aria2 n’est pas autorisée ou invalide.", nameof(options));
            safe.Add(key, value);
        }
        return CallStringAsync("aria2.changeGlobalOption", [safe], cancellationToken);
    }

    public Task<string> RemoveAsync(string gid, CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.remove", [RequireGid(gid)], cancellationToken);

    public Task<string> RemoveDownloadResultAsync(string gid, CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.removeDownloadResult", [RequireGid(gid)], cancellationToken);

    public Task SaveSessionAsync(CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.saveSession", [], cancellationToken);

    public Task<string> ShutdownAsync(CancellationToken cancellationToken = default) =>
        CallStringAsync("aria2.shutdown", [], cancellationToken);

    private async Task<JsonElement> CallAsync(string method, object?[] arguments, CancellationToken cancellationToken)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(Aria2RpcClient));
        var id = Interlocked.Increment(ref _requestId);
        var parameters = new object?[arguments.Length + 1];
        parameters[0] = "token:" + _secret;
        Array.Copy(arguments, 0, parameters, 1, arguments.Length);
        var payload = JsonSerializer.SerializeToUtf8Bytes(new RpcRequest("2.0", method, id, parameters), JsonOptions);

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new ByteArrayContent(payload),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new Aria2RpcException("Le moteur aria2 a refusé la requête RPC.", httpStatusCode: response.StatusCode);

        var responseBytes = await ReadBoundedAsync(response.Content, MaximumResponseBytes, cancellationToken);
        using var document = JsonDocument.Parse(responseBytes);
        var root = document.RootElement;
        if (!root.TryGetProperty("id", out var responseId) || !responseId.TryGetInt64(out var returnedId) || returnedId != id)
            throw new Aria2RpcException("La réponse RPC du moteur est invalide.");
        if (root.TryGetProperty("error", out var error))
        {
            var code = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("code", out var codeElement) && codeElement.TryGetInt32(out var parsedCode) ? parsedCode : (int?)null;
            throw new Aria2RpcException("La commande aria2 a échoué.", errorCode: code);
        }
        if (!root.TryGetProperty("result", out var result))
            throw new Aria2RpcException("La réponse RPC du moteur ne contient aucun résultat.");
        return result.Clone();
    }

    private async Task<string> CallStringAsync(string method, object?[] arguments, CancellationToken cancellationToken)
    {
        var result = await CallAsync(method, arguments, cancellationToken);
        if (result.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(result.GetString()))
            throw new Aria2RpcException("Le moteur aria2 a renvoyé un résultat inattendu.");
        return result.GetString()!;
    }

    private async Task<int> CallIntAsync(string method, object?[] arguments, CancellationToken cancellationToken)
    {
        var result = await CallAsync(method, arguments, cancellationToken);
        if (result.ValueKind != JsonValueKind.Number || !result.TryGetInt32(out var value))
            throw new Aria2RpcException("Le moteur aria2 a renvoyé un résultat numérique invalide.");
        return value;
    }

    private async Task<IReadOnlyList<string>> CallStringArrayAsync(string method, object?[] arguments, CancellationToken cancellationToken)
    {
        var result = await CallAsync(method, arguments, cancellationToken);
        if (result.ValueKind != JsonValueKind.Array)
            throw new Aria2RpcException("Le moteur aria2 a renvoyé un résultat inattendu.");
        var values = new List<string>();
        foreach (var item in result.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
                throw new Aria2RpcException("Le moteur aria2 a renvoyé une liste de tâches invalide.");
            values.Add(item.GetString()!);
        }
        return values;
    }

    private static Dictionary<string, string>? ValidateOptions(IReadOnlyDictionary<string, string>? options)
    {
        if (options is null) return null;
        if (options.Count > AllowedDownloadOptions.Count)
            throw new ArgumentException("Trop d’options de téléchargement.", nameof(options));
        var safe = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in options)
        {
            if (!AllowedDownloadOptions.Contains(key))
                throw new ArgumentException("Cette option aria2 n’est pas autorisée par l’interface BDM.", nameof(options));
            if (value is null || value.Length > 4096 || value.Any(char.IsControl))
                throw new ArgumentException("Une valeur d’option est invalide ou trop longue.", nameof(options));
            safe.Add(key, value);
        }
        return safe;
    }

    private static List<string> ValidateUris(IReadOnlyList<string>? uris)
    {
        var validated = new List<string>();
        if (uris is null) return validated;
        if (uris.Count > 128) throw new ArgumentException("Trop d’adresses miroir.", nameof(uris));
        foreach (var value in uris)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 8192 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
                !new[] { "http", "https", "ftp", "sftp", "magnet" }.Contains(uri.Scheme, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Une adresse miroir utilise un schéma non pris en charge.", nameof(uris));
            validated.Add(value);
        }
        return validated;
    }

    private static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximumBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken);
            if (read == 0) break;
            if (output.Length + read > maximumBytes)
                throw new Aria2RpcException("La réponse RPC dépasse la taille autorisée.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static void ValidatePage(int offset, int count)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(count));
    }

    private static string RequireGid(string gid)
    {
        if (gid is null || gid.Length != 16 || !gid.All(Uri.IsHexDigit))
            throw new ArgumentException("Le GID aria2 doit être une valeur hexadécimale de 16 caractères.", nameof(gid));
        return gid;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _httpClient.Dispose();
    }

    private sealed record RpcRequest(string Jsonrpc, string Method, long Id, object?[] Params);
}
