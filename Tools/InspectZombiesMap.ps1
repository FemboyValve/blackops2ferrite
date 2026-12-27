param(
    [string]$Map = 'zm_nuked',
    [string]$Group,
    [string]$Location,
    [string]$GameType,
    [switch]$AllAreas,
    [string]$GameDirectory = 'C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II',
    [string]$EvidenceDirectory,
    [int]$Frames = 0,
    [ValidateRange(1, 100000)][int]$CaptureFrame = 120,
    [string]$Camera,
    [ValidateRange(0, 3)][int]$Cycles = 0,
    [switch]$FailureProbe
)
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$engineRoot = [IO.Path]::GetFullPath((Join-Path $projectRoot '../..'))
$launcher = Join-Path $engineRoot 'bin/x64/Release/FerriteLauncher.exe'
$descriptor = Join-Path $projectRoot 'BlackOps2Inspection.femproj'
if (!(Test-Path -LiteralPath $launcher)) { throw "Missing launcher: $launcher" }
if (!(Test-Path -LiteralPath (Join-Path $GameDirectory "zone/all/$Map.ff"))) { throw "Missing map: $Map" }
if ($FailureProbe -and !$Cycles) { throw 'FailureProbe requires Cycles.' }
if ($AllAreas -and ($Map -ne 'zm_transit' -or $Location -or $GameType)) {
    throw 'AllAreas requires zm_transit with no gameplay location/gametype tuple.'
}
if ($Cycles -and !$EvidenceDirectory) {
    $EvidenceDirectory = Join-Path $engineRoot ('build/t6-inspection-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss'))
}
if ($Cycles -and !$Frames) { $Frames = 2000 }
function Assert-WholeMapInspectionCapacity([string]$Phase) {
    if (!$AllAreas) { return }
    # This is the existing inferred minimum, not a measured full TranZit envelope.
    # Expanded geometry can require more; admission does not establish safe peak use.
    $os = Get-CimInstance Win32_OperatingSystem
    $allowance = [long]6000000000
    $reserve = [long]1073741824
    $physical = [long]$os.FreePhysicalMemory * 1024
    $commit = [long]$os.FreeVirtualMemory * 1024
    $admitted = $physical -ge ($allowance + $reserve) -and $commit -ge ($allowance + $reserve)
    $receipt = [ordered]@{
        purpose = 'complete-tranzit-static-inspection-native-admission'; phase = $Phase
        map = $Map; group = $Group; allAreas = $true; admitted = $admitted
        nativeProcessLaunchedAtCheck = $false; physicalFreeBytes = $physical; commitFreeBytes = $commit
        minimumConservativeProcessAllowanceBytes = $allowance; physicalReserveBytes = $reserve
        requiredPhysicalFreeBytes = $allowance + $reserve; requiredCommitFreeBytes = $allowance + $reserve
        allowanceProvenance = 'Inferred lower bound from prior inspection admission; not a measured complete TranZit peak. Expanded geometry can require more.'
        recordedUtc = [DateTime]::UtcNow.ToString('o')
    }
    if ($EvidenceDirectory) {
        $receipt | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidenceRoot "capacity-$Phase.json") -Encoding utf8
    }
    if (!$admitted) {
        throw "Complete TranZit inspection capacity held: available physical $physical and commit $commit bytes; inferred minimum plus reserve $($allowance + $reserve) bytes."
    }
}
$names = @('T6_GAME_DIR', 'T6_STATIC_INSPECTION_MAP', 'T6_STATIC_INSPECTION_GROUP', 'T6_STATIC_INSPECTION_LOCATION', 'T6_STATIC_INSPECTION_GAMETYPE', 'T6_STATIC_INSPECTION_ALL_AREAS', 'T6_STATIC_INSPECTION_CYCLES', 'T6_STATIC_INSPECTION_FAILURE_PROBE', 'T6_STATIC_INSPECTION_CAMERA')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:T6_GAME_DIR = $GameDirectory
    $env:T6_STATIC_INSPECTION_MAP = $Map
    [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_ALL_AREAS', $(if ($AllAreas) { '1' } else { $null }), 'Process')
    [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_LOCATION', $Location, 'Process')
    [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_GAMETYPE', $GameType, 'Process')
    [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_CAMERA', $Camera, 'Process')
    if ($Cycles) { $env:T6_STATIC_INSPECTION_CYCLES = "$Cycles" }
    else { [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_CYCLES', $null, 'Process') }
    if ($FailureProbe) { $env:T6_STATIC_INSPECTION_FAILURE_PROBE = '1' }
    else { [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_FAILURE_PROBE', $null, 'Process') }
    if ($Group) { $env:T6_STATIC_INSPECTION_GROUP = $Group }
    else { [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_GROUP', $null, 'Process') }
    $arguments = @("--engine-root=$engineRoot", "--project=$descriptor", '--editor', '--load-trace')
    if ($Frames -gt 0) { $arguments += "--frames=$Frames" }
    if ($EvidenceDirectory) {
        $evidenceRoot = [IO.Path]::GetFullPath($EvidenceDirectory)
        New-Item -ItemType Directory -Path $evidenceRoot -Force | Out-Null
        $arguments += "--load-trace-path=$evidenceRoot/load.json"
        Assert-WholeMapInspectionCapacity 'initial'
        if (!$Cycles) {
            if ($Frames -gt 0 -and $Frames -le $CaptureFrame) { throw 'Frames must exceed CaptureFrame.' }
            if (!$Frames) { $arguments += "--frames=$([Math]::Max(600, $CaptureFrame + 60))" }
            Remove-Item -LiteralPath (Join-Path $evidenceRoot 'map.bmp') -ErrorAction SilentlyContinue
            $arguments += @("--screenshot-path=$evidenceRoot/map.bmp", "--screenshot-frame=$CaptureFrame")
        }
        & $launcher @arguments *> (Join-Path $evidenceRoot 'inspection.log')
    } else {
        Assert-WholeMapInspectionCapacity 'initial'
        & $launcher @arguments
    }
    if ($LASTEXITCODE -ne 0) { throw "Inspection failed with exit code $LASTEXITCODE" }
    if ($Cycles) {
        $log = Get-Content -LiteralPath (Join-Path $evidenceRoot 'inspection.log') -Raw
        if (!$log.Contains('T6 static inspection lifecycle smoke complete')) { throw 'Lifecycle smoke did not complete.' }
        if ($log.Contains('Cannot start play') -or $log -match 'GameInstance\..*(exception|failed)|(?:exception|failed).*GameInstance\.') {
            throw 'Lifecycle smoke encountered a managed GameInstance fault.'
        }
        if ($log -notmatch '\[dx12_descriptors\].*in_use_at_teardown=0\b') { throw 'Lifecycle renderer descriptor retirement was not proven.' }
        if ($FailureProbe -and !$log.Contains('T6 static inspection expected missing-world failure')) { throw 'Missing-world rejection was not observed.' }
        $published = [regex]::Matches($log, 'T6 static inspection world ready: ([^;]+); generation=(\d+)')
        if ($published.Count -ne (1 + $Cycles + [int][bool]$FailureProbe)) { throw 'Unexpected lifecycle publication count.' }
        if ([regex]::Matches($log, 'T6 static inspection empty world:').Count -ne $Cycles) { throw 'Unexpected lifecycle retirement count.' }
        # Capture a separate stable world: a global renderer frame can fall in a lifecycle reload.
        [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_CYCLES', $null, 'Process')
        [Environment]::SetEnvironmentVariable('T6_STATIC_INSPECTION_FAILURE_PROBE', $null, 'Process')
        Assert-WholeMapInspectionCapacity 'capture'
        Remove-Item -LiteralPath (Join-Path $evidenceRoot 'map.bmp') -ErrorAction SilentlyContinue
        $captureArguments = @("--engine-root=$engineRoot", "--project=$descriptor", '--editor', '--load-trace',
            "--load-trace-path=$evidenceRoot/capture-load.json", "--screenshot-path=$evidenceRoot/map.bmp",
            "--screenshot-frame=$CaptureFrame", "--frames=$([Math]::Max(600, $CaptureFrame + 60))")
        & $launcher @captureArguments *> (Join-Path $evidenceRoot 'capture.log')
        if ($LASTEXITCODE -ne 0) { throw "Stable visual capture failed with exit code $LASTEXITCODE" }
    }
    if ($EvidenceDirectory) {
        $captureLogName = if ($Cycles) { 'capture.log' } else { 'inspection.log' }
        $captureLog = Get-Content -LiteralPath (Join-Path $evidenceRoot $captureLogName) -Raw
        if ([regex]::Matches($captureLog, 'T6 static inspection world ready:').Count -ne 1 -or
            $captureLog.Contains('Load failed:') -or $captureLog.Contains('static inspection empty world:') -or
            $captureLog.Contains('Cannot start play') -or $captureLog -match 'GameInstance\..*(exception|failed)|(?:exception|failed).*GameInstance\.') {
            throw 'Visual capture did not retain one successfully published inspection world.'
        }
        if ($captureLog -notmatch '\[dx12_descriptors\].*in_use_at_teardown=0\b') { throw 'Capture renderer descriptor retirement was not proven.' }
        $captureWritten = [regex]::Match($captureLog, '\[screenshot\] wrote (\d+)x(\d+) to .+ \(frame (\d+), sequence 1/1\)')
        if (!$captureWritten.Success -or $captureWritten.Index -lt $captureLog.IndexOf('T6 static inspection world ready:')) {
            throw 'Renderer did not confirm a capture after inspection world publication.'
        }
        $bitmap = Join-Path $evidenceRoot 'map.bmp'
        if (!(Test-Path -LiteralPath $bitmap)) { throw 'Renderer did not produce the requested visual capture.' }
        # Reject the known empty-world capture below the independent status banner.
        # This is a blank-image check, not texture/lighting or geometry acceptance.
        Add-Type -AssemblyName System.Drawing
        $image = [Drawing.Bitmap]::new($bitmap)
        try {
            $minimum = @(255, 255, 255); $maximum = @(0, 0, 0)
            for ($y = 64; $y -lt $image.Height; $y += 13) {
                for ($x = 0; $x -lt $image.Width; $x += 13) {
                    $pixel = $image.GetPixel($x, $y)
                    $channels = @([int]$pixel.R, [int]$pixel.G, [int]$pixel.B)
                    for ($i = 0; $i -lt 3; ++$i) {
                        $minimum[$i] = [Math]::Min($minimum[$i], $channels[$i])
                        $maximum[$i] = [Math]::Max($maximum[$i], $channels[$i])
                    }
                }
            }
            if (($maximum[0] - $minimum[0]) -lt 16 -and ($maximum[1] - $minimum[1]) -lt 16 -and
                ($maximum[2] - $minimum[2]) -lt 16) { throw 'Visual capture is blank or nearly uniform below the status banner.' }
        } finally { $image.Dispose() }
        [ordered]@{ map = $Map; group = $Group; allAreas = [bool]$AllAreas; location = $Location; gametype = $GameType; camera = $Camera; captureFrame = $CaptureFrame;
            actualCaptureFrame = [long]$captureWritten.Groups[3].Value;
            captureLog = $captureLogName; lifecycleCycles = $Cycles; failureProbe = [bool]$FailureProbe;
            captureIsSeparateStableRun = [bool]$Cycles; blankImageCheck = 'passed';
            visualAcceptance = 'requires image inspection; publication is not render readiness' } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidenceRoot 'inspection-evidence.json') -Encoding utf8
    }
} finally {
    foreach ($name in $names) {
        # This runtime's .NET setter turns null into an empty entry. Restore true absence too.
        if ($null -eq $saved[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    }
}
