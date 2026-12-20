using System.Text.Json;

namespace BDM.Desktop;

/// <summary>Preferences stored locally as plain settings; never put RPC credentials here.</summary>
public sealed record BdmSettings
{
    public int SchemaVersion { get; init; } = 1;
    public bool LaunchAtStartup { get; init; }
    public int CloseBehaviorIndex { get; init; }
    public string DownloadDirectory { get; init; } = BdmSettings.DefaultDownloadDirectory;
    public long GlobalSpeedLimitBytesPerSecond { get; init; }
    public int MaxConcurrentDownloads { get; init; } = 3;

    public static string LocalDataDirectory
    {
        get
        {
            var configured = Environment.GetEnvironmentVariable("BDM_PROFILE_ROOT");
            if (!string.IsNullOrWhiteSpace(configured)) return Path.GetFullPath(configured);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrWhiteSpace(local) ? AppContext.BaseDirectory : local;
        }
    }

    public static string DefaultDownloadDirectory
    {
        get
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(string.IsNullOrWhiteSpace(profile) ? AppContext.BaseDirectory : profile, "Downloads");
        }
    }
}

public sealed record SettingsLoadResult(BdmSettings Settings, string? Warning = null);

/// <summary>
/// Versioned, local-only settings store. Writes a temporary file beside the target then replaces it,
/// so an interrupted save does not leave a partially written JSON document.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _filePath;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public SettingsStore(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
            BdmSettings.LocalDataDirectory,
            "BDM", "config", "settings.json");
    }

    public async Task<SettingsLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath)) return new SettingsLoadResult(new BdmSettings());

        try
        {
            await using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            var value = await JsonSerializer.DeserializeAsync<BdmSettings>(stream, JsonOptions, cancellationToken);
            if (value is null) return new SettingsLoadResult(new BdmSettings(), "Le fichier de préférences était vide ; les valeurs par défaut sont utilisées.");
            if (value.SchemaVersion > 1)
                return new SettingsLoadResult(new BdmSettings(), "Ce fichier de préférences provient d’une version plus récente de BDM. Il n’a pas été modifié.");

            return new SettingsLoadResult(Normalize(value));
        }
        catch (JsonException)
        {
            return new SettingsLoadResult(new BdmSettings(), "Le fichier de préférences est illisible. Les valeurs par défaut sont utilisées ; le fichier existant n’a pas été modifié.");
        }
        catch (IOException)
        {
            return new SettingsLoadResult(new BdmSettings(), "Les préférences locales n’ont pas pu être lues. Les valeurs par défaut sont utilisées pour cette session.");
        }
        catch (UnauthorizedAccessException)
        {
            return new SettingsLoadResult(new BdmSettings(), "L’accès aux préférences locales est refusé. Les valeurs par défaut sont utilisées pour cette session.");
        }
    }

    public async Task SaveAsync(BdmSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _writeGate.WaitAsync(cancellationToken);
        string? temporaryPath = null;
        try
        {
            var normalized = Normalize(settings);
            var directory = Path.GetDirectoryName(_filePath) ?? throw new InvalidOperationException("Le chemin de configuration BDM est invalide.");
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $"settings.{Guid.NewGuid():N}.tmp");

            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, normalized, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
            temporaryPath = null;
        }
        finally
        {
            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { /* Keep the original settings intact; stale temp cleanup is best effort. */ }
                catch (UnauthorizedAccessException) { /* Best effort only. */ }
            }
            _writeGate.Release();
        }
    }

    private static BdmSettings Normalize(BdmSettings settings) => settings with
    {
        SchemaVersion = 1,
        CloseBehaviorIndex = Math.Clamp(settings.CloseBehaviorIndex, 0, 2),
        DownloadDirectory = string.IsNullOrWhiteSpace(settings.DownloadDirectory)
            ? BdmSettings.DefaultDownloadDirectory
            : settings.DownloadDirectory.Trim(),
        GlobalSpeedLimitBytesPerSecond = settings.GlobalSpeedLimitBytesPerSecond is 0 or 1_000_000 or 5_000_000 or 10_000_000 ? settings.GlobalSpeedLimitBytesPerSecond : 0,
        MaxConcurrentDownloads = Math.Clamp(settings.MaxConcurrentDownloads, 1, 20),
    };
}
