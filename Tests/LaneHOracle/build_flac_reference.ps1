param(
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [string]$VendorRoot = 'E:/GitHub/BlackOps2/vendor/flac-1.2.1',
    [string]$MSBuild = 'C:/Program Files/Microsoft Visual Studio/18/Community/MSBuild/Current/Bin/MSBuild.exe'
)
$ErrorActionPreference = 'Stop'
# Root explicitly runs this isolated test build after releasing its native build gate.
# No file in the original repository is modified and no production target links libFLAC.
# The vendor's MSVC bit-reader contains unconditional x86 inline assembly.
# Compile this independent reference as Win32, preserving that code unchanged;
# production remains x64 and is compared through the decoded sample files.
$outputPath = [System.IO.Path]::GetFullPath($OutputDirectory)
$vendorPath = (Resolve-Path -LiteralPath $VendorRoot).Path
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$escapeXml = { param([string]$value) [System.Security.SecurityElement]::Escape($value) }
$sources = @('bitmath','bitreader','cpu','crc','fixed','format','lpc','md5','memory','stream_decoder')
$sourceItems = ($sources | ForEach-Object {
    '<ClCompile Include="' + (& $escapeXml (Join-Path $vendorPath "src/libFLAC/$_.c")) + '" />'
}) -join "`n"
$helperPath = & $escapeXml (Join-Path $PSScriptRoot 'flac_reference_decode.cpp')
$includes = & $escapeXml "$vendorPath/config;$vendorPath/include;$vendorPath/src/libFLAC/include"
$escapedOutput = & $escapeXml ($outputPath + '/')
$project = @"
<Project DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <ItemGroup Label="ProjectConfigurations"><ProjectConfiguration Include="Release|Win32"><Configuration>Release</Configuration><Platform>Win32</Platform></ProjectConfiguration></ItemGroup>
  <PropertyGroup Label="Globals"><ProjectGuid>{69C21E3B-7F01-41AF-8C57-1C3DE6251009}</ProjectGuid><WindowsTargetPlatformVersion>10.0</WindowsTargetPlatformVersion></PropertyGroup>
  <Import Project="`$(VCTargetsPath)\Microsoft.Cpp.Default.props" />
  <PropertyGroup Label="Configuration"><ConfigurationType>Application</ConfigurationType><PlatformToolset>v145</PlatformToolset></PropertyGroup>
  <Import Project="`$(VCTargetsPath)\Microsoft.Cpp.props" />
  <PropertyGroup><OutDir>$escapedOutput</OutDir><IntDir>${escapedOutput}obj/</IntDir><TargetName>flac_reference_decode</TargetName></PropertyGroup>
  <ItemDefinitionGroup><ClCompile><AdditionalIncludeDirectories>$includes</AdditionalIncludeDirectories><PreprocessorDefinitions>HAVE_CONFIG_H;FLAC__NO_ASM;FLAC__NO_DLL;_CRT_SECURE_NO_WARNINGS;NOMINMAX</PreprocessorDefinitions><RuntimeLibrary>MultiThreaded</RuntimeLibrary><LanguageStandard>stdcpp20</LanguageStandard><WarningLevel>Level3</WarningLevel></ClCompile><Link><SubSystem>Console</SubSystem></Link></ItemDefinitionGroup>
  <ItemGroup>$sourceItems<ClCompile Include="$helperPath" /></ItemGroup>
  <Import Project="`$(VCTargetsPath)\Microsoft.Cpp.targets" />
</Project>
"@
$projectPath = Join-Path $outputPath 'flac_reference_decode.vcxproj'
[System.IO.File]::WriteAllText($projectPath, $project)
& $MSBuild $projectPath /p:Configuration=Release /p:Platform=Win32 /m:1 /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw "Reference decoder build failed: $LASTEXITCODE" }
