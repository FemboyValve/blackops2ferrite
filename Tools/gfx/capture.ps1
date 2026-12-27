<#
.SYNOPSIS
    Captures the T6 graphics evidence poses (Docs/T6GraphicsPortPlan.md M0) on each requested backend.

.DESCRIPTION
    One FerriteLauncher run per pose and backend (the launcher writes one screenshot per run, at a frame index):

      town-start         gameplay   Tests/Flow/gfx_town_poses.txt (live: prefixed with the MP front end's ZOMBIES switch)
      town-volume55      inspection BlackOps2Inspection.femproj, static camera 0 -300 60 0 0 (outside Town's playable area)
      prison-inspection  inspection BlackOps2Inspection.femproj, zm_prison (zclassic)
      raid-spawn         gameplay   Tests/Flow/gfx_raid_poses.txt

    A gameplay pose runs the flow (T6_UI_SCRIPT) cut after its `log gfx pose <name>` marker and held there; the
    screenshot must fall after the marker and before the last proof of the pose (the hold re-proves it every 10
    frames with a tick-stamped log line); the script checks both in the log and names the ticks when it misses. Each <pose>.png gets <pose>.lum.json (lum.py) next to it,
    and every backend directory gets capture.json (the runs, frames, logs).

    The launcher runs from a copy of bin/x64/Release (-RunRoot), unfocused (FERRITE_NO_FOREGROUND=1,
    SDL_WINDOW_ACTIVATE_WHEN_SHOWN=0, SDL_WINDOW_ACTIVATE_WHEN_RAISED=0), with no input injection (the scripted player
    drives the client from inside its frame). Only one FerriteLauncher may run on the machine: the script waits while
    another one is running (-WaitMinutes) and never stops it.

    Metal: run on the Mac with pwsh and -Backend metal (the native launcher in bin/posix/Release, in place).

.EXAMPLE
    pwsh Tools/gfx/capture.ps1 -Label run1
    pwsh Tools/gfx/capture.ps1 -Backend dx12 -Pose town-start -Label run2 -OutRoot <repo>/build/t6-gfx-m0-20261010/capture
#>
param(
    [string[]]$Backend = @('dx12', 'vulkan'),            # dx12, vulkan, metal (comma-separated works with -File too)
    [string[]]$Pose = @('town-start', 'town-volume55', 'raid-spawn'),
    [string]$Label = 'run1',
    [string]$OutRoot,
    [string]$GameDirectory,
    [string]$LauncherSource,
    [string]$RunRoot = (Join-Path ([IO.Path]::GetTempPath()) 't6-gfx-launcher'),
    [ValidateRange(0, 1000000)][int]$GameplayFrame = 0,    # 0: the pose's own default (the table below)
    [ValidateRange(100, 1000000)][int]$InspectionFrame = 600,
    [ValidateRange(0, 600)][int]$WaitMinutes = 60,
    [ValidateRange(1, 10000)][int]$HoldSteps = 300,      # 10 frames each
    [string]$Python = 'python',
    [string[]]$LauncherArgs = @(),                       # extra launcher arguments (e.g. --gpu-validation)
    [ValidateSet('Converted', 'Original')][string]$WorldPrograms = ''
)
$ErrorActionPreference = 'Stop'
$toolRoot = $PSScriptRoot
$projectRoot = [IO.Path]::GetFullPath((Join-Path $toolRoot '../..'))
$engineRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot '../..'))
if (!$OutRoot) { $OutRoot = Join-Path $engineRoot ('build/t6-gfx-' + (Get-Date -Format 'yyyyMMdd') + '/capture') }
if (!$LauncherSource) { $LauncherSource = Join-Path $engineRoot 'bin/x64/Release' }
if (!$GameDirectory) {
    $pointer = Join-Path $projectRoot 'main/GameDirectory.txt'
    $GameDirectory = if (Test-Path -LiteralPath $pointer) { (Get-Content -LiteralPath $pointer -TotalCount 1).Trim() }
                     else { 'C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II' }
}
$Backend = @($Backend | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$Pose = @($Pose | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($b in $Backend) { if ($b -notin 'dx12', 'vulkan', 'metal') { throw "Unknown backend '$b' (dx12, vulkan, metal)." } }
foreach ($p in $Pose) { if ($p -notin 'town-start', 'town-volume55', 'prison-inspection', 'raid-spawn') { throw "Unknown pose '$p' (town-start, town-volume55, prison-inspection, raid-spawn)." } }
$onMac = $IsMacOS -eq $true
if ($Backend -contains 'metal' -and !$onMac) { throw 'Metal captures run on macOS only (pwsh Tools/gfx/capture.ps1 -Backend metal on the Mac).' }
if ($onMac -and ($Backend | Where-Object { $_ -ne 'metal' })) { throw 'On macOS only -Backend metal is available.' }

# The poses (Tools/gfx/README.md lists the same table for the retail references). Frame: the screenshot's engine frame
# index per backend. The flow's tick follows the engine frame: under --frames the engine loads the level without
# presenting, so neither advances while it loads (town-start marker at tick ~1341..1381, raid-spawn ~669..673). The hold
# proves the pose for 3000 frames after the marker. The frame is a calibration, not a contract: a run whose screenshot
# misses the proven window fails and names the ticks (-GameplayFrame overrides).
$poses = [ordered]@{
    'town-start'        = @{ Kind = 'gameplay'; Flow = 'gfx_town_poses.txt'; ZombiesSwitch = $true; Frame = @{ dx12 = 1450; vulkan = 1450; metal = 1450 } }
    'town-volume55'     = @{ Kind = 'inspection'; Map = 'zm_transit'; Group = 'zsurvival'; Location = 'town'; GameType = 'zstandard'; Camera = '0 -300 60 0 0' }
    'prison-inspection' = @{ Kind = 'inspection'; Map = 'zm_prison'; Group = 'zclassic'; Location = $null; GameType = $null; Camera = $null }
    'raid-spawn'        = @{ Kind = 'gameplay'; Flow = 'gfx_raid_poses.txt'; ZombiesSwitch = $false; Frame = @{ dx12 = 900; vulkan = 900; metal = 900 } }
}
# The live process boots the MP front end; the headless Zombies flows start on the Zombies one (--product=zm).
$zombiesSwitch = @('until text SYSTEM LINK 180000', 'click ZOMBIES', 'until text YES 30000', 'click YES', 'until text SYSTEM LINK 180000', 'frames 30')

function Wait-LauncherSlot {
    $deadline = (Get-Date).AddMinutes($WaitMinutes)
    while ($true) {
        $running = @(Get-Process -Name FerriteLauncher -ErrorAction SilentlyContinue)
        if ($running.Count -eq 0) { return }
        if ((Get-Date) -ge $deadline) { throw "Another FerriteLauncher is still running (pid $($running.Id -join ', ')); not starting one." }
        Write-Host "waiting: FerriteLauncher pid $($running.Id -join ', ') is running"
        Start-Sleep -Seconds 30
    }
}

function Copy-Launcher {
    if ($onMac) { return }
    New-Item -ItemType Directory -Force -Path $RunRoot | Out-Null
    Get-ChildItem -LiteralPath $LauncherSource -File | Where-Object { $_.Name -eq 'FerriteLauncher.exe' -or $_.Extension -in '.dll', '.json' } |
        Copy-Item -Destination $RunRoot -Force
}

function Invoke-Launcher([string[]]$Arguments, [hashtable]$Environment, [string]$LogPath) {
    $script:launcherExit = $null   # set from the process once it exits; a pose never reports a previous pose's code
    Wait-LauncherSlot
    $names = @('FERRITE_NO_FOREGROUND', 'SDL_WINDOW_ACTIVATE_WHEN_SHOWN', 'SDL_WINDOW_ACTIVATE_WHEN_RAISED', 'T6_GAME_DIR') + @($Environment.Keys)
    $saved = @{}
    foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
    try {
        $env:FERRITE_NO_FOREGROUND = '1'
        $env:SDL_WINDOW_ACTIVATE_WHEN_SHOWN = '0'
        $env:SDL_WINDOW_ACTIVATE_WHEN_RAISED = '0'
        $env:T6_GAME_DIR = $GameDirectory
        foreach ($key in $Environment.Keys) {
            if ($null -eq $Environment[$key]) { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
            else { [Environment]::SetEnvironmentVariable($key, $Environment[$key], 'Process') }
        }
        if ($onMac) {
            # The posix launcher in place (Tools/run_macos.sh documents the .NET 11 / DOTNET_ROOT prerequisites).
            $posix = Join-Path $engineRoot 'bin/posix/Release'
            $launcher = @('FerriteLauncher') | ForEach-Object { Join-Path $posix $_ } |
                Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
            if (!$launcher) { throw "No native Release launcher in $posix (see main/README.md)." }
            Push-Location $posix
            try { & $launcher @Arguments *> $LogPath; $script:launcherExit = $LASTEXITCODE } finally { Pop-Location }
        } else {
            $process = Start-Process -FilePath (Join-Path $RunRoot 'FerriteLauncher.exe') -ArgumentList $Arguments -NoNewWindow -PassThru `
                -RedirectStandardOutput $LogPath -RedirectStandardError "$LogPath.err"
            $null = $process.Handle   # keeps the exit code readable after the process ends
            try { $process.PriorityClass = 'BelowNormal' } catch { }
            $process.WaitForExit()
            $script:launcherExit = $process.ExitCode
        }
    } finally {
        foreach ($name in $names) {
            if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
            else { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
        }
    }
}

function Get-LogText([string]$LogPath) {
    $text = Get-Content -LiteralPath $LogPath -Raw -ErrorAction SilentlyContinue
    if (Test-Path -LiteralPath "$LogPath.err") { $text += "`n" + (Get-Content -LiteralPath "$LogPath.err" -Raw -ErrorAction SilentlyContinue) }
    return [string]$text
}

function Convert-Capture([string]$Bitmap, [string]$Png, [string]$LumJson) {
    & $Python -c "import sys; from PIL import Image; Image.open(sys.argv[1]).convert('RGB').save(sys.argv[2])" $Bitmap $Png
    if ($LASTEXITCODE -ne 0) { throw "BMP -> PNG failed for $Bitmap" }
    & $Python (Join-Path $toolRoot 'lum.py') $Png --json $LumJson
    if ($LASTEXITCODE -ne 0) { throw "lum.py failed for $Png" }
}

Copy-Launcher
$failures = @()
foreach ($backendName in $Backend) {
    $outDir = [IO.Path]::GetFullPath((Join-Path $OutRoot "$Label/$backendName"))
    New-Item -ItemType Directory -Force -Path $outDir | Out-Null
    $backendArgs = @(switch ($backendName) { 'vulkan' { '--vulkan' } 'metal' { '--metal' } })
    $effectiveWorldPrograms = if ($WorldPrograms) { $WorldPrograms } elseif ($env:T6_WORLD_PROGRAMS) { $env:T6_WORLD_PROGRAMS } else { $null }
    $manifest = [ordered]@{ label = $Label; backend = $backendName; worldPrograms = $effectiveWorldPrograms; engineRoot = $engineRoot; launcher = $LauncherSource;
                            gameDirectory = $GameDirectory; recordedUtc = [DateTime]::UtcNow.ToString('o'); poses = [ordered]@{} }
    foreach ($name in $Pose) {
        try {
            $spec = $poses[$name]
            $bitmap = Join-Path $outDir "$name.bmp"
            $log = Join-Path $outDir "$name.log"
            Remove-Item -LiteralPath $bitmap, $log, "$log.err" -ErrorAction SilentlyContinue
            $environment = @{}
            if ($spec.Kind -eq 'gameplay') {
                $marker = "log gfx pose $name"
                $lines = Get-Content -LiteralPath (Join-Path $projectRoot "Tests/Flow/$($spec.Flow)")
                $cut = [Array]::IndexOf($lines, $marker)
                if ($cut -lt 0) { throw "$($spec.Flow) has no '$marker' line." }
                $script = @()
                if ($spec.ZombiesSwitch) { $script += $zombiesSwitch }
                $script += $lines[0..$cut]
                # Hold: every 10 frames the pose is proven again and a tick-stamped line is logged, so the log places the
                # screenshot between two proven ticks (a pose lost before the screenshot ends the script with FAIL).
                $proof = @($lines[0..$cut] | Where-Object { $_ -like 'until pose *' })
                if ($proof.Count -eq 0) { throw "$($spec.Flow) has no 'until pose' line before '$marker'." }
                $words = $proof[-1].Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
                $hold = "until pose $($words[2..6] -join ' ') 2 1000"
                for ($i = 0; $i -lt $HoldSteps; ++$i) { $script += $hold; $script += "log gfx hold $name"; $script += 'frames 10' }
                $script += 'quit'   # the launcher's --frames ends the run first; quit bounds it if it does not
                $scriptPath = Join-Path $outDir "$name.flow.txt"
                Set-Content -LiteralPath $scriptPath -Value $script -Encoding ascii
                $environment['T6_UI_SCRIPT'] = $scriptPath
                $environment['T6_DIAG_SETVIEWPOS'] = '1'
                $frame = if ($GameplayFrame -gt 0) { $GameplayFrame } else { $spec.Frame[$backendName] }
                $arguments = @("--engine-root=$engineRoot", "--project=$(Join-Path $projectRoot 'BlackOps2CSharp.femproj')")
            } else {
                $environment['T6_STATIC_INSPECTION_MAP'] = $spec.Map
                $environment['T6_STATIC_INSPECTION_GROUP'] = $spec.Group
                $environment['T6_STATIC_INSPECTION_LOCATION'] = $spec.Location
                $environment['T6_STATIC_INSPECTION_GAMETYPE'] = $spec.GameType
                $environment['T6_STATIC_INSPECTION_CAMERA'] = $spec.Camera
                $frame = $InspectionFrame
                $arguments = @("--engine-root=$engineRoot", "--project=$(Join-Path $projectRoot 'BlackOps2Inspection.femproj')", '--editor')
            }
            if ($WorldPrograms) { $environment['T6_WORLD_PROGRAMS'] = $WorldPrograms }
            $arguments += @($backendArgs) + @($LauncherArgs) + @("--frames=$($frame + 30)", "--screenshot-frame=$frame", "--screenshot-path=$bitmap")
            $worldProgramsSuffix = if ($effectiveWorldPrograms) { ", worldPrograms=$effectiveWorldPrograms" } else { '' }
            Write-Host "capture $Label/$backendName/$name ($($spec.Kind), frame $frame$worldProgramsSuffix)"
            $started = Get-Date
            Invoke-Launcher $arguments $environment $log
            $text = Get-LogText $log
            $written = [regex]::Match($text, '\[screenshot\] wrote (\d+)x(\d+) to .+ \(frame (\d+)')
            if (!$written.Success -or !(Test-Path -LiteralPath $bitmap)) {
                $exit = if ($null -eq $script:launcherExit) { 'unknown' } else { '0x{0:x8}' -f [int]$script:launcherExit }
                throw "$name/${backendName}: no screenshot (launcher exit code $exit; see $log)"
            }
            if ($spec.Kind -eq 'gameplay') {
                $reached = [regex]::Match($text, "T6 UI script: gfx pose $([regex]::Escape($name)) \(tick (\d+)\)")
                if (!$reached.Success -or $reached.Index -gt $written.Index) {
                    $tick = if ($reached.Success) { $reached.Groups[1].Value } else { 'never' }
                    throw "$name/${backendName}: the screenshot (frame $($written.Groups[3].Value)) came before the pose marker (tick $tick); raise -GameplayFrame (see $log)"
                }
                $holds = [regex]::Matches($text, "T6 UI script: gfx hold $([regex]::Escape($name)) \(tick (\d+)\)")
                $before = @($holds | Where-Object { $_.Index -lt $written.Index })
                $after = @($holds | Where-Object { $_.Index -gt $written.Index })
                if ($after.Count -eq 0) {
                    $last = if ($holds.Count) { $holds[$holds.Count - 1].Groups[1].Value } else { $reached.Groups[1].Value }
                    throw "$name/${backendName}: the pose was not proven after the screenshot (frame $($written.Groups[3].Value); last proof tick $last); lower -GameplayFrame (see $log)"
                }
                $poseTick = [int]$reached.Groups[1].Value
                $shotTick = if ($before.Count) { [int]$before[$before.Count - 1].Groups[1].Value } else { $poseTick }
            } else {
                $ready = $text.IndexOf('T6 static inspection world ready:')
                if ($ready -lt 0 -or $ready -gt $written.Index) { throw "$name/${backendName}: the screenshot came before the inspection world was ready; raise -InspectionFrame (see $log)" }
                $poseTick = $null; $shotTick = $null
            }
            $png = Join-Path $outDir "$name.png"
            Convert-Capture $bitmap $png (Join-Path $outDir "$name.lum.json")
            Remove-Item -LiteralPath $bitmap
            $manifest.poses[$name] = [ordered]@{ kind = $spec.Kind; png = "$name.png"; lum = "$name.lum.json"; log = "$name.log";
                screenshotFrame = [long]$written.Groups[3].Value; poseMarkerTick = $poseTick; lastProofTickBeforeScreenshot = $shotTick;
                size = "$($written.Groups[1].Value)x$($written.Groups[2].Value)"; seconds = [int]((Get-Date) - $started).TotalSeconds;
                arguments = $arguments; environment = $environment }
        } catch {
            # One pose failing does not stop the others; the run fails at the end.
            $failures += "$Label/$backendName/${name}: $($_.Exception.Message)"
            $manifest.poses[$name] = [ordered]@{ kind = $spec.Kind; failed = $_.Exception.Message; log = "$name.log" }
            Write-Host "FAILED $Label/$backendName/${name}: $($_.Exception.Message)"
        }
    }
    # A run of some poses keeps the other poses' entries of an earlier run with the same label and backend.
    $manifestPath = Join-Path $outDir 'capture.json'
    if (Test-Path -LiteralPath $manifestPath) {
        $previous = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        foreach ($entry in $previous.poses.PSObject.Properties) {
            if (!$manifest.poses.Contains($entry.Name)) { $manifest.poses[$entry.Name] = $entry.Value }
        }
    }
    $manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding utf8
}
if ($failures.Count) { throw ('capture failed:' + [Environment]::NewLine + ($failures -join [Environment]::NewLine)) }
