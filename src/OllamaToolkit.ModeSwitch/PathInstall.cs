using System.Runtime.InteropServices;

namespace OllamaToolkit.ModeSwitch;

/// <summary>
/// Copies this tool to a fixed user location and adds that folder to the user PATH
/// so <c>Ollama-SetMode</c> / <c>set-mode</c> can be run from any directory.
/// </summary>
internal static class PathInstall
{
    public const string ExeName = "Ollama-SetMode.exe";
    public const string ShortAliasName = "set-mode.exe";

    public static string InstallDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Ollama-SetMode");

    public static string InstalledExePath => Path.Combine(InstallDirectory, ExeName);
    public static string InstalledAliasPath => Path.Combine(InstallDirectory, ShortAliasName);

    public static string ResolveCurrentExePath()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            return path;
        }

        path = Environment.GetCommandLineArgs().FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            return Path.GetFullPath(path);
        }

        throw new InvalidOperationException("Could not resolve path of the running executable.");
    }

    public static int Install()
    {
        var source = ResolveCurrentExePath();
        Directory.CreateDirectory(InstallDirectory);

        File.Copy(source, InstalledExePath, overwrite: true);
        File.Copy(source, InstalledAliasPath, overwrite: true);

        var pathAdded = EnsureUserPathContains(InstallDirectory);
        BroadcastEnvironmentChange();

        try
        {
            CreateStartMenuShortcut();
        }
        catch
        {
            // Non-fatal
        }

        Console.WriteLine("Installed Ollama-SetMode for use from any directory.");
        Console.WriteLine($"  Folder : {InstallDirectory}");
        Console.WriteLine($"  EXE    : {InstalledExePath}");
        Console.WriteLine($"  Alias  : {InstalledAliasPath}");
        Console.WriteLine(pathAdded
            ? "  PATH   : install folder added to your user PATH"
            : "  PATH   : install folder was already on your user PATH");
        Console.WriteLine();
        Console.WriteLine("Open a NEW terminal (or sign out/in), then run from anywhere:");
        Console.WriteLine("  Ollama-SetMode");
        Console.WriteLine("  Ollama-SetMode gpu");
        Console.WriteLine("  Ollama-SetMode apu");
        Console.WriteLine("  Ollama-SetMode hybrid");
        Console.WriteLine("  Ollama-SetMode cpu");
        Console.WriteLine("  Ollama-SetMode --status");
        Console.WriteLine("  set-mode gpu");
        Console.WriteLine();
        Console.WriteLine("This session can already call the installed path:");
        Console.WriteLine($"  \"{InstalledExePath}\" --status");
        return 0;
    }

    public static int Uninstall()
    {
        var removedFromPath = RemoveUserPathEntry(InstallDirectory);
        BroadcastEnvironmentChange();

        try
        {
            var programs = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                "Programs");
            var lnk = Path.Combine(programs, "Ollama Set Mode.lnk");
            if (File.Exists(lnk))
            {
                File.Delete(lnk);
            }
        }
        catch
        {
            // Non-fatal
        }

        if (Directory.Exists(InstallDirectory))
        {
            var running = ResolveCurrentExePath();
            var runningFromInstall = running.StartsWith(InstallDirectory, StringComparison.OrdinalIgnoreCase);

            foreach (var file in Directory.GetFiles(InstallDirectory))
            {
                try
                {
                    if (runningFromInstall &&
                        string.Equals(file, running, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    File.Delete(file);
                }
                catch
                {
                    // Best effort
                }
            }

            try
            {
                if (!Directory.EnumerateFileSystemEntries(InstallDirectory).Any())
                {
                    Directory.Delete(InstallDirectory);
                }
            }
            catch
            {
                // Best effort
            }
        }

        Console.WriteLine("Uninstalled Ollama-SetMode from user install location.");
        Console.WriteLine(removedFromPath
            ? "  Removed install folder from user PATH."
            : "  Install folder was not on user PATH (or already removed).");
        Console.WriteLine("  Open a NEW terminal for PATH changes to apply.");
        return 0;
    }

    public static bool IsOnUserPath()
    {
        var userPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
        return PathEntries(userPath)
            .Any(p => string.Equals(NormalizePath(p), NormalizePath(InstallDirectory), StringComparison.OrdinalIgnoreCase));
    }

    private static bool EnsureUserPathContains(string directory)
    {
        var userPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
        var entries = PathEntries(userPath).ToList();
        var normalized = NormalizePath(directory);
        if (entries.Any(p => string.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        entries.Add(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var newPath = string.Join(";", entries.Where(e => !string.IsNullOrWhiteSpace(e)));
        Environment.SetEnvironmentVariable("Path", newPath, EnvironmentVariableTarget.User);

        var processPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Process) ?? "";
        if (!PathEntries(processPath)
                .Any(p => string.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase)))
        {
            Environment.SetEnvironmentVariable(
                "Path",
                string.IsNullOrWhiteSpace(processPath) ? directory : processPath.TrimEnd(';') + ";" + directory,
                EnvironmentVariableTarget.Process);
        }

        return true;
    }

    private static bool RemoveUserPathEntry(string directory)
    {
        var userPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
        var normalized = NormalizePath(directory);
        var entries = PathEntries(userPath).ToList();
        var remaining = entries
            .Where(p => !string.Equals(NormalizePath(p), normalized, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count == entries.Count)
        {
            return false;
        }

        Environment.SetEnvironmentVariable("Path", string.Join(";", remaining), EnvironmentVariableTarget.User);
        return true;
    }

    private static IEnumerable<string> PathEntries(string path) =>
        path.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
        catch
        {
            return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static void CreateStartMenuShortcut()
    {
        var programs = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            "Programs");
        Directory.CreateDirectory(programs);
        var lnkPath = Path.Combine(programs, "Ollama Set Mode.lnk");

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
                        ?? throw new InvalidOperationException("WScript.Shell not available.");
        var shell = Activator.CreateInstance(shellType)
                    ?? throw new InvalidOperationException("Failed to create WScript.Shell.");
        try
        {
            var createShortcut = shellType.GetMethod("CreateShortcut")
                                  ?? throw new InvalidOperationException("CreateShortcut missing.");
            var shortcut = createShortcut.Invoke(shell, [lnkPath])
                           ?? throw new InvalidOperationException("CreateShortcut returned null.");
            var shortcutType = shortcut.GetType();
            shortcutType.GetProperty("TargetPath")?.SetValue(shortcut, InstalledExePath);
            shortcutType.GetProperty("WorkingDirectory")?.SetValue(shortcut, InstallDirectory);
            shortcutType.GetProperty("Description")
                ?.SetValue(shortcut, "Switch Ollama compute mode: GPU, APU, Hybrid, or CPU");
            shortcutType.GetMethod("Save")?.Invoke(shortcut, null);
            if (Marshal.IsComObject(shortcut))
            {
                Marshal.FinalReleaseComObject(shortcut);
            }
        }
        finally
        {
            if (Marshal.IsComObject(shell))
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            const int hwndBroadcast = 0xffff;
            const uint wmSettingChange = 0x001A;
            const uint smtoAbortIfHung = 0x0002;
            _ = SendMessageTimeout(
                new IntPtr(hwndBroadcast),
                wmSettingChange,
                UIntPtr.Zero,
                "Environment",
                smtoAbortIfHung,
                5000,
                out _);
        }
        catch
        {
            // Non-fatal
        }
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd,
        uint msg,
        UIntPtr wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out UIntPtr lpdwResult);
}
