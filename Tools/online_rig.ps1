<#
.SYNOPSIS
  Two headless FerriteLauncher processes of BlackOps2CSharp on the engine's LOCAL online platform: the live check of the online
  seam (IT6Online over OnlineServices; Docs/T6OnlinePlan.md section 8, item O0).

.DESCRIPTION
  Starts TWO client processes that share one LOCAL online namespace (a directory under %TEMP%/ferrite-online-local/<namespace>), each
  with its own --online-user=<name> and its own T6_UI_SCRIPT (the scripted player of LuiCodScriptedSession), a frame limit and a
  hard timeout. It waits for both to exit, kills ONLY the processes it started if the timeout expires, verifies none of them is
  still alive, and prints where both logs are. It never touches a process it did not start and never drives the desktop.

  Routing: the project routes every online service to STEAM (BlackOps2CSharp.femproj "Online"); the launcher has no flag to pick the
  platform, so unless -NoRoutingOverride is given the rig writes a TEMPORARY copy of the descriptor next to the original
  (BlackOps2CSharp.onlinerig-<tag>.femproj: the OnlineSteam plugin disabled, "Online": {"Default":"LOCAL","Fallback":"LOCAL"}) and
  launches that one; the copy is deleted at the end. With -NoRoutingOverride the original descriptor runs (STEAM when Steam is up,
  else the LOCAL fallback with a routing warning in the log).

  The install the client reads is T6_GAME_DIR (inherited by both processes): set it first, for example
  `$env:T6_GAME_DIR = 'H:/SteamLibrary/steamapps/common/Call of Duty Black Ops II'`.

  Build first (one native build at a time, see AGENTS.md): FerriteLauncher.exe and the project's managed build must be current.

.EXAMPLE
  .\online_rig.ps1 -Script1 .\scripts\host_party.txt -Script2 .\scripts\join_party.txt -Frames 4000
#>
[CmdletBinding()]
param(
    [string]$Script1 = '',
    [string]$Script2 = '',
    [string]$User1 = 'rigA',
    [string]$User2 = 'rigB',
    [string]$Namespace = '',
    [int]$Frames = 3000,
    [int]$TimeoutSec = 300,
    [int]$StaggerSec = 3,
    [ValidateSet('Release', 'Debug')][string]$Config = 'Release',
    [string]$Project = '',
    [string]$OutDir = '',
    [string[]]$ExtraArgs = @(),
    [string]$RenderArgs = '--offscreen=1280x720',
    [switch]$NoRoutingOverride,
    [switch]$KeepNamespace
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = (Resolve-Path (Join-Path $here '..\..\..')).Path
$launcher = Join-Path $repo "bin\x64\$Config\FerriteLauncher.exe"
if (-not (Test-Path $launcher)) { throw "FerriteLauncher.exe not found at $launcher (build it first)" }
if ($Project -eq '') { $Project = Join-Path $repo 'projects\BlackOps2CSharp\BlackOps2CSharp.femproj' }
if (-not (Test-Path $Project)) { throw "project descriptor not found: $Project" }
if (-not $env:T6_GAME_DIR) { Write-Warning 'T6_GAME_DIR is not set: the clients will not find the game install' }
if ($Frames -lt 1) { throw '-Frames must be at least 1 (a run without a frame limit would not end)' }
if ($TimeoutSec -lt 10) { throw '-TimeoutSec must be at least 10' }
foreach ($s in @($Script1, $Script2)) {
    if ($s -ne '' -and -not (Test-Path $s)) { throw "script not found: $s" }
}

$tag = Get-Date -Format 'yyyyMMdd-HHmmss'
$autoNamespace = ($Namespace -eq '')
if ($autoNamespace) { $Namespace = "t6rig-$tag-$PID" }
if ($OutDir -eq '') { $OutDir = Join-Path $env:TEMP "t6-online-rig\$tag" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# --- the descriptor the processes launch -----------------------------------------------------------------------------------------
$descriptor = $Project
$tempDescriptor = $null
if (-not $NoRoutingOverride) {
    $projectDir = Split-Path -Parent $Project
    $tempDescriptor = Join-Path $projectDir ("BlackOps2CSharp.onlinerig-$tag.femproj")
    $text = Get-Content -Raw -Path $Project
    $local = '"Online": { "Default": "LOCAL", "Fallback": "LOCAL" }'
    $replaced = [regex]::Replace($text, '(?s)"Online"\s*:\s*\{.*?\n  \}', $local, 1)
    if ($replaced -eq $text) { throw 'could not find the "Online" block of the descriptor to override (use -NoRoutingOverride)' }
    $replaced = [regex]::Replace($replaced, '("Name"\s*:\s*"OnlineSteam"\s*,\s*)"Enabled"\s*:\s*true', '$1"Enabled": false')
    [System.IO.File]::WriteAllText($tempDescriptor, $replaced, (New-Object System.Text.UTF8Encoding($false)))
    $descriptor = $tempDescriptor
    Write-Host "rig: LOCAL routing through the temporary descriptor $tempDescriptor"
}

$started = New-Object System.Collections.Generic.List[object]   # @{ Name; Id; Start; Out; Err; Process }

function Start-Client([string]$name, [string]$user, [string]$script) {
    $out = Join-Path $OutDir "$name.log"
    $err = Join-Path $OutDir "$name.err.log"
    $arguments = @("--project=`"$descriptor`"", "--frames=$Frames", '--no-vsync', "--online-user=$user", "--online-namespace=$Namespace")
    if ($RenderArgs -ne '') { $arguments += $RenderArgs.Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries) }
    $arguments += $ExtraArgs
    $saved = $env:T6_UI_SCRIPT
    try {
        if ($script -ne '') { $env:T6_UI_SCRIPT = (Resolve-Path $script).Path } else { Remove-Item Env:\T6_UI_SCRIPT -ErrorAction SilentlyContinue }
        $p = Start-Process -FilePath $launcher -ArgumentList $arguments -WorkingDirectory $repo -PassThru -WindowStyle Hidden `
            -RedirectStandardOutput $out -RedirectStandardError $err
        # Read the handle once now: a Start-Process -PassThru process object keeps no exit code otherwise (ExitCode reads empty after exit).
        $null = $p.Handle
    } finally {
        if ($null -ne $saved) { $env:T6_UI_SCRIPT = $saved } else { Remove-Item Env:\T6_UI_SCRIPT -ErrorAction SilentlyContinue }
    }
    $entry = @{ Name = $name; User = $user; Id = $p.Id; Start = $p.StartTime; Out = $out; Err = $err; Process = $p }
    $started.Add($entry)
    Write-Host ("rig: started {0} (user {1}) pid {2}" -f $name, $user, $p.Id)
}

function Test-Alive($entry) {
    # Alive only when the same process (id AND start time) we started is still running.
    $p = Get-Process -Id $entry.Id -ErrorAction SilentlyContinue
    return ($null -ne $p -and -not $p.HasExited -and $p.StartTime -eq $entry.Start)
}

$exitCode = 0
$timedOut = $false
try {
    Start-Client 'client1' $User1 $Script1
    if ($StaggerSec -gt 0) { Start-Sleep -Seconds $StaggerSec }
    Start-Client 'client2' $User2 $Script2

    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    foreach ($entry in $started) {
        $remaining = [int][Math]::Max(1, ($deadline - (Get-Date)).TotalSeconds)
        if (-not $entry.Process.WaitForExit($remaining * 1000)) { $timedOut = $true }
    }
    if ($timedOut) { Write-Host "rig: TIMEOUT after $TimeoutSec s; stopping the processes this script started" }
}
finally {
    # Only our own processes (matching id and start time), and only if still alive.
    foreach ($entry in $started) {
        if (Test-Alive $entry) {
            Write-Host ("rig: stopping {0} pid {1}" -f $entry.Name, $entry.Id)
            Stop-Process -Id $entry.Id -Force -ErrorAction SilentlyContinue
            [void]$entry.Process.WaitForExit(15000)
        }
    }
    if ($null -ne $tempDescriptor -and (Test-Path $tempDescriptor)) { Remove-Item -Force $tempDescriptor }
    if ($autoNamespace -and -not $KeepNamespace) {
        $nsDir = Join-Path $env:TEMP "ferrite-online-local\$Namespace"
        if (Test-Path $nsDir) { Remove-Item -Recurse -Force $nsDir -ErrorAction SilentlyContinue }
    }
}

# --- verify nothing we started is alive, then report -----------------------------------------------------------------------------
$leftover = @($started | Where-Object { Test-Alive $_ })
if ($leftover.Count -gt 0) {
    foreach ($entry in $leftover) { Write-Host ("rig: ERROR {0} pid {1} is still alive" -f $entry.Name, $entry.Id) }
    $exitCode = 3
}
foreach ($entry in $started) {
    $code = if ($entry.Process.HasExited) { $entry.Process.ExitCode } else { -1 }
    Write-Host ("rig: {0} (user {1}) exit code {2}; log {3}; stderr {4}" -f $entry.Name, $entry.User, $code, $entry.Out, $entry.Err)
    if ($code -ne 0 -and $exitCode -eq 0) { $exitCode = 1 }
    if (Test-Path $entry.Out) {
        $interesting = Select-String -Path $entry.Out -Pattern 'online|FAIL|PASS|party|session' -SimpleMatch:$false | Select-Object -First 12
        foreach ($line in $interesting) { Write-Host ("  {0}: {1}" -f $entry.Name, $line.Line.Trim()) }
    }
}
if ($timedOut -and $exitCode -eq 0) { $exitCode = 2 }
Write-Host ("rig: namespace '{0}', logs in {1}, exit {2}" -f $Namespace, $OutDir, $exitCode)
exit $exitCode
