# Builds Konstrui's 3D window add-in and copies it into Revit's add-ins folder for this Windows user.
#   .\install.ps1                  # Revit 2025
#   .\install.ps1 -RevitYear 2026
# Close Revit first: it locks the add-in's files while running.
param(
    [string]$RevitYear = "2025",
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"

$project = Join-Path $PSScriptRoot "Konstrui.Revit.Window.csproj"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path

dotnet build $project -c $Configuration
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$out = Join-Path $PSScriptRoot "bin\$Configuration\net8.0-windows"
$addins = Join-Path $env:APPDATA "Autodesk\Revit\Addins\$RevitYear"
$dest = Join-Path $addins "Konstrui.Window"
# This folder is the add-in's own: start clean, so files of older versions do not stay behind.
# Nothing is removed unless all of it can be: Revit, while running, keeps its files in use.
if (Test-Path $dest) {
    foreach ($file in Get-ChildItem $dest -Recurse -File -Force) {
        try { [IO.File]::Open($file.FullName, "Open", "ReadWrite", "None").Close() }
        catch { throw "$($file.Name) is in use. Close Revit $RevitYear and run this again. Nothing was changed." }
    }
    Remove-Item (Join-Path $dest "*") -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $dest | Out-Null

# The add-in, and in viewer\ the 3D window, which is a program of its own.
Copy-Item (Join-Path $out "*") $dest -Recurse -Force -Exclude "*.addin"
Copy-Item (Join-Path $out "Konstrui.Window.addin") $addins -Force

# "Engine modes" runs Konstrui's engine; it looks for konstrui-engine.exe next to the add-in.
$engine = Join-Path $repo "target\release\konstrui-engine.exe"
if (Test-Path $engine) {
    Copy-Item $engine $dest -Force
    Write-Host "Copied the engine from $engine"
} else {
    Write-Warning "No engine at $engine. Build it with 'cargo build --release -p konstrui-engine-host' and run this script again, or 'Engine modes' won't work. Everything else works without it."
}

Write-Host "Installed to $dest. Start Revit $RevitYear and look for the 3D window button on the Konstrui tab."
