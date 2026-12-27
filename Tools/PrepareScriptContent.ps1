# Prepare generated game content; C# generation/build remains owned by Ferrite/Sighmake.
[CmdletBinding()]
param([switch]$CheckOnly, [string]$Python = 'python', [ValidateSet('mp', 'zombies')][string]$Mode = 'mp')
$ErrorActionPreference = 'Stop'
$projectDirectory = Split-Path -Parent $PSScriptRoot
$builder = Join-Path $projectDirectory 'Plugins/T6Content/Tools/build_globallogic_standin.py'
$builderArguments = @($builder, '--mode', $Mode, '--out', (Join-Path $projectDirectory 'main/standin'))
if ($CheckOnly) { $builderArguments += '--check' }
& $Python @builderArguments
if ($LASTEXITCODE -ne 0) { throw "Required T6 script content preparation failed (exit $LASTEXITCODE)." }
