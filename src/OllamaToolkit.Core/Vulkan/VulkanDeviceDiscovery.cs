using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OllamaToolkit.Core.Vulkan;

public sealed class VulkanDeviceDiscovery
{
    private static readonly Regex GpuHeaderRegex = new(@"^\s*GPU(\d+):\s*$", RegexOptions.Compiled);
    // vulkaninfo --summary pads keys: "deviceName         = AMD Radeon RX 6700S"
    private static readonly Regex FieldRegex = new(
        @"^\s*(?<key>\w+)\s*=\s*(?<value>.+?)\s*$",
        RegexOptions.Compiled);

    public VulkanDeviceMap Discover(string? vulkanInfoPath = null)
    {
        var exe = ResolveVulkanInfoPath(vulkanInfoPath);
        var devices = ParseVulkanInfo(exe);
        return BuildDeviceMap(devices);
    }

    /// <summary>
    /// Parse pre-captured <c>vulkaninfo --summary</c> text (for tests and diagnostics).
    /// </summary>
    public static VulkanDeviceMap ParseSummary(string summaryOutput)
    {
        var devices = ParseSummaryText(summaryOutput);
        return BuildDeviceMap(devices);
    }

    public static string ResolveVulkanInfoPath(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }

        var pathEnv = System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var folder in pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(folder, "vulkaninfo.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        var system32 = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "vulkaninfo.exe");
        if (File.Exists(system32))
        {
            return system32;
        }

        throw new FileNotFoundException("vulkaninfo.exe not found. Install AMD drivers or the Vulkan SDK.");
    }

    private static IReadOnlyList<VulkanDeviceInfo> ParseVulkanInfo(string exe)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c \"\"{exe}\" --summary 2>nul\"",
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start vulkaninfo.");

        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (string.IsNullOrWhiteSpace(output))
        {
            throw new InvalidOperationException("vulkaninfo returned no output.");
        }

        return ParseSummaryText(output);
    }

    private static IReadOnlyList<VulkanDeviceInfo> ParseSummaryText(string output)
    {
        var devices = new List<VulkanDeviceInfo>();
        VulkanDeviceInfo? current = null;

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var headerMatch = GpuHeaderRegex.Match(line);
            if (headerMatch.Success)
            {
                if (current is not null)
                {
                    devices.Add(current);
                }

                current = new VulkanDeviceInfo { Index = int.Parse(headerMatch.Groups[1].Value) };
                continue;
            }

            if (current is null)
            {
                continue;
            }

            if (TryReadField(line, "deviceName", out var name))
            {
                current.Name = name;
            }
            else if (TryReadField(line, "deviceType", out var deviceType))
            {
                current.DeviceType = deviceType;
            }
        }

        if (current is not null)
        {
            devices.Add(current);
        }

        if (devices.Count == 0)
        {
            throw new InvalidOperationException("No Vulkan devices parsed from vulkaninfo output.");
        }

        return devices;
    }

    private static bool TryReadField(string line, string key, out string value)
    {
        var match = FieldRegex.Match(line);
        if (!match.Success
            || !string.Equals(match.Groups["key"].Value, key, StringComparison.Ordinal))
        {
            value = string.Empty;
            return false;
        }

        value = match.Groups["value"].Value;
        return true;
    }

    private static VulkanDeviceMap BuildDeviceMap(IReadOnlyList<VulkanDeviceInfo> devices)
    {
        var integrated = devices.FirstOrDefault(IsIntegrated)
            ?? devices.FirstOrDefault(LooksLikeApu);
        var discrete = devices.FirstOrDefault(IsDiscrete)
            ?? devices.FirstOrDefault(LooksLikeDiscreteGpu);

        if (integrated is null || discrete is null)
        {
            var detail = string.Join("; ", devices.Select(d =>
                $"GPU{d.Index}: name='{d.Name}' type='{d.DeviceType}'"));
            throw new InvalidOperationException(
                "Could not identify both integrated and discrete Vulkan devices. " + detail);
        }

        var hybrid = string.Join(',', devices.Select(d => d.Index).OrderBy(i => i));

        return new VulkanDeviceMap
        {
            ApuVulkanIndex = integrated.Index.ToString(),
            GpuVulkanIndex = discrete.Index.ToString(),
            HybridVulkanValue = hybrid,
            ApuName = string.IsNullOrWhiteSpace(integrated.Name) ? $"GPU{integrated.Index}" : integrated.Name,
            GpuName = string.IsNullOrWhiteSpace(discrete.Name) ? $"GPU{discrete.Index}" : discrete.Name
        };
    }

    private static bool IsIntegrated(VulkanDeviceInfo d) =>
        d.DeviceType.Contains("INTEGRATED", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiscrete(VulkanDeviceInfo d) =>
        d.DeviceType.Contains("DISCRETE", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeApu(VulkanDeviceInfo d)
    {
        var name = d.Name;
        return name.Contains("680M", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon Graphics", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Graphics", StringComparison.OrdinalIgnoreCase)
               && !name.Contains("RX ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksLikeDiscreteGpu(VulkanDeviceInfo d)
    {
        var name = d.Name;
        return name.Contains("6700", StringComparison.OrdinalIgnoreCase)
            || name.Contains("RX ", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase);
    }

    private sealed class VulkanDeviceInfo
    {
        public int Index { get; init; }
        public string Name { get; set; } = string.Empty;
        public string DeviceType { get; set; } = string.Empty;
    }
}