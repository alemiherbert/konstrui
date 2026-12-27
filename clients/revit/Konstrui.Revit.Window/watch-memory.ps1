# Watches the memory of a running Revit and Konstrui's 3D window, live, and says when something keeps growing.
#   .\watch-memory.ps1                      # until you press Q; S takes a snapshot
#   .\watch-memory.ps1 -Minutes 30 -Snapshots   # on its own, with a snapshot at the start and at the end
#
# It only reads, so Revit does not notice it. A snapshot lists what .NET holds in the 3D window's program,
# and each later one shows what has grown since the first. It needs a small free tool, once:
#   dotnet tool install --global dotnet-gcdump
# The .gcdump files also open in PerfView and Visual Studio. -RevitToo takes them of Revit as well, which
# makes Revit pause (longer with a big model open) and can miss some of a very big heap, so it is off
# unless asked for.
param(
    [int]$Every = 5,                                   # seconds between lines
    [double]$Minutes = 0,                              # 0 = until Q or Ctrl+C
    [switch]$Snapshots,
    [switch]$RevitToo,
    [double]$Window = 10,                              # minutes over which growth is judged
    [int[]]$Id = @(),                                  # watch these programs instead
    [string]$Folder = (Join-Path $env:LOCALAPPDATA "Konstrui\memory")
)
$ErrorActionPreference = "Stop"

Add-Type -Namespace KonstruiWatch -Name Native -MemberDefinition '[DllImport("user32.dll")] public static extern int GetGuiResources(IntPtr process, int kind);'
New-Item -ItemType Directory -Force -Path $Folder | Out-Null
$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$csv = Join-Path $Folder "memory-$stamp-$PID.csv"
"time,program,id,memory_mb,handles,threads,gdi,user,card_mb" | Out-File $csv -Encoding utf8

# Growth counts when the lowest value of each third of the window is above that of the third before, by both
# a share of the whole and a fixed amount. The lowest, because .NET lets memory pile up between clean-ups.
$worthNoting = @{ MB = 20; Handles = 60; Threads = 12; GDI = 25; USER = 25; Card = 20 }
$history = @{}   # program id -> list of samples
$told = @{}      # program id + measure -> when we last said so
$first = @{}     # program id -> its first snapshot, by type
$gcdump = @("dotnet-gcdump", (Join-Path $env:USERPROFILE ".dotnet\tools\dotnet-gcdump.exe")) |
    Where-Object { Get-Command $_ -ErrorAction SilentlyContinue } | Select-Object -First 1

function Get-Watched {
    if ($Id.Count) { return @(Get-Process -Id $Id -ErrorAction SilentlyContinue) }
    @(Get-Process -Name Revit, Konstrui.Viewer -ErrorAction SilentlyContinue | Sort-Object Name -Descending)
}

function Get-CardMemory {
    # Graphics memory per program. Not every computer reports it.
    $byId = @{}
    try {
        foreach ($c in Get-CimInstance Win32_PerfRawData_GPUPerformanceCounters_GPUProcessMemory -ErrorAction Stop) {
            if ($c.Name -match '^pid_(\d+)_') { $byId[[int]$Matches[1]] += ($c.DedicatedUsage + $c.SharedUsage) / 1MB }
        }
    } catch { }
    $byId
}

function Read-Sample($process, $card) {
    [pscustomobject]@{
        At = Get-Date; MB = $process.PrivateMemorySize64 / 1MB; Handles = $process.HandleCount; Threads = $process.Threads.Count
        GDI = [KonstruiWatch.Native]::GetGuiResources($process.Handle, 0); USER = [KonstruiWatch.Native]::GetGuiResources($process.Handle, 1)
        Card = [double]$card[$process.Id]
    }
}

function Find-Growth($samples) {
    $now = $samples[$samples.Count - 1].At
    $recent = @($samples | Where-Object { ($now - $_.At).TotalMinutes -le $Window })
    if ($recent.Count -lt 9 -or ($now - $recent[0].At).TotalMinutes -lt 0.9 * $Window) { return }
    $n = [math]::Floor($recent.Count / 3)
    foreach ($what in "MB", "Handles", "Threads", "GDI", "USER", "Card") {
        $a = ($recent[0..($n - 1)] | Measure-Object $what -Minimum).Minimum
        $b = ($recent[$n..(2 * $n - 1)] | Measure-Object $what -Minimum).Minimum
        $c = ($recent[(2 * $n)..($recent.Count - 1)] | Measure-Object $what -Minimum).Minimum
        $least = [math]::Max($worthNoting[$what], 0.03 * $a) / 2
        if (($b - $a) -gt $least -and ($c - $b) -gt $least) { [pscustomobject]@{ What = $what; From = $a; To = $c } }
    }
}

function Read-Types($file) {
    # "dotnet-gcdump report" prints: size, count, type.
    $types = @{}
    foreach ($line in & $gcdump report $file) {
        if ($line -match '^\s*([\d,.\s]+?)\s+([\d,.]+)\s+(\S.*?)\s*$') {
            $size = $Matches[1] -replace '\D'; $count = $Matches[2] -replace '\D'; $type = $Matches[3] -replace '\s+\[.*$'
            if ($size -and $count -and $type -notmatch '^(GC Heap|Total)') {
                if (-not $types.ContainsKey($type)) { $types[$type] = [pscustomobject]@{ Bytes = 0L; Count = 0L } }
                $types[$type].Bytes += [long]$size * [long]$count; $types[$type].Count += [long]$count
            }
        }
    }
    $types
}

function Save-Snapshot($process) {
    if (-not $gcdump) {
        Write-Host "  Snapshots need a small free tool. Install it once with: dotnet tool install --global dotnet-gcdump" -ForegroundColor Yellow
        return
    }
    $file = Join-Path $Folder ("{0}-{1}-{2}.gcdump" -f $process.Name, $process.Id, (Get-Date -Format "yyyyMMdd-HHmmss"))
    $ErrorActionPreference = "Continue"   # its warnings are not failures
    & $gcdump collect -p $process.Id -o $file 2>$null | Out-Null
    if (-not (Test-Path $file)) { Write-Host "  No snapshot of $($process.Name): it did not answer." -ForegroundColor Yellow; return }
    $types = Read-Types $file
    $total = ($types.Values | Measure-Object Bytes -Sum).Sum / 1MB
    if (-not $first.ContainsKey($process.Id)) {
        $first[$process.Id] = $types
        Write-Host ("  snapshot of {0}: {1:N1} MB held by .NET, {2:N0} kinds of object -> {3}" -f $process.Name, $total, $types.Count, $file) -ForegroundColor Cyan
        return
    }
    $was = $first[$process.Id]
    $grown = foreach ($t in $types.Keys) {
        $old = $was[$t]; $oldBytes = 0L; $oldCount = 0L
        if ($old) { $oldBytes = $old.Bytes; $oldCount = $old.Count }
        [pscustomobject]@{ Type = $t; KB = ($types[$t].Bytes - $oldBytes) / 1KB; More = $types[$t].Count - $oldCount }
    }
    Write-Host ("  snapshot of {0}: {1:N1} MB held by .NET -> {2}" -f $process.Name, $total, $file) -ForegroundColor Cyan
    $top = @($grown | Where-Object { $_.KB -ge 16 } | Sort-Object KB -Descending | Select-Object -First 8)
    if (-not $top.Count) { Write-Host "    nothing has grown since the first one" -ForegroundColor Green; return }
    Write-Host "    grown since the first one:"
    foreach ($g in $top) { Write-Host ("    {0,10:N0} KB {1,8:+#,0;-#,0;0} more  {2}" -f $g.KB, $g.More, $g.Type) }
}

function Save-Snapshots {
    foreach ($p in Get-Watched) { if ($p.Name -ne "Revit" -or $RevitToo) { Save-Snapshot $p } }
}

function Read-Key {
    try { if ([Console]::KeyAvailable) { return [Console]::ReadKey($true).Key.ToString() } } catch { }
    ""
}

$from = Get-Date
$seen = @{}
$warnings = 0
Write-Host "Watching Revit and Konstrui's 3D window every $Every s. S: snapshot, Q: finish. Also written to $csv"
if ($Snapshots) { Save-Snapshots }
$quit = $false
while (-not $quit) {
    $next = (Get-Date).AddSeconds($Every)
    $all = Get-Watched
    $card = Get-CardMemory
    if (-not $all.Count) { Write-Host ("{0:HH:mm:ss}  neither is running" -f (Get-Date)) -ForegroundColor DarkGray }
    foreach ($p in $all) {
        try { $s = Read-Sample $p $card } catch { continue }   # it has just ended
        if (-not $history.ContainsKey($p.Id)) { $history[$p.Id] = New-Object System.Collections.ArrayList }
        [void]$history[$p.Id].Add($s)
        $start = $history[$p.Id][0]
        $seen[$p.Id] = [pscustomobject]@{ Name = $p.Name; First = $start; Last = $s }
        $name = if ($p.Name -eq "Konstrui.Viewer") { "3D window" } else { $p.Name }
        Write-Host ("{0:HH:mm:ss}  {1,-10} {2,7:N0} MB ({3,6:+#,0;-#,0;0})  handles {4,6:N0}  threads {5,4}  GDI {6,5}  USER {7,5}  card {8,6:N0} MB" -f `
            $s.At, $name, $s.MB, [math]::Round($s.MB - $start.MB), $s.Handles, $s.Threads, $s.GDI, $s.USER, $s.Card)
        [string]::Format([Globalization.CultureInfo]::InvariantCulture, "{0:yyyy-MM-dd HH:mm:ss},{1},{2},{3:0.0},{4},{5},{6},{7},{8:0.0}",
            $s.At, $p.Name, $p.Id, $s.MB, $s.Handles, $s.Threads, $s.GDI, $s.USER, $s.Card) |
            Out-File $csv -Append -Encoding utf8 -ErrorAction SilentlyContinue   # open in Excel, perhaps: go on without that line
        foreach ($g in Find-Growth $history[$p.Id]) {
            $key = "$($p.Id) $($g.What)"
            if ($told[$key] -and ((Get-Date) - $told[$key]).TotalMinutes -lt $Window) { continue }
            $told[$key] = Get-Date
            $warnings++
            Write-Host ("  {0} keeps growing: {1} from {2:N0} to {3:N0} in {4} min. Normal while a model opens or is worked on; a leak if you are doing nothing." -f $name, $g.What, $g.From, $g.To, $Window) -ForegroundColor Yellow
        }
    }
    if ($Minutes -gt 0 -and ((Get-Date) - $from).TotalMinutes -ge $Minutes) { break }
    while ((Get-Date) -lt $next -and -not $quit) {
        switch (Read-Key) { "Q" { $quit = $true } "S" { Save-Snapshots } }
        Start-Sleep -Milliseconds 100
    }
}
if ($Snapshots) { Save-Snapshots }
Write-Host ""
foreach ($k in $seen.Keys) {
    $x = $seen[$k]
    Write-Host ("{0} ({1}), {2:N0} min: memory {3:N0} -> {4:N0} MB, handles {5:N0} -> {6:N0}, threads {7} -> {8}, GDI {9} -> {10}, USER {11} -> {12}, card {13:N0} -> {14:N0} MB" -f `
        $x.Name, $k, ($x.Last.At - $x.First.At).TotalMinutes, $x.First.MB, $x.Last.MB, $x.First.Handles, $x.Last.Handles, $x.First.Threads, $x.Last.Threads, $x.First.GDI, $x.Last.GDI, $x.First.USER, $x.Last.USER, $x.First.Card, $x.Last.Card)
}
if ($warnings) { Write-Host "$warnings warning(s): see the yellow lines above." -ForegroundColor Yellow }
elseif (((Get-Date) - $from).TotalMinutes -ge $Window) { Write-Host "Nothing kept growing." -ForegroundColor Green }
else { Write-Host "Too short to judge growth: that takes $Window minutes." }
