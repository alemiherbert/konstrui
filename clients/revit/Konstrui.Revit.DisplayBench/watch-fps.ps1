# Shows Konstrui's live frame rate in this terminal while something animates in Revit.
#   powershell -ExecutionPolicy Bypass -File clients\revit\Konstrui.Revit.DisplayBench\watch-fps.ps1
# Press Ctrl+C to stop. Closing this window does not affect Revit.
$ErrorActionPreference = "Stop"
$log = Join-Path ([Environment]::GetFolderPath("MyDocuments")) "Konstrui\live-fps.log"
if (-not (Test-Path $log)) {
    New-Item -ItemType Directory -Force -Path (Split-Path $log) | Out-Null
    New-Item -ItemType File -Path $log | Out-Null
}
Write-Host "Watching $log"
Write-Host "Press Animate or Speed test on Revit's Konstrui tab. Ctrl+C stops watching."
Get-Content -Path $log -Wait -Tail 5
