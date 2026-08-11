using OllamaToolkit.Core.Modes;
using OllamaToolkit.Core.Vulkan;
using OllamaToolkit.ModeSwitch;

// Standalone multi-mode switcher (sibling of Ollama680M-ApuFix).
// Sets Ollama user env for GPU / APU / Hybrid / CPU and optionally restarts Ollama.
// Built on ModeService + ModeDefinitionService + VulkanWorkaroundService from Core.

if (args.Any(a => a is "-h" or "--help" or "/?" or "help"))
{
    PrintUsage();
    return 0;
}

if (args.Any(a => a is "install" or "--install"))
{
    try
    {
        return PathInstall.Install();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ERROR: {ex.Message}");
        return 1;
    }
}

if (args.Any(a => a is "uninstall" or "--uninstall"))
{
    try
    {
        return PathInstall.Uninstall();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"ERROR: {ex.Message}");
        return 1;
    }
}

var statusOnly = args.Any(a => a is "-s" or "--status" or "status");
var noRestart = args.Any(a => a is "--no-restart" or "-n");
var force = args.Any(a => a is "-f" or "--force");
var listDevices = args.Any(a => a is "devices" or "--devices" or "vulkan-devices");
var disableWorkaround = args.Any(a => a is "--disable-workaround");

try
{
    var workaround = new VulkanWorkaroundService();
    var modeService = new ModeService(vulkanWorkaround: workaround);

    if (statusOnly)
    {
        return PrintStatus(workaround, modeService);
    }

    if (listDevices)
    {
        return PrintDevices(modeService);
    }

    if (disableWorkaround)
    {
        Console.WriteLine("Restoring Ollama bundled Vulkan loader...");
        var after = workaround.Disable();
        Console.WriteLine(
            $"Active={after.Active} Bundled={after.BundledPresent} Backup={after.BackupPresent} NeedsReapply={after.NeedsReapply}");
        Console.WriteLine("Note: compute mode env vars were not changed.");
        return 0;
    }

    ComputeMode? requested = TryParseModeFromArgs(args);
    if (requested is null && args.Length == 0)
    {
        requested = PromptForMode(modeService);
        if (requested is null)
        {
            Console.WriteLine("Cancelled.");
            return 1;
        }

        force = true; // interactive choice already confirmed intent
    }

    if (requested is null)
    {
        Console.Error.WriteLine("No mode specified. Use: gpu | apu | hybrid | cpu  (or run with no args for a menu)");
        PrintUsage();
        return 1;
    }

    var mode = requested.Value;
    var definition = modeService.Definitions.Get(mode);

    if (!force)
    {
        Console.Write($"Apply mode {definition.ShortLabel} and {(noRestart ? "skip" : "include")} Ollama restart? [Y/N] ");
        var answer = Console.ReadLine();
        if (answer is null || !answer.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Cancelled.");
            return 1;
        }
    }

    Console.WriteLine();
    Console.WriteLine("=== Ollama Set Mode ===");
    Console.WriteLine();

    var map = modeService.Definitions.DeviceMap;
    Console.WriteLine($"Target mode : {definition.Label}");
    Console.WriteLine($"Description : {definition.Description}");
    Console.WriteLine($"APU         : Vulkan {map.ApuVulkanIndex} ({map.ApuName})");
    Console.WriteLine($"GPU         : Vulkan {map.GpuVulkanIndex} ({map.GpuName})");
    Console.WriteLine($"Hybrid      : Vulkan {map.HybridVulkanValue}");
    if (modeService.Definitions.UsedFallbackDeviceMap)
    {
        Console.WriteLine("WARNING: vulkaninfo discovery failed; using fallback indices (APU=0, GPU=1).");
    }

    Console.WriteLine();

    // APU and Hybrid need the 680M-friendly system Vulkan loader on this laptop class.
    var needsWorkaround = mode is ComputeMode.APU or ComputeMode.Hybrid
                          || definition.Requires680MWorkaround;
    if (needsWorkaround)
    {
        Console.WriteLine("[1/3] Applying 680M Vulkan system-loader workaround (iGPU involved)...");
        var before = workaround.GetStatus();
        var after = workaround.EnsureEnabled();
        if (after.Active)
        {
            if (before.Active && !before.NeedsReapply)
            {
                Console.WriteLine(after.NoBundledLoaderShipped
                    ? "      Already satisfied (this Ollama build has no bundled vulkan-1.dll)."
                    : "      Already active (bundled loader disabled).");
            }
            else
            {
                Console.WriteLine("      Workaround applied (Ollama will use Windows System32\\vulkan-1.dll).");
            }
        }
        else
        {
            Console.Error.WriteLine("      ERROR: Workaround did not become active.");
            return 1;
        }
    }
    else
    {
        Console.WriteLine("[1/3] Skipping 680M workaround (not required for this mode).");
    }

    Console.WriteLine($"[2/3] Setting Ollama compute mode to {definition.ShortLabel}...");
    var result = await modeService.ApplyModeAsync(
        mode,
        restartOllama: !noRestart,
        saveBackup: true,
        apply680MWorkaround: false, // handled above when needed
        cancellationToken: default).ConfigureAwait(false);

    Console.WriteLine($"      Mode applied: {result.Definition.Label}");
    foreach (var kv in result.Definition.Variables.OrderBy(k => k.Key))
    {
        Console.WriteLine($"        {kv.Key}={kv.Value}");
    }

    if (noRestart)
    {
        Console.WriteLine("[3/3] Skipped Ollama restart (--no-restart).");
        Console.WriteLine("      Restart Ollama manually for the mode to take effect.");
    }
    else
    {
        Console.WriteLine("[3/3] Restarting Ollama...");
        Console.WriteLine(result.RestartedOllama
            ? "      Ollama restarted; API wait completed."
            : "      Restart was requested but may not have completed.");
    }

    Console.WriteLine();
    Console.WriteLine("Done. Tips:");
    Console.WriteLine("  - Task Manager GPU labels often differ from Vulkan indices (see --devices).");
    Console.WriteLine("  - Ollama only reads these env vars at process start.");
    Console.WriteLine("  - There is no separate 'GPU+APU+CPU' device mode; Hybrid already uses both GPUs");
    Console.WriteLine("    and oversized models spill layers into system RAM (CPU) automatically.");
    Console.WriteLine();
    return PrintStatus(workaround, modeService);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"ERROR: {ex.Message}");
    return 1;
}

static ComputeMode? TryParseModeFromArgs(string[] args)
{
    // Accept: gpu, apu, hybrid, cpu, GPU, APU, Hybrid, CPU, 6700s, 680m, etc.
    foreach (var raw in args)
    {
        if (raw.StartsWith('-'))
        {
            continue;
        }

        var key = raw.Trim().ToLowerInvariant();
        switch (key)
        {
            case "gpu":
            case "dgpu":
            case "6700s":
            case "6700":
            case "discrete":
                return ComputeMode.GPU;
            case "apu":
            case "igpu":
            case "680m":
            case "680":
            case "integrated":
                return ComputeMode.APU;
            case "hybrid":
            case "both":
            case "multi":
                return ComputeMode.Hybrid;
            case "cpu":
            case "cpu-only":
            case "cpuonly":
                return ComputeMode.CPU;
            default:
                if (Enum.TryParse<ComputeMode>(raw, ignoreCase: true, out var parsed))
                {
                    return parsed;
                }

                break;
        }
    }

    return null;
}

static ComputeMode? PromptForMode(ModeService modeService)
{
    var map = modeService.Definitions.DeviceMap;
    var current = modeService.DetectConfiguredMode();

    Console.WriteLine("=== Ollama Set Mode ===");
    Console.WriteLine($"Current configured mode: {current}");
    Console.WriteLine();
    Console.WriteLine("Choose compute mode:");
    Console.WriteLine($"  1) GPU   — discrete only ({map.GpuName}, Vulkan {map.GpuVulkanIndex})");
    Console.WriteLine($"  2) APU   — iGPU only ({map.ApuName}, Vulkan {map.ApuVulkanIndex}) + 680M workaround");
    Console.WriteLine($"  3) Hybrid — both GPUs (Vulkan {map.HybridVulkanValue})");
    Console.WriteLine("  4) CPU   — no Vulkan / CPU inference only");
    Console.WriteLine("  0) Cancel");
    Console.WriteLine();
    Console.Write("Selection [0-4]: ");
    var line = Console.ReadLine()?.Trim();
    return line switch
    {
        "1" or "gpu" => ComputeMode.GPU,
        "2" or "apu" => ComputeMode.APU,
        "3" or "hybrid" => ComputeMode.Hybrid,
        "4" or "cpu" => ComputeMode.CPU,
        _ => null
    };
}

static int PrintDevices(ModeService modeService)
{
    var map = modeService.Definitions.DeviceMap;
    Console.WriteLine();
    Console.WriteLine("=== Vulkan device map ===");
    Console.WriteLine($"APU  : index {map.ApuVulkanIndex}  — {map.ApuName}");
    Console.WriteLine($"GPU  : index {map.GpuVulkanIndex}  — {map.GpuName}");
    Console.WriteLine($"Hybrid value (GGML_VK_VISIBLE_DEVICES): {map.HybridVulkanValue}");
    if (modeService.Definitions.UsedFallbackDeviceMap)
    {
        Console.WriteLine("WARNING: discovery used fallback (vulkaninfo failed).");
    }

    Console.WriteLine();
    Console.WriteLine(map.TaskManagerNote);
    Console.WriteLine();
    return 0;
}

static int PrintStatus(VulkanWorkaroundService workaround, ModeService modeService)
{
    var status = workaround.GetStatus();
    Console.WriteLine();
    Console.WriteLine("=== 680M / AMD Vulkan Workaround Status ===");
    if (status.Active)
    {
        Console.WriteLine(status.NoBundledLoaderShipped
            ? "Status: ACTIVE (no bundled loader shipped; using system Vulkan loader)"
            : "Status: ACTIVE (using system Vulkan loader)");
    }
    else
    {
        Console.WriteLine("Status: NOT ACTIVE (using Ollama bundled loader)");
    }

    if (status.NeedsReapply)
    {
        Console.WriteLine("WARNING: Ollama update likely restored bundled loader. Re-apply APU/Hybrid mode.");
    }

    Console.WriteLine($"Bundled DLL present : {status.BundledPresent}");
    Console.WriteLine($"Backup (.bak) present: {status.BackupPresent}");
    Console.WriteLine($"System loader present: {status.SystemLoaderPresent}");
    Console.WriteLine($"Bundled version      : {status.BundledVersion ?? "(n/a)"}");
    Console.WriteLine($"System version       : {status.SystemVersion ?? "(n/a)"}");
    if (!string.IsNullOrWhiteSpace(status.LastApplied))
    {
        Console.WriteLine($"Last applied         : {status.LastApplied}");
    }

    Console.WriteLine();
    Console.WriteLine("=== Ollama Mode ===");
    Console.WriteLine($"Detected mode: {modeService.DetectConfiguredMode()}");
    var map = modeService.Definitions.DeviceMap;
    Console.WriteLine($"Vulkan: APU index {map.ApuVulkanIndex} ({map.ApuName}), GPU index {map.GpuVulkanIndex} ({map.GpuName})");
    Console.WriteLine($"Hybrid GGML_VK_VISIBLE_DEVICES={map.HybridVulkanValue}");
    Console.WriteLine();
    Console.WriteLine("Managed env (User scope):");
    foreach (var name in new[]
             {
                 "OLLAMA_VULKAN", "GGML_VK_VISIBLE_DEVICES", "OLLAMA_IGPU_ENABLE",
                 "OLLAMA_NUM_GPU", "HIP_VISIBLE_DEVICES", "ROCR_VISIBLE_DEVICES"
             })
    {
        var value = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
        Console.WriteLine($"  {name,-28} {value ?? "(not set)"}");
    }

    Console.WriteLine();
    Console.WriteLine("=== Install (run from any folder) ===");
    Console.WriteLine($"  Install dir : {PathInstall.InstallDirectory}");
    Console.WriteLine($"  On user PATH: {(PathInstall.IsOnUserPath() ? "yes" : "no — run: Ollama-SetMode --install")}");
    if (File.Exists(PathInstall.InstalledExePath))
    {
        Console.WriteLine($"  Installed   : {PathInstall.InstalledExePath}");
    }
    else
    {
        Console.WriteLine("  Installed   : (not installed)");
    }

    Console.WriteLine();
    return 0;
}

static void PrintUsage()
{
    Console.WriteLine("Ollama-SetMode — standalone compute mode switcher (GPU / APU / Hybrid / CPU)");
    Console.WriteLine("Sibling of Ollama680M-ApuFix; uses the same Core mode + Vulkan services.");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  Ollama-SetMode                     Interactive menu (pick mode)");
    Console.WriteLine("  Ollama-SetMode gpu                 Discrete GPU only (RX 6700S)");
    Console.WriteLine("  Ollama-SetMode apu                 APU / iGPU only (680M) + workaround");
    Console.WriteLine("  Ollama-SetMode hybrid              Both GPUs (Vulkan multi-device)");
    Console.WriteLine("  Ollama-SetMode cpu                 CPU only (Vulkan off)");
    Console.WriteLine("  Ollama-SetMode --status            Show workaround + mode + env");
    Console.WriteLine("  Ollama-SetMode --devices           Show discovered Vulkan indices");
    Console.WriteLine("  Ollama-SetMode --no-restart        Apply env without restarting Ollama");
    Console.WriteLine("  Ollama-SetMode --force             Skip Y/N confirmation");
    Console.WriteLine("  Ollama-SetMode --disable-workaround Restore Ollama bundled vulkan-1.dll");
    Console.WriteLine("  Ollama-SetMode --install           Copy to %LOCALAPPDATA%\\Programs and PATH");
    Console.WriteLine("  Ollama-SetMode --uninstall         Remove PATH install");
    Console.WriteLine("  Ollama-SetMode --help              This help");
    Console.WriteLine();
    Console.WriteLine("Aliases: 6700s→gpu, 680m→apu, both→hybrid, cpu-only→cpu");
    Console.WriteLine("After --install, open a new terminal and run: Ollama-SetMode  or  set-mode");
    Console.WriteLine();
    Console.WriteLine("Modes (env presets from ModeDefinitionService):");
    Console.WriteLine("  GPU    OLLAMA_VULKAN=1  GGML_VK_VISIBLE_DEVICES=<dGPU>  OLLAMA_IGPU_ENABLE=0");
    Console.WriteLine("  APU    OLLAMA_VULKAN=1  GGML_VK_VISIBLE_DEVICES=<iGPU>  OLLAMA_IGPU_ENABLE=1");
    Console.WriteLine("  Hybrid OLLAMA_VULKAN=1  GGML_VK_VISIBLE_DEVICES=<iGPU,dGPU>  OLLAMA_IGPU_ENABLE=1");
    Console.WriteLine("  CPU    OLLAMA_VULKAN=0  all GPU visibility = -1");
    Console.WriteLine();
    Console.WriteLine("Note: A 5th 'GPU+APU+CPU' accelerator mode is not exposed by Ollama.");
    Console.WriteLine("Hybrid already enables both GPUs; layers that do not fit VRAM use system RAM (CPU).");
    Console.WriteLine();
    Console.WriteLine("Related: Ollama680M-ApuFix (one-shot APU only), OllamaToolkit.App (full GUI).");
}
