# Builds the x86 retail pmove oracle (pmove_oracle.dll + pmove_oracle_run.exe) into Tools/PmoveOracle/Native/bin.
# Uses the installed MSVC x86 toolchain (vswhere); compiles at BelowNormal priority.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$out = Join-Path $here 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars32.bat'
$script = Join-Path $out 'build_native.cmd'
@"
@echo off
call "$vcvars" >nul || exit /b 1
cd /d "$out"
start "" /belownormal /wait /b cl /nologo /std:c++17 /O2 /EHsc /MT /LD /Fe:pmove_oracle.dll "$here\pmove_oracle.cpp" /link /SAFESEH:NO || exit /b 1
if not exist pmove_oracle.dll exit /b 1
start "" /belownormal /wait /b cl /nologo /std:c++17 /O2 /EHsc /MT /Fe:pmove_oracle_run.exe "$here\pmove_oracle_run.cpp" || exit /b 1
if not exist pmove_oracle_run.exe exit /b 1
"@ | Set-Content -Encoding ascii $script
Remove-Item -ErrorAction SilentlyContinue (Join-Path $out 'pmove_oracle.dll'), (Join-Path $out 'pmove_oracle_run.exe')
& cmd.exe /c $script
if ($LASTEXITCODE -ne 0) { throw "native oracle build failed ($LASTEXITCODE)" }

