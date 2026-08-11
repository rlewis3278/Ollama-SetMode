# Ollama-SetMode v1.0.0

First standalone release of the multi-mode Ollama switcher.

## Features

- Four compute modes: **GPU**, **APU (680M)**, **Hybrid**, **CPU**
- Interactive menu or direct CLI (`gpu` / `apu` / `hybrid` / `cpu`)
- Auto 680M system Vulkan-loader workaround for APU and Hybrid
- Discovers Vulkan indices via `vulkaninfo` (with safe fallbacks)
- `--status`, `--devices`, `--force`, `--no-restart`
- `--install` / `--uninstall` for user PATH (`Ollama-SetMode` and `set-mode`)
- Complete HTML help (`Ollama-SetMode-Help.html`)

## Install (release zip)

1. Download `Ollama-SetMode-v1.0.0-win-x64.zip`
2. Unzip
3. Run `Ollama-SetMode.exe --install`
4. Open a **new** terminal
5. Run `Ollama-SetMode gpu` (or `apu` / `hybrid` / `cpu`)

## Requirements

- Windows x64
- Ollama for Windows
- AMD Vulkan drivers recommended
