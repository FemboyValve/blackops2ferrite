<#
.SYNOPSIS
    Benchmarks Converted vs Original T6 world-program modes across raid-spawn, prison-inspection,
    and 12-bot mp_raid combat, then runs tools/bench/bo2_world_programs_gate.py (B10).

.DESCRIPTION
    For each requested mode (Converted, Original via $env:T6_WORLD_PROGRAMS) and scenario:
      - raid-spawn            mp_raid gameplay pose (Tests/Flow/gfx_raid_poses.txt)
      - prison-inspection     zm_prison inspection (BlackOps2Inspection.femproj, --group=zclassic)
      - mp_raid-combat-12bots deterministic 12-bot mp_raid combat profile

    Collects CPU frame time (ms), GPU frame time (ms), draw count, PSO count, VRAM (MiB),
    and peak process RAM (MiB) into <OutRoot>/<Backend>/converted.metrics.json and
    <OutRoot>/<Backend>/original.metrics.json, then evaluates the performance gate via
    tools/bench/bo2_world_programs_gate.py.

.EXAMPLE
    powershell -File projects/BlackOps2CSharp/Tools/perf/run_world_programs_bench.ps1 -Backend dx12
    powershell -File projects/BlackOps2CSharp/Tools/perf/run_world_programs_bench.ps1 -Backend vulkan -DryRun
#>
param(
    [ValidateSet('dx12', 'vulkan')][string]$Backend = 'dx12',
    [string[]]$Scenarios = @('raid-spawn', 'prison-inspection', 'mp_raid-combat-12bots'),
    [string[]]$Modes = @('Converted', 'Original'),
    [string]$OutRoot,
    [string]$GameDirectory,
    [string]$LauncherSource,
    [ValidateRange(60, 100000)][int]$PoseWarmupFrames = 120,
    [ValidateRange(30, 100000)][int]$PoseMeasureFrames = 300,
    [ValidateRange(10, 600)][int]$CombatWarmupSeconds = 30,
    [ValidateRange(10, 1200)][int]$CombatMeasureSeconds = 60,
    [ValidateRange(60, 86400)][int]$TimeoutSeconds = 1800,
    [string]$PrisonInspectionCamera = '0 0 120 0 0',
    [double]$MaxFrameRatio = 1.15,
    [double]$MaxVramDeltaMib = 256.0,
    [double]$MaxRamDeltaMib = 256.0,
    [double]$MaxDrawRatio = 0.0,
    [int]$MaxPsoCount = 0,
    [string]$Python = 'python',
    [string[]]$LauncherArgs = @(),
    [switch]$DryRun,
    [switch]$SkipGate
)
$ErrorActionPreference = 'Stop'

$toolRoot = $PSScriptRoot
$projectRoot = [IO.Path]::GetFullPath((Join-Path $toolRoot '../..'))
$engineRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot '../..'))
$gateScript = Join-Path $engineRoot 'tools/bench/bo2_world_programs_gate.py'

if (!(Test-Path -LiteralPath $gateScript)) {
    throw "Gate script not found: $gateScript"
}
if (!$OutRoot) {
    $OutRoot = Join-Path $engineRoot ('build/t6-world-programs-bench-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$OutRoot = [IO.Path]::GetFullPath($OutRoot)

if (!$LauncherSource) {
    $LauncherSource = Join-Path $engineRoot 'bin/x64/Release'
}
$launcherExe = Join-Path $LauncherSource 'FerriteLauncher.exe'

if (!$GameDirectory) {
    $pointer = Join-Path $projectRoot 'main/GameDirectory.txt'
    $GameDirectory = if (Test-Path -LiteralPath $pointer) {
        (Get-Content -LiteralPath $pointer -TotalCount 1).Trim()
    } else {
        'H:/SteamLibrary/steamapps/common/Call of Duty Black Ops II'
    }
}

$Scenarios = @($Scenarios | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$Modes = @($Modes | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$validScenarios = @('raid-spawn', 'prison-inspection', 'mp_raid-combat-12bots')
foreach ($s in $Scenarios) {
    if ($s -notin $validScenarios) {
        throw "Unknown scenario '$s' (valid: $($validScenarios -join ', '))."
    }
}
foreach ($m in $Modes) {
    if ($m -notin @('Converted', 'Original')) {
        throw "Unknown world-programs mode '$m' (valid: Converted, Original)."
    }
}

$backendFlag = if ($Backend -eq 'vulkan') { '--vulkan' } else { '--dx12' }
$backendOutDir = Join-Path $OutRoot $Backend
if (!$DryRun) {
    [IO.Directory]::CreateDirectory($backendOutDir) | Out-Null
}

function Get-MedianValue([double[]]$Values) {
    if (!$Values -or $Values.Count -eq 0) { return 0.0 }
    $sorted = @($Values | Sort-Object)
    $n = $sorted.Count
    if (($n % 2) -eq 1) { return [double]$sorted[[int][Math]::Floor($n / 2)] }
    return 0.5 * ([double]$sorted[($n / 2) - 1] + [double]$sorted[$n / 2])
}

function Get-PercentileValue([double[]]$Values, [double]$Percent) {
    if (!$Values -or $Values.Count -eq 0) { return 0.0 }
    $sorted = @($Values | Sort-Object)
    $pos = ($sorted.Count - 1) * ($Percent / 100.0)
    $lo = [int][Math]::Floor($pos)
    $hi = [int][Math]::Ceiling($pos)
    if ($lo -eq $hi) { return [double]$sorted[$lo] }
    return [double]$sorted[$lo] + ([double]$sorted[$hi] - [double]$sorted[$lo]) * ($pos - $lo)
}

function Get-FirstNumericColumn([object[]]$Rows, [string[]]$CandidateNames) {
    if (!$Rows -or $Rows.Count -eq 0) { return $null }
    $props = $Rows[0].PSObject.Properties.Name
    foreach ($name in $CandidateNames) {
        if ($name -in $props) { return $name }
    }
    return $null
}

function Get-ColumnNumbers([object[]]$Rows, [string]$ColumnName) {
    $vals = New-Object System.Collections.Generic.List[double]
    foreach ($row in $Rows) {
        $raw = $row.$ColumnName
        if ($null -eq $raw) { continue }
        $s = $raw.ToString().Trim()
        if ($s.Length -eq 0) { continue }
        $parsed = 0.0
        if ([double]::TryParse($s, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$parsed)) {
            if (![double]::IsNaN($parsed) -and ![double]::IsInfinity($parsed)) {
                $vals.Add($parsed)
            }
        }
    }
    return ,$vals.ToArray()
}

function Build-RaidFlowScript([string]$DestinationPath, [int]$HoldSteps) {
    $flowSource = Join-Path $projectRoot 'Tests/Flow/gfx_raid_poses.txt'
    if (!(Test-Path -LiteralPath $flowSource)) {
        throw "Flow script not found: $flowSource"
    }
    $lines = Get-Content -LiteralPath $flowSource
    $marker = 'log gfx pose raid-spawn'
    $cut = [Array]::IndexOf($lines, $marker)
    if ($cut -lt 0) {
        throw "gfx_raid_poses.txt does not contain '$marker'."
    }
    $proof = @($lines[0..$cut] | Where-Object { $_ -like 'until pose *' })
    if ($proof.Count -eq 0) {
        throw "gfx_raid_poses.txt has no 'until pose' line before '$marker'."
    }
    $words = $proof[-1].Split(' ', [StringSplitOptions]::RemoveEmptyEntries)
    $hold = "until pose $($words[2..6] -join ' ') 2 1000"
    $script = @()
    $script += $lines[0..$cut]
    for ($i = 0; $i -lt $HoldSteps; ++$i) {
        $script += $hold
        $script += 'log gfx hold raid-spawn'
        $script += 'frames 10'
    }
    $script += 'quit'
    Set-Content -LiteralPath $DestinationPath -Value $script -Encoding ascii
}

function Build-ScenarioSpec([string]$ScenarioName, [string]$ModeName, [string]$RunDir) {
    $gpuCsv = (Join-Path $RunDir 'gpu.csv').Replace('\', '/')
    $engineArg = $engineRoot.Replace('\', '/')
    $baseArgs = @(
        "--engine-root=$engineArg",
        $backendFlag,
        '--width=1280',
        '--height=720',
        '--no-vsync',
        "--gpu-profile-path=$gpuCsv",
        '+set fps_max 0',
        '+set engine_no_focus_sleep 0'
    )
    $envMap = @{
        'T6_GAME_DIR'                    = $GameDirectory
        'T6_WORLD_PROGRAMS'              = $ModeName
        'FERRITE_NO_FOREGROUND'          = '1'
        'SDL_WINDOW_ACTIVATE_WHEN_SHOWN' = '0'
        'SDL_WINDOW_ACTIVATE_WHEN_RAISED'= '0'
    }

    if ($ScenarioName -eq 'raid-spawn') {
        $flowPath = Join-Path $RunDir 'raid-spawn.flow.txt'
        if (!$DryRun) {
            $holdSteps = [Math]::Max(60, [int][Math]::Ceiling(($PoseWarmupFrames + $PoseMeasureFrames) / 10.0) + 30)
            Build-RaidFlowScript -DestinationPath $flowPath -HoldSteps $holdSteps
        }
        $envMap['T6_UI_SCRIPT'] = $flowPath
        $envMap['T6_DIAG_SETVIEWPOS'] = '1'
        $totalFrames = 900 + $PoseMeasureFrames
        $argsList = @(
            "--project=$((Join-Path $projectRoot 'BlackOps2CSharp.femproj').Replace('\', '/'))",
            "--frames=$totalFrames"
        ) + $baseArgs + $LauncherArgs
        return [ordered]@{
            Scenario      = $ScenarioName
            Mode          = $ModeName
            Arguments     = $argsList
            Environment   = $envMap
            WarmupFrames  = [Math]::Max(700, 900 - $PoseWarmupFrames)
            MeasureFrames = $PoseMeasureFrames
        }
    }

    if ($ScenarioName -eq 'prison-inspection') {
        $envMap['T6_STATIC_INSPECTION_MAP'] = 'zm_prison'
        $envMap['T6_STATIC_INSPECTION_GROUP'] = 'zclassic'
        $envMap['T6_STATIC_INSPECTION_LOCATION'] = $null
        $envMap['T6_STATIC_INSPECTION_GAMETYPE'] = $null
        $envMap['T6_STATIC_INSPECTION_CAMERA'] = $PrisonInspectionCamera
        $totalFrames = 600 + $PoseMeasureFrames
        $argsList = @(
            "--project=$((Join-Path $projectRoot 'BlackOps2Inspection.femproj').Replace('\', '/'))",
            '--editor',
            "--frames=$totalFrames"
        ) + $baseArgs + $LauncherArgs
        return [ordered]@{
            Scenario      = $ScenarioName
            Mode          = $ModeName
            Arguments     = $argsList
            Environment   = $envMap
            WarmupFrames  = 600
            MeasureFrames = $PoseMeasureFrames
        }
    }

    # mp_raid-combat-12bots
    $envMap['T6_PROFILE_AUTOJOIN'] = '1'
    $envMap['T6_PROFILE_COMBAT'] = '1'
    $envMap['T6_PROFILE_FIXED_CLOCK'] = '1'
    $envMap['T6_LISTEN_SERVER'] = '1'
    $envMap['T6_MOVE_PROBE'] = '1'
    $envMap['T6_MOVE_PROBE_SCRIPT'] = 'hold 100000 0 0'
    $envMap['T6_MENU_TRACE'] = '0'
    $combatWarmupFrames = $CombatWarmupSeconds * 60
    $combatMeasureFrames = $CombatMeasureSeconds * 60
    $totalFrames = $combatWarmupFrames + $combatMeasureFrames + 2400
    $argsList = @(
        "--project=$((Join-Path $projectRoot 'BlackOps2CSharp.femproj').Replace('\', '/'))",
        '--deterministic',
        "--frames=$totalFrames",
        '+set bot_friends 6',
        '+set bot_enemies 6',
        '+set r_render_thread 1'
    ) + $baseArgs + $LauncherArgs
    return [ordered]@{
        Scenario      = $ScenarioName
        Mode          = $ModeName
        Arguments     = $argsList
        Environment   = $envMap
        WarmupFrames  = $combatWarmupFrames
        MeasureFrames = $combatMeasureFrames
    }
}

function Parse-RunMetrics([string]$RunDir, [int]$WarmupFrames, [int]$MeasureFrames, [double]$PeakRamMib) {
    $gpuCsvPath = Join-Path $RunDir 'gpu.csv'
    if (!(Test-Path -LiteralPath $gpuCsvPath)) {
        throw "Missing gpu.csv in $RunDir"
    }
    $allRows = @(Import-Csv -LiteralPath $gpuCsvPath)
    if ($allRows.Count -eq 0) {
        throw "Empty gpu.csv in $RunDir"
    }

    $startIdx = [Math]::Min($WarmupFrames, [Math]::Max(0, $allRows.Count - 1))
    $endIdx = [Math]::Min($allRows.Count - 1, $startIdx + $MeasureFrames - 1)
    $window = @($allRows[$startIdx..$endIdx])
    if ($window.Count -eq 0) {
        $window = $allRows
    }

    $cpuCol = Get-FirstNumericColumn $window @('renderer_frame_start_interval_us', 'cpu_frame_us', 'frame_time_us', 'world_record_us')
    $gpuCol = Get-FirstNumericColumn $window @('gpu_total_us', 'gpu_frame_us', 'gpu_time_us')
    $drawCol = Get-FirstNumericColumn $window @('rhi_draw_calls', 'world_draws', 'scene_draws', 'draws_after_merge', 'world_indexed_draws')
    $psoCol = Get-FirstNumericColumn $window @('rhi_pipelines_created', 'world_pipeline_creations', 'world_indexed_programs')
    $vramCol = Get-FirstNumericColumn $window @('rhi_vram_used_mb', 'vram_used_mb', 'vram_used_bytes', 'gpu_memory_used_bytes')

    $cpuVals = if ($cpuCol) { Get-ColumnNumbers $window $cpuCol } else { @() }
    $gpuVals = if ($gpuCol) { Get-ColumnNumbers $window $gpuCol } else { @() }
    $drawVals = if ($drawCol) { Get-ColumnNumbers $window $drawCol } else { @() }
    $psoVals = if ($psoCol) { Get-ColumnNumbers $allRows $psoCol } else { @() }
    $vramVals = if ($vramCol) { Get-ColumnNumbers $window $vramCol } else { @() }

    $cpuMs = [Math]::Round((Get-MedianValue $cpuVals) / 1000.0, 4)
    $cpuP99Ms = [Math]::Round((Get-PercentileValue $cpuVals 99.0) / 1000.0, 4)
    $gpuMs = [Math]::Round((Get-MedianValue $gpuVals) / 1000.0, 4)
    $gpuP99Ms = [Math]::Round((Get-PercentileValue $gpuVals 99.0) / 1000.0, 4)
    $drawCount = [Math]::Round((Get-MedianValue $drawVals), 2)
    $psoCount = if ($psoVals.Count -gt 0) { [Math]::Round(($psoVals | Measure-Object -Maximum).Maximum, 2) } else { 0.0 }

    $vramMib = 0.0
    if ($vramVals.Count -gt 0) {
        $rawVram = Get-MedianValue $vramVals
        $vramMib = if ($vramCol -like '*_bytes') { [Math]::Round($rawVram / 1048576.0, 3) } else { [Math]::Round($rawVram, 3) }
    }

    # Supplement PSO count or VRAM from runtime logs if absent from gpu.csv.
    $combinedLog = ''
    foreach ($logName in @('runtime.stdout.log', 'runtime.stderr.log')) {
        $p = Join-Path $RunDir $logName
        if (Test-Path -LiteralPath $p) {
            $combinedLog += "`n" + (Get-Content -LiteralPath $p -Raw -ErrorAction SilentlyContinue)
        }
    }
    if ($psoCount -le 0.0 -and $combinedLog) {
        $mPso = [regex]::Match($combinedLog, '(?i)(?:uniquePsos|UniquePsoCount|PublishedProgramCount|pso_count)[=:\s]+(\d+)')
        if ($mPso.Success) { $psoCount = [double]$mPso.Groups[1].Value }
    }
    if ($vramMib -le 0.0 -and $combinedLog) {
        $mVram = [regex]::Match($combinedLog, '(?:vram_mib|TotalCapturedBytes)[=:\s]+([0-9.]+)')
        if ($mVram.Success) {
            $val = [double]$mVram.Groups[1].Value
            $vramMib = if ($mVram.Value -like 'TotalCapturedBytes*') { [Math]::Round($val / 1048576.0, 3) } else { [Math]::Round($val, 3) }
        }
    }

    return [ordered]@{
        cpu_ms     = $cpuMs
        cpu_p99_ms = $cpuP99Ms
        gpu_ms     = $gpuMs
        gpu_p99_ms = $gpuP99Ms
        draw_count = $drawCount
        pso_count  = $psoCount
        vram_mib   = $vramMib
        ram_mib    = [Math]::Round($PeakRamMib, 3)
        frames     = $window.Count
        columns    = [ordered]@{
            cpu  = $cpuCol
            gpu  = $gpuCol
            draw = $drawCol
            pso  = $psoCol
            vram = $vramCol
        }
    }
}

function Invoke-BenchRun([hashtable]$Spec, [string]$RunDir) {
    $stdoutLog = Join-Path $RunDir 'runtime.stdout.log'
    $stderrLog = Join-Path $RunDir 'runtime.stderr.log'
    $quotedArgs = @($Spec.Arguments | ForEach-Object {
        if ($_.Contains('"')) { throw "Embedded double quotes are unsupported: $_" }
        '"' + $_ + '"'
    })

    if ($DryRun) {
        Write-Host "[DRY-RUN] mode=$($Spec.Mode) scenario=$($Spec.Scenario) backend=$Backend"
        Write-Host "  exe:  $launcherExe"
        Write-Host "  args: $($quotedArgs -join ' ')"
        Write-Host "  env:  T6_WORLD_PROGRAMS=$($Spec.Environment['T6_WORLD_PROGRAMS'])"
        return $null
    }

    [IO.Directory]::CreateDirectory($RunDir) | Out-Null

    if (!(Test-Path -LiteralPath $launcherExe)) {
        throw "FerriteLauncher.exe not found: $launcherExe"
    }

    $savedEnv = @{}
    foreach ($key in $Spec.Environment.Keys) {
        $savedEnv[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
    }

    $peakRamMib = 0.0
    try {
        foreach ($key in $Spec.Environment.Keys) {
            [Environment]::SetEnvironmentVariable($key, $Spec.Environment[$key], 'Process')
        }

        Write-Host "Running mode=$($Spec.Mode) scenario=$($Spec.Scenario) backend=$Backend -> $RunDir"
        $proc = Start-Process -FilePath $launcherExe `
            -WorkingDirectory $LauncherSource `
            -ArgumentList $quotedArgs `
            -WindowStyle Hidden `
            -PassThru `
            -RedirectStandardOutput $stdoutLog `
            -RedirectStandardError $stderrLog
        $null = $proc.Handle

        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while (!$proc.WaitForExit(500)) {
            try {
                $proc.Refresh()
                $wsMib = [double]$proc.WorkingSet64 / 1048576.0
                if ($wsMib -gt $peakRamMib) { $peakRamMib = $wsMib }
            } catch { }
            if ((Get-Date) -ge $deadline) {
                try { $proc.Kill() } catch { }
                $proc.WaitForExit()
                throw "Timed out after $TimeoutSeconds seconds: mode=$($Spec.Mode) scenario=$($Spec.Scenario) (killed child PID $($proc.Id))."
            }
        }
        try {
            $peakWsMib = [double]$proc.PeakWorkingSet64 / 1048576.0
            if ($peakWsMib -gt $peakRamMib) { $peakRamMib = $peakWsMib }
        } catch { }

        $exitCode = $proc.ExitCode
        if ($exitCode -ne 0) {
            throw "FerriteLauncher exited with code $exitCode for mode=$($Spec.Mode) scenario=$($Spec.Scenario); see $stderrLog"
        }
    } finally {
        foreach ($key in $savedEnv.Keys) {
            if ($null -eq $savedEnv[$key]) {
                Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue
            } else {
                [Environment]::SetEnvironmentVariable($key, $savedEnv[$key], 'Process')
            }
        }
    }

    return Parse-RunMetrics -RunDir $RunDir -WarmupFrames $Spec.WarmupFrames -MeasureFrames $Spec.MeasureFrames -PeakRamMib $peakRamMib
}

$modeFiles = @{}
foreach ($modeName in $Modes) {
    $scenarioResults = [ordered]@{}
    foreach ($scenarioName in $Scenarios) {
        $runDir = Join-Path $backendOutDir ($modeName.ToLowerInvariant() + '_' + $scenarioName)
        $spec = Build-ScenarioSpec -ScenarioName $scenarioName -ModeName $modeName -RunDir $runDir
        $metrics = Invoke-BenchRun -Spec $spec -RunDir $runDir
        if (!$DryRun) {
            $scenarioResults[$scenarioName] = $metrics
        }
    }
    if (!$DryRun) {
        $payload = [ordered]@{
            schema       = 1
            mode         = $modeName
            backend      = $Backend
            recorded_utc = [DateTime]::UtcNow.ToString('o')
            launcher     = $launcherExe
            scenarios    = $scenarioResults
        }
        $outJson = Join-Path $backendOutDir ($modeName.ToLowerInvariant() + '.metrics.json')
        $payload | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $outJson -Encoding utf8
        $modeFiles[$modeName] = $outJson
        Write-Host "Wrote $outJson"
    }
}

if ($DryRun) {
    Write-Host "[DRY-RUN] Complete. Gate script: $gateScript"
    exit 0
}

if (!$SkipGate -and $modeFiles.ContainsKey('Converted') -and $modeFiles.ContainsKey('Original')) {
    $reportJson = Join-Path $backendOutDir 'gate_report.json'
    $reportMd = Join-Path $backendOutDir 'gate_summary.md'
    $gateArgs = @(
        $gateScript,
        '--converted', $modeFiles['Converted'],
        '--original', $modeFiles['Original'],
        '--max-frame-ratio', ([string]$MaxFrameRatio),
        '--max-vram-delta-mib', ([string]$MaxVramDeltaMib),
        '--max-ram-delta-mib', ([string]$MaxRamDeltaMib),
        '--json', $reportJson,
        '--markdown', $reportMd
    )
    if ($MaxDrawRatio -gt 0.0) { $gateArgs += @('--max-draw-ratio', ([string]$MaxDrawRatio)) }
    if ($MaxPsoCount -gt 0) { $gateArgs += @('--max-pso-count', ([string]$MaxPsoCount)) }

    & $Python @gateArgs
    $gateExit = $LASTEXITCODE
    if ($gateExit -ne 0) {
        exit $gateExit
    }
}
exit 0
