# Publish self-contained single-file Ollama-SetMode.exe
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

$out = Join-Path $root "publish\Ollama-SetMode"
Write-Host "Publishing to $out ..."

dotnet publish (Join-Path $root "src\OllamaToolkit.ModeSwitch\OllamaToolkit.ModeSwitch.csproj") `
  -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -o $out

# Ship help next to the EXE
Copy-Item (Join-Path $root "docs\Ollama-SetMode-Help.html") (Join-Path $out "Ollama-SetMode-Help.html") -Force

Write-Host ""
Write-Host "Done:"
Write-Host "  $out\Ollama-SetMode.exe"
Write-Host "  $out\Ollama-SetMode-Help.html"
Write-Host ""
Write-Host "Install to PATH:"
Write-Host "  & '$out\Ollama-SetMode.exe' --install"
