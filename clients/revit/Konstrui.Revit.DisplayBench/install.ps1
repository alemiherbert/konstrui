# Builds the Konstrui display test add-in and copies it into Revit's add-ins folder for this Windows user.
#   .\install.ps1                  # Revit 2025
#   .\install.ps1 -RevitYear 2026
# Close Revit first: it locks the add-in's files while running.
param(
    [string]$RevitYear = "2025",
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"

$project = Join-Path $PSScriptRoot "Konstrui.Revit.DisplayBench.csproj"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path

dotnet build $project -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$out = Join-Path $PSScriptRoot "bin\$Configuration\net8.0-windows"
$addins = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$RevitYear"
$dest = Join-Path $addins "Konstrui.DisplayBench"
New-Item -ItemType Directory -Force -Path $dest | Out-Null

Get-ChildItem $out -File | Where-Object { $_.Extension -ne ".addin" } | Copy-Item -Destination $dest -Force
Copy-Item (Join-Path $out "Konstrui.DisplayBench.addin") $addins -Force

# The Engine modes button runs Konstrui's engine; it looks for konstrui-engine.exe next to the add-in.
$engine = Join-Path $repo "target\release\konstrui-engine.exe"
if (Test-Path $engine) {
    Copy-Item $engine $dest -Force
    Write-Host "Copied the engine from $engine"
} else {
    Write-Warning "No engine at $engine. Build it with 'cargo build --release -p konstrui-engine-host' and run this script again, or the Engine modes button won't work. Everything else works without it."
}

Write-Host "Installed to $dest. Start Revit $RevitYear and look for the Konstrui tab."
