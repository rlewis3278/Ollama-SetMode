using System.Diagnostics;
using System.Text.Json.Serialization;

namespace OllamaToolkit.Core.Vulkan;

/// <summary>
/// Enables the Windows Vulkan system-loader workaround for AMD iGPU (680M) support.
/// Ollama ships a bundled vulkan-1.dll that often fails to enumerate AMD iGPUs;
/// renaming it forces use of C:\Windows\System32\vulkan-1.dll.
/// Reference: https://github.com/ollama/ollama/issues/16677
/// </summary>
public sealed class VulkanWorkaroundService
{
    private readonly string _ollamaVulkanDir;
    private readonly string _bundledLoader;
    private readonly string _bundledBackup;
    private readonly string _systemLoader;
    private readonly string _stateFile;

    public VulkanWorkaroundService()
    {
        _ollamaVulkanDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Ollama", "lib", "ollama", "vulkan");
        _bundledLoader = Path.Combine(_ollamaVulkanDir, "vulkan-1.dll");
        _bundledBackup = Path.Combine(_ollamaVulkanDir, "vulkan-1.dll.bak");
        _systemLoader = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vulkan-1.dll");
        _stateFile = ConfigPaths.VulkanWorkaroundFile;
    }

    public string OllamaVulkanDirectory => _ollamaVulkanDir;
    public string BundledLoaderPath => _bundledLoader;
    public string BundledBackupPath => _bundledBackup;
    public string SystemLoaderPath => _systemLoader;

    public VulkanWorkaroundStatus GetStatus()
    {
        var bundledPresent = File.Exists(_bundledLoader);
        var backupPresent = File.Exists(_bundledBackup);
        var systemPresent = File.Exists(_systemLoader);
        var vulkanDirPresent = Directory.Exists(_ollamaVulkanDir);

        // Active when bundled loader is disabled (renamed to .bak), OR when newer Ollama
        // builds ship no bundled vulkan-1.dll at all (already falls back to system loader).
        var active = systemPresent && !bundledPresent && (backupPresent || vulkanDirPresent);
        var noBundledLoaderShipped = vulkanDirPresent && !bundledPresent && !backupPresent;

        string? bundledVersion = null;
        if (bundledPresent)
        {
            bundledVersion = TryGetFileVersion(_bundledLoader);
        }
        else if (backupPresent)
        {
            bundledVersion = TryGetFileVersion(_bundledBackup);
        }

        var state = TryReadState();
        var needsReapply = bundledPresent && state is { Active: true };

        return new VulkanWorkaroundStatus
        {
            Active = active,
            BundledPresent = bundledPresent,
            BackupPresent = backupPresent,
            SystemLoaderPresent = systemPresent,
            NoBundledLoaderShipped = noBundledLoaderShipped,
            BundledVersion = bundledVersion,
            SystemVersion = systemPresent ? TryGetFileVersion(_systemLoader) : null,
            BundledPath = _bundledLoader,
            BackupPath = _bundledBackup,
            SystemPath = _systemLoader,
            NeedsReapply = needsReapply,
            LastApplied = state?.Timestamp
        };
    }

    /// <summary>
    /// Apply the workaround (rename bundled loader to .bak so Ollama uses the system Vulkan loader).
    /// Idempotent when already active and not needing reapply.
    /// </summary>
    public VulkanWorkaroundStatus Enable()
    {
        var status = GetStatus();

        if (status.Active && !status.NeedsReapply)
        {
            SaveState(active: true);
            return GetStatus();
        }

        if (!Directory.Exists(_ollamaVulkanDir))
        {
            throw new DirectoryNotFoundException($"Ollama Vulkan folder not found: {_ollamaVulkanDir}");
        }

        if (!File.Exists(_systemLoader))
        {
            throw new FileNotFoundException($"System vulkan-1.dll not found at: {_systemLoader}", _systemLoader);
        }

        // Newer Ollama builds may omit the bundled loader entirely — nothing to rename.
        if (!File.Exists(_bundledLoader))
        {
            SaveState(active: true);
            return GetStatus();
        }

        if (File.Exists(_bundledBackup))
        {
            File.Delete(_bundledBackup);
        }

        File.Move(_bundledLoader, _bundledBackup);
        SaveState(active: true);
        return GetStatus();
    }

    /// <summary>
    /// Restore Ollama's bundled Vulkan loader from the .bak file.
    /// </summary>
    public VulkanWorkaroundStatus Disable()
    {
        var status = GetStatus();

        if (status.BundledPresent)
        {
            SaveState(active: false);
            return status;
        }

        if (!File.Exists(_bundledBackup))
        {
            throw new FileNotFoundException($"Backup not found: {_bundledBackup}", _bundledBackup);
        }

        File.Move(_bundledBackup, _bundledLoader);
        SaveState(active: false);
        return GetStatus();
    }

    /// <summary>
    /// Ensure workaround is active; re-apply if an Ollama update restored the bundled DLL.
    /// </summary>
    public VulkanWorkaroundStatus EnsureEnabled()
    {
        var status = GetStatus();
        if (status.Active && !status.NeedsReapply)
        {
            return status;
        }

        return Enable();
    }

    private void SaveState(bool active)
    {
        ConfigPaths.EnsureConfigDirectory();
        var payload = new VulkanWorkaroundStateDocument
        {
            Active = active,
            Timestamp = DateTimeOffset.Now.ToString("o"),
            BundledPath = _bundledLoader,
            BackupPath = _bundledBackup,
            SystemPath = _systemLoader
        };
        JsonFileHelper.WriteAsync(_stateFile, payload).GetAwaiter().GetResult();
    }

    private VulkanWorkaroundStateDocument? TryReadState()
    {
        try
        {
            if (!File.Exists(_stateFile))
            {
                return null;
            }

            // PowerShell script wrote PascalCase; JsonFileHelper uses camelCase — accept both.
            var json = File.ReadAllText(_stateFile);
            var options = new System.Text.Json.JsonSerializerOptions(JsonFileHelper.Options)
            {
                PropertyNameCaseInsensitive = true
            };
            return System.Text.Json.JsonSerializer.Deserialize<VulkanWorkaroundStateDocument>(json, options);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetFileVersion(string path)
    {
        try
        {
            return FileVersionInfo.GetVersionInfo(path).FileVersion;
        }
        catch
        {
            return null;
        }
    }
}

public sealed class VulkanWorkaroundStatus
{
    public required bool Active { get; init; }
    public required bool BundledPresent { get; init; }
    public required bool BackupPresent { get; init; }
    public required bool SystemLoaderPresent { get; init; }
    public required bool NoBundledLoaderShipped { get; init; }
    public string? BundledVersion { get; init; }
    public string? SystemVersion { get; init; }
    public required string BundledPath { get; init; }
    public required string BackupPath { get; init; }
    public required string SystemPath { get; init; }
    public required bool NeedsReapply { get; init; }
    public string? LastApplied { get; init; }
}

internal sealed class VulkanWorkaroundStateDocument
{
    [JsonPropertyName("active")]
    public bool Active { get; set; }

    [JsonPropertyName("timestamp")]
    public string? Timestamp { get; set; }

    [JsonPropertyName("bundledPath")]
    public string? BundledPath { get; set; }

    [JsonPropertyName("backupPath")]
    public string? BackupPath { get; set; }

    [JsonPropertyName("systemPath")]
    public string? SystemPath { get; set; }
}
