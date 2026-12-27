# Inspect actual deployed content; this does not stage, build, or launch a game.
[CmdletBinding()]
param([string]$Descriptor = (Join-Path (Split-Path -Parent $PSScriptRoot) 'BlackOps2CSharp.femproj'),
    [ValidateSet('mp', 'zombies')][string]$Mode = 'mp')
$ErrorActionPreference = 'Stop'
$descriptorPath = (Resolve-Path -LiteralPath $Descriptor).Path
$projectDirectory = Split-Path -Parent $descriptorPath
$manifest = Get-Content -LiteralPath $descriptorPath -Raw | ConvertFrom-Json
$dependencyName = if ($Mode -eq 'zombies') { 'T6ZombiesGloballogicPreparedContent' } else { 'T6GloballogicPreparedContent' }
$dependencies = @($manifest.RuntimeDependencies | Where-Object Name -eq $dependencyName)
if ($dependencies.Count -ne 1 -or $dependencies[0].Required -ne $true) {
    throw "Descriptor lacks the required $dependencyName dependency: $descriptorPath. Regenerate copied launch descriptors from the current project descriptor."
}
$dependency = $dependencies[0]
$assetName = if ($Mode -eq 'zombies') { 'maps/mp/gametypes_zm/_globallogic.gsc' } else { 'maps/mp/gametypes/_globallogic.gsc' }
$stagePath = "main/standin/$assetName"
if ($dependency.StagePath -ne $stagePath -or
    (-not [string]::IsNullOrEmpty($dependency.Source) -and $dependency.Source -ne $stagePath)) {
    throw "Descriptor declares an unexpected script source or deployment path: $descriptorPath"
}
$gameRoots = @($manifest.ExternalContentRoots | Where-Object { $_.PathId -eq 'GAME' })
if ($gameRoots.Count -ne 1 -or $gameRoots[0].Path -ne 'main') {
    throw "Descriptor does not mount the deployed main directory as GAME: $descriptorPath"
}
$objectPath = Join-Path $projectDirectory $stagePath
if (-not (Test-Path -LiteralPath $objectPath -PathType Leaf)) {
    throw "Missing required script content: $objectPath. Prepare the authoring checkout with Tools/PrepareScriptContent.ps1; deploy through the project's runtime dependency stage."
}
$expectedHash = if ($Mode -eq 'zombies') { 'a9e2e769312690ac87da3bc1ad2ca64a7239e8223d4259dc1589024d601f62a9' } else { '5e8e3a5c805de123b4720c04b8aeb47bbc37b8f6412b6255930355c809c61c47' }
$actualHash = (Get-FileHash -LiteralPath $objectPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actualHash -ne $expectedHash) {
    throw "Script content differs from the pinned NOT RETAIL replacement: $objectPath ($actualHash). This verifier preserves other objects and does not classify them as retail content."
}
$bytes = [System.IO.File]::ReadAllBytes($objectPath)
$expectedBytes = if ($Mode -eq 'zombies') { 41984 } else { 52161 }
if ($bytes.Length -ne $expectedBytes) { throw "Unexpected object size: $objectPath" }
if ($Mode -eq 'zombies') {
    $receiptStage = 'main/standin/globallogic-zombies-content-receipt.json'
    $receiptDependencies = @($manifest.RuntimeDependencies | Where-Object Name -eq 'T6ZombiesGloballogicReceipt')
    if ($receiptDependencies.Count -ne 1 -or !$receiptDependencies[0].Required -or
        $receiptDependencies[0].StagePath -ne $receiptStage -or
        (![string]::IsNullOrEmpty($receiptDependencies[0].Source) -and $receiptDependencies[0].Source -ne $receiptStage)) {
        throw "Descriptor lacks the correct required Zombies preparation receipt: $descriptorPath"
    }
    $receipt = Get-Content -LiteralPath (Join-Path $projectDirectory $receiptStage) -Raw | ConvertFrom-Json
    if ($receipt.classification -ne 'NOT RETAIL' -or $receipt.asset -ne $assetName -or
        $receipt.source_commit -ne 'd8e72bcb38d041dcd63a9447ec52dbb8bbeaeb0d' -or
        $receipt.source_sha256 -ne '0da7dfc88ed618ac101649387582f7bff3c4213568ae1d155ebf92ef0225248b' -or
        $receipt.compiler_sha256 -ne '3eff023c3f21cd8f7759fbe6466de37f43b15c4cd6ddfa64b7a44e421b6611ec' -or
        $receipt.object_sha256 -ne $expectedHash -or $receipt.object_bytes -ne $expectedBytes) {
        throw 'Zombies preparation receipt differs from pinned source/compiler/output.'
    }
}
$nameOffset = [int]$bytes[0x30] -bor ([int]$bytes[0x31] -shl 8)
$nameBytes = [System.Text.Encoding]::ASCII.GetBytes($assetName)
if ($nameOffset + $nameBytes.Length -ge $bytes.Length) { throw "Invalid script identity offset: $objectPath" }
for ($index = 0; $index -lt $nameBytes.Length; ++$index) {
    if ($bytes[$nameOffset + $index] -ne $nameBytes[$index]) { throw "Wrong script asset identity: $objectPath" }
}
if ($bytes[$nameOffset + $nameBytes.Length] -ne 0) { throw "Unterminated script asset identity: $objectPath" }
Write-Output "NOT RETAIL script deployment verified: descriptor=$descriptorPath; mounted GAME=$projectDirectory/main; asset=$objectPath; bytes=$($bytes.Length); sha256=$actualHash"
Write-Output 'This verifies deployed content and descriptor routing; packaging receipts, startup linking, and rendered gameplay require separate validation.'
