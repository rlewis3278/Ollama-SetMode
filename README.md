# Ollama-SetMode

Standalone Windows tool to switch **Ollama** compute backends on AMD dual-GPU laptops:

| Mode | Target |
|------|--------|
| **GPU** | Discrete GPU only (e.g. RX 6700S) |
| **APU** | Integrated GPU only (e.g. Radeon 680M) + 680M Vulkan workaround |
| **Hybrid** | Both GPUs via Vulkan multi-device |
| **CPU** | CPU only (Vulkan off) |

Sets Windows **user** environment variables and restarts Ollama so the backend actually changes.

Extracted from the larger [Ollama-AMD-Vulkan](https://github.com/rlewis3278/Ollama-AMD-Vulkan) toolkit as a small single-purpose EXE.

## Download (prebuilt)

See [Releases](https://github.com/rlewis3278/Ollama-SetMode/releases) for a self-contained `Ollama-SetMode.exe` (no .NET install required).

```powershell
# After unzip:
.\Ollama-SetMode.exe --install   # adds to PATH as Ollama-SetMode / set-mode
Ollama-SetMode gpu --force
Ollama-SetMode --status
```

Full HTML help ships with the install and in [docs/Ollama-SetMode-Help.html](docs/Ollama-SetMode-Help.html).

## Requirements

- Windows 10/11 (x64)
- [Ollama for Windows](https://ollama.com/download)
- AMD Vulkan drivers (`vulkaninfo` recommended for device discovery)
- For building from source: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Quick commands

```text
Ollama-SetMode                     Interactive menu
Ollama-SetMode gpu                 Discrete GPU only
Ollama-SetMode apu                 APU / 680M + workaround
Ollama-SetMode hybrid              Both GPUs
Ollama-SetMode cpu                 CPU only
Ollama-SetMode --status            Workaround + mode + env
Ollama-SetMode --devices           Vulkan index map
Ollama-SetMode --no-restart        Apply env without restarting Ollama
Ollama-SetMode --force             Skip Y/N confirmation
Ollama-SetMode --install           Install to %LOCALAPPDATA%\Programs and PATH
Ollama-SetMode --uninstall         Remove PATH install
Ollama-SetMode --help              Short CLI help
```

Aliases: `set-mode`, `6700s`→gpu, `680m`→apu, `both`→hybrid.

## Build from source

```powershell
git clone https://github.com/rlewis3278/Ollama-SetMode.git
cd Ollama-SetMode

dotnet build Ollama-SetMode.sln -c Release

# Self-contained single-file EXE
dotnet publish src/OllamaToolkit.ModeSwitch/OllamaToolkit.ModeSwitch.csproj `
  -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -o publish/Ollama-SetMode

.\publish\Ollama-SetMode\Ollama-SetMode.exe --help
```

Or run `.\scripts\Publish.ps1`.

## Project layout

```text
src/OllamaToolkit.ModeSwitch/   CLI entrypoint (Ollama-SetMode.exe)
src/OllamaToolkit.Core/         Modes, env backup, Ollama process, Vulkan discovery/workaround
docs/Ollama-SetMode-Help.html   Complete help
```

## How modes work

Ollama reads env vars at **process start**. This tool writes user-scope variables such as:

- `OLLAMA_VULKAN`
- `GGML_VK_VISIBLE_DEVICES`
- `OLLAMA_IGPU_ENABLE`
- `HIP_VISIBLE_DEVICES` / `ROCR_VISIBLE_DEVICES` (forced off for Vulkan-only presets)

**APU** and **Hybrid** also apply a 680M-friendly system Vulkan loader workaround (same idea as `Ollama680M-ApuFix` in the parent toolkit).

There is **no** separate “GPU + APU + CPU” accelerator mode. Hybrid enables both GPUs; layers that do not fit VRAM spill to system RAM automatically.

## Related

- Full GUI + benchmarks: [Ollama-AMD-Vulkan](https://github.com/rlewis3278/Ollama-AMD-Vulkan)
- One-shot APU only: `Ollama680M-ApuFix` in that repo

## License

MIT — see [LICENSE](LICENSE).
