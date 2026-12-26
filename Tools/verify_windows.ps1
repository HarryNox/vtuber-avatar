# Checks the Windows build on a real PC and writes the measured results to check-result.txt.
#   powershell -ExecutionPolicy Bypass -File verify_windows.ps1 -App C:\path\VTuberAvatar.exe -Vrm model.vrm [-Video face.mp4] [-Camera]
# The video part never opens a camera. With -Camera the app also opens the first camera of the PC, virtual ones included,
# and a person has to be in front of it. Windows open and close by themselves (about 2 minutes, 5 with the camera).
param(
    [Parameter(Mandatory = $true)][string]$App,
    [Parameter(Mandatory = $true)][string]$Vrm,
    [string]$Video = "",
    [string]$Out = (Join-Path $env:TEMP "vtuber-check"),
    [int]$Seconds = 40,
    [switch]$Camera
)
$ErrorActionPreference = "Stop"
$App = (Resolve-Path $App).Path
$Vrm = (Resolve-Path $Vrm).Path
if ($Video) { $Video = (Resolve-Path $Video).Path }
$marker = Join-Path $Out ".vtuber-check"
if ((Test-Path $Out) -and -not (Test-Path $marker)) { throw "The output folder exists and was not made by this script: $Out" }
if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
New-Item -ItemType Directory -Force $Out | Out-Null
New-Item -ItemType File $marker | Out-Null
$report = Join-Path $Out "check-result.txt"
$script:failed = 0

# Names of the user and the PC never reach the report.
function Clean([string]$text) {
    foreach ($pair in @(@($env:USERPROFILE, "~"), @($env:USERPROFILE.Replace("\", "/"), "~"), @($env:COMPUTERNAME, "PC"), @($env:USERNAME, "user"))) {
        if ($pair[0] -and $pair[0].Length -ge 3) { $text = $text -replace [regex]::Escape($pair[0]), $pair[1] }
    }
    return $text
}
function Say([string]$text) { $text = Clean $text; Write-Host $text; Add-Content -Path $report -Value $text -Encoding UTF8 }
function Check([string]$name, [bool]$ok, [string]$detail) {
    if (-not $ok) { $script:failed++ }
    Say ("{0} {1}: {2}" -f $(if ($ok) { "PASS" } else { "FAIL" }), $name, $detail)
}
function Quoted([string[]]$items) { return ($items | ForEach-Object { if ($_ -match "\s") { '"' + $_ + '"' } else { $_ } }) -join " " }

# Runs the verification mode and returns its folder.
function Measure-App([string]$name, [string[]]$options, [int]$limit, [switch]$Window) {
    $dir = Join-Path $Out $name
    New-Item -ItemType Directory -Force $dir | Out-Null
    # Typed on purpose: an array of one item that comes out of "if" turns into a plain string, and adding to it joins everything.
    [string[]]$mode = if ($Window) { "-screen-fullscreen", "0" } else { "-batchmode" }
    [string[]]$all = $mode + @("-vtTest", "-vtOut", $dir, "-vtSettings", (Join-Path $dir "settings.json"), "-logFile", (Join-Path $dir "player.log"), "-vtVrm", $Vrm) + $options
    # Without -vtTest as an argument of its own the app starts normally and opens the camera and the microphone.
    if ($all -cnotcontains "-vtTest" -or $all.Count -ne $mode.Count + 9 + $options.Count) { throw "The arguments of the app are broken, so it was not started: $($all.Count) arguments" }
    if ($options -ccontains "-vtCamera" -and -not $Camera) { throw "The camera may only be opened with -Camera" }
    $p = Start-Process -FilePath $App -ArgumentList (Quoted $all) -PassThru
    $null = $p.Handle
    # The verification mode writes test.log as soon as it starts. If it does not, stop the app at once.
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path (Join-Path $dir "test.log")) -and -not $p.HasExited -and $watch.Elapsed.TotalSeconds -lt 20) { Start-Sleep -Milliseconds 200 }
    if (-not (Test-Path (Join-Path $dir "test.log"))) {
        if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
        Check "$name started" $false "the verification mode did not start, so the app was stopped"
        Say "RESULT: stopped"
        exit 1
    }
    $done = $p.WaitForExit($limit * 1000)
    if (-not $done) { Stop-Process -Id $p.Id -Force }
    Check "$name finished" ($done -and $p.ExitCode -eq 0) $(if ($done) { "exit code $($p.ExitCode)" } else { "still running after $limit s" })
    if (Test-Path (Join-Path $dir "test.log")) { Get-Content (Join-Path $dir "test.log") -Encoding UTF8 | ForEach-Object { Say "    $_" } }
    return $dir
}
function Median($values) { $v = @($values | Sort-Object); if ($v.Count -eq 0) { return 0 } return $v[[int][math]::Floor(($v.Count - 1) / 2)] }
function Summary([string]$name, [string]$dir, [double]$minFound) {
    $csv = Join-Path $dir "log.csv"
    if (-not (Test-Path $csv)) { Check "$name log.csv" $false "missing"; return }
    $rows = @(Import-Csv $csv | Select-Object -Skip 60 | Where-Object { $_.R_a_clear })
    if ($rows.Count -lt 100) { Check "$name log.csv" $false "only $($rows.Count) rows"; return }
    $num = { param($c) $rows | ForEach-Object { [double]::Parse($_.$c, [Globalization.CultureInfo]::InvariantCulture) } }
    $found = (& $num "found" | Measure-Object -Average).Average
    $body = (& $num "body_found" | Measure-Object -Average).Average
    $yaw = & $num "bone_yaw" | Measure-Object -Minimum -Maximum
    $track = Median (& $num "track_fps"); $render = Median (& $num "render_fps"); $ms = Median (& $num "process_ms")
    Check "$name face" ($found -ge $minFound) ("face found {0:P1}, body found {1:P1}" -f $found, $body)
    Check "$name speed" ($track -ge 20 -and $render -ge 30) ("render {0:0.0} fps, face tracking {1:0.0} fps, {2:0.0} ms, body {3:0.0} fps" -f $render, $track, $ms, (Median (& $num "body_fps")))
    Check "$name head moves the avatar" (($yaw.Maximum - $yaw.Minimum) -gt 3) ("avatar head turned over {0:0.0} degrees" -f ($yaw.Maximum - $yaw.Minimum))
}

$os = Get-CimInstance Win32_OperatingSystem
Say "VTuber Avatar check"
Say ("OS: {0} build {1}" -f $os.Caption, $os.BuildNumber)
Say ("CPU: {0}, memory {1:0} GB" -f (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim(), ($os.TotalVisibleMemorySize / 1MB))
Get-CimInstance Win32_VideoController | ForEach-Object { Say ("GPU: {0} driver {1}" -f $_.Name, $_.DriverVersion) }

if ($Video) {
    Say "--- video and Spout"
    $dir = Measure-App "video" @("-vtVideo", $Video, "-vtRealtime", "1", "-vtSender", "1", "-vtSeconds", "$Seconds", "-vtCaptureEvery", "300") ($Seconds + 90)
    Summary "video" $dir 0.9
    $line = Select-String -Path (Join-Path $dir "test.log") -Pattern "spout check: received.*sent \[clear ([0-9.]+)%.*received \[clear ([0-9.]+)%.*alpha differs in ([0-9.]+)%" | Select-Object -First 1
    if ($line) {
        $g = $line.Matches[0].Groups
        $ok = [double]$g[2].Value -gt 5 -and [math]::Abs([double]$g[1].Value - [double]$g[2].Value) -lt 1 -and [double]$g[3].Value -lt 3
        Check "spout transparency" $ok ("clear pixels sent {0}%, received {1}%, alpha differs in {2}% of the pixels" -f $g[1].Value, $g[2].Value, $g[3].Value)
    } else { Check "spout transparency" $false "the app did not receive its own Spout output" }

    Say "--- settings panel in small windows (a window changes its size for about 20 seconds)"
    $sizes = "1280x720", "1700x500", "900x600", "700x940", "640x480", "600x800"
    $dir = Measure-App "panel" @("-vtVideo", $Video, "-vtRealtime", "1", "-vtUiShots", "1", "-vtUiSizes", ($sizes -join ",")) 120 -Window
    $layouts = @(Select-String -Path (Join-Path $dir "test.log") -Pattern "^ui layout" -ErrorAction SilentlyContinue | ForEach-Object { $_.Line })
    $good = @($layouts | Where-Object { $_ -match "overlap=False inside=True" })
    Check "panel beside or below the avatar" ($layouts.Count -eq $sizes.Count -and $good.Count -eq $sizes.Count) "$($good.Count) of $($sizes.Count) window sizes"
}

if ($Camera) {
    Say "--- camera"
    $cameras = @(Get-PnpDevice -Class Camera, Image -Status OK -ErrorAction SilentlyContinue)
    Say "cameras known to Windows (virtual ones are not counted): $($cameras.Count)"
    $dir = Measure-App "camera" @("-vtCamera", "any", "-vtSender", "1", "-vtSeconds", "$Seconds", "-vtCaptureEvery", "0") ($Seconds + 90)
    Summary "camera" $dir 0.5

    Say "--- normal use: start, second start while the camera is in use, close, settings"
    $settings = Join-Path $Out "settings.json"
    $json = @{ version = 4; vrmPath = $Vrm; uiScale = 1.1; outputWidth = 1280; outputHeight = 720 } | ConvertTo-Json
    [IO.File]::WriteAllText($settings, $json, (New-Object Text.UTF8Encoding($false)))
    function Start-Normal([string]$log, [string]$file) { $p = Start-Process -FilePath $App -ArgumentList (Quoted @("-vtSettings", $file, "-logFile", $log)) -PassThru; $null = $p.Handle; return $p }
    function Close-Normal($p, [string]$name) {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $p.Refresh()
        $asked = $p.CloseMainWindow()
        $done = $p.WaitForExit(20000)
        if (-not $done) { Stop-Process -Id $p.Id -Force }
        Check "$name closes" ($asked -and $done -and $p.ExitCode -eq 0) $(if ($done) { "closed in $([int]$watch.ElapsedMilliseconds) ms, exit code $($p.ExitCode)" } else { "still running after 20 s" })
    }
    $log1 = Join-Path $Out "normal1.log"; $log2 = Join-Path $Out "normal2.log"; $log3 = Join-Path $Out "busy.log"
    $first = Start-Normal $log1 $settings
    Start-Sleep 25
    $busySettings = Join-Path $Out "busy-settings.json"
    Copy-Item $settings $busySettings
    $second = Start-Normal $log3 $busySettings
    Start-Sleep 25
    Close-Normal $second "second window"
    Say "    with the camera in use: $((Select-String -Path $log3 -Pattern 'tracking status' -Encoding UTF8 | ForEach-Object { $_.Line }) -join ' / ')"
    Start-Sleep 15
    Close-Normal $first "first window"
    $after = Get-Content $settings -Raw -Encoding UTF8 | ConvertFrom-Json
    Check "settings saved" ($after.vrmPath -eq $Vrm -and [math]::Abs($after.uiScale - 1.1) -lt 0.001 -and $null -ne $after.eyeCloseEase) "version $($after.version), uiScale $($after.uiScale), front registered: $($after.calibration.valid)"
    $again = Start-Normal $log2 $settings
    Start-Sleep 20
    Close-Normal $again "restart"
    foreach ($log in $log1, $log2, $log3) {
        $text = Get-Content $log -Encoding UTF8
        $text | Where-Object { $_ -match "^\[VTuber\]" } | ForEach-Object { Say "    $([IO.Path]::GetFileName($log)): $_" }
        $errors = @($text | Where-Object { $_ -match "Exception|^Crash|error CS|Shader error" })
        Check "$([IO.Path]::GetFileName($log)) has no errors" ($errors.Count -eq 0) $(if ($errors.Count) { $errors[0] } else { "none" })
    }
    $loaded = @($log1, $log2 | Where-Object { Select-String -Path $_ -Pattern "\[VTuber\] avatar loaded" -Quiet }).Count
    Check "avatar loads at start" ($loaded -eq 2) "$loaded of 2 starts"
} else { Say "--- camera and normal use: skipped (needs -Camera)" }

# The files that go with the report, without pictures from the camera.
$pack = Join-Path $Out "check-files"
New-Item -ItemType Directory -Force $pack | Out-Null
foreach ($name in "video", "panel", "camera") {
    $from = Join-Path $Out $name
    if (-not (Test-Path $from)) { continue }
    foreach ($file in "log.csv", "test.log", "player.log") {
        if (Test-Path (Join-Path $from $file)) { Set-Content -Path (Join-Path $pack "$name-$file") -Value (Clean (Get-Content (Join-Path $from $file) -Raw -Encoding UTF8)) -Encoding UTF8 }
    }
    Get-ChildItem $from | Where-Object { $_.Name -match "^(spout|ui)_.*\.png$" } | ForEach-Object { Copy-Item $_.FullName (Join-Path $pack "$name-$($_.Name)") }
}
foreach ($log in @($log1, $log2, $log3 | Where-Object { $_ })) { Set-Content -Path (Join-Path $pack ([IO.Path]::GetFileName($log))) -Value (Clean (Get-Content $log -Raw -Encoding UTF8)) -Encoding UTF8 }
Say $(if ($script:failed) { "RESULT: $($script:failed) checks failed" } else { "RESULT: all checks passed" })
Copy-Item $report $pack
Compress-Archive -Path (Join-Path $pack "*") -DestinationPath (Join-Path $Out "check-files.zip") -Force
Write-Host "Report: $report"
Write-Host "Files:  $(Join-Path $Out 'check-files.zip')"
exit $script:failed
