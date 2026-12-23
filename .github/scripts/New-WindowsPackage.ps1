param(
    [Parameter(Mandatory)]
    [string]$Zip,
    [Parameter(Mandatory)]
    [string]$PublishFolder,
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$archivePath = [System.IO.Path]::GetFullPath($Zip)
$publishPath = [System.IO.Path]::GetFullPath($PublishFolder)
if ((Test-Path -LiteralPath $archivePath) -or
    ((Test-Path -LiteralPath $publishPath) -and @(Get-ChildItem -LiteralPath $publishPath -Force).Count -gt 0)) {
    throw 'Use a new ZIP path and an empty publish directory.'
}

& (Join-Path $PSScriptRoot 'Test-DemucsModels.ps1') -Path (Join-Path $root 'src/SaReGaMidi.UI/Models')
$publishArguments = @('publish', (Join-Path $root 'src/SaReGaMidi.UI'), '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'true', '-p:EnableWindowsTargeting=true', '-o', $publishPath)
if ($Version) { $publishArguments += "-p:Version=$Version" }
dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw "Windows publish failed with exit code $LASTEXITCODE." }

$notes = if ($Version) { Join-Path $root "docs/release-notes/v$Version.md" } else { $null }
if (-not $notes -or -not (Test-Path -LiteralPath $notes -PathType Leaf)) { $notes = Join-Path $root 'README.md' }
Copy-Item -LiteralPath $notes -Destination (Join-Path $publishPath 'README.md')
Copy-Item -LiteralPath (Join-Path $root 'docs/development/OFFLINE_WINDOWS.md') -Destination $publishPath
foreach ($script in 'Test-WindowsPackage.ps1', 'Test-DemucsModels.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $publishPath
}

$destination = [System.IO.Path]::GetDirectoryName($archivePath)
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Compress-Archive -Path (Join-Path $publishPath '*') -DestinationPath $archivePath
$checksum = Join-Path $destination 'SHA256SUMS.txt'
(Get-FileHash -LiteralPath $archivePath).Hash.ToLowerInvariant() + '  ' + [System.IO.Path]::GetFileName($archivePath) |
    Set-Content -LiteralPath $checksum -Encoding ascii
& (Join-Path $PSScriptRoot 'Test-WindowsPackage.ps1') -Path $archivePath -ChecksumFile $checksum
