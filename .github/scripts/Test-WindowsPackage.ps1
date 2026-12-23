param(
    [Parameter(Mandatory)]
    [string]$Path,
    [string]$ChecksumFile,
    [switch]$RunOffline,
    [string]$Report,
    [string]$FixtureDirectory
)

$ErrorActionPreference = 'Stop'
if ($FixtureDirectory -and -not $RunOffline) { throw 'Use -RunOffline with -FixtureDirectory.' }
$item = Get-Item -LiteralPath $Path
if ($ChecksumFile) {
    if ($item.PSIsContainer) { throw 'An archive is required when checking its checksum.' }
    $expected = @(Get-Content -LiteralPath $ChecksumFile | ForEach-Object {
        if ($_ -match '^([a-fA-F0-9]{64})\s+\*?(.+)$' -and $Matches[2] -ceq $item.Name) { $Matches[1] }
    })
    if ($expected.Count -ne 1 -or (Get-FileHash -LiteralPath $item.FullName).Hash -ne $expected[0]) {
        throw "The checksum did not match $($item.Name)."
    }
}

$required = @(
    'SaReGaMidi.UI.exe', 'SaReGaMidi.UI.dll', 'SaReGaMidi.UI.deps.json', 'SaReGaMidi.UI.runtimeconfig.json',
    'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationCore.dll', 'PresentationFramework.dll',
    'NAudio.Wasapi.dll', 'NAudio.WinMM.dll', 'onnxruntime.dll', 'onnxruntime_providers_shared.dll',
    'tesseract55.dll', 'leptonica-1.87.0.dll', 'tessdata/hin.traineddata', 'tessdata/LICENSE', 'licenses/tesseract.txt'
)
$nativeX64 = @('SaReGaMidi.UI.exe', 'coreclr.dll', 'onnxruntime.dll', 'tesseract55.dll', 'leptonica-1.87.0.dll')
$archive = $null
$entries = @{}

function Open-PackageFile([string]$RelativePath) {
    if ($archive) {
        if (-not $entries.ContainsKey($RelativePath) -or $entries[$RelativePath].Length -le 0) {
            throw "Package is missing $RelativePath."
        }
        return $entries[$RelativePath].Open()
    }
    $file = Get-Item -LiteralPath (Join-Path $item.FullName $RelativePath) -ErrorAction SilentlyContinue
    if (-not $file -or $file.PSIsContainer -or $file.Length -le 0) { throw "Package is missing $RelativePath." }
    return [System.IO.File]::OpenRead($file.FullName)
}

try {
    if (-not $item.PSIsContainer) {
        $archive = [System.IO.Compression.ZipFile]::OpenRead($item.FullName)
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ($entries.ContainsKey($name)) { throw "Duplicate ZIP member: $name." }
            $entries[$name] = $entry
        }
    }

    foreach ($file in $required) {
        $stream = Open-PackageFile $file
        $stream.Dispose()
    }
    foreach ($file in $nativeX64) {
        $reader = [System.IO.BinaryReader]::new((Open-PackageFile $file))
        try {
            $header = $reader.ReadBytes(64)
            if ($header.Length -ne 64 -or $header[0] -ne 0x4D -or $header[1] -ne 0x5A) {
                throw "$file is not a Windows executable or DLL."
            }
            $offset = [BitConverter]::ToInt32($header, 60)
            if ($offset -lt 64 -or $offset -gt 1048576) { throw "$file has an invalid Windows header." }
            $null = $reader.ReadBytes($offset - 64)
            if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) {
                throw "$file is not a Windows x64 binary."
            }
        } finally {
            $reader.Dispose()
        }
    }

    $runtime = [System.IO.StreamReader]::new((Open-PackageFile 'SaReGaMidi.UI.runtimeconfig.json'))
    try {
        $options = ($runtime.ReadToEnd() | ConvertFrom-Json).runtimeOptions
        if ($options.framework -or $options.frameworks -or
            'Microsoft.NETCore.App' -notin $options.includedFrameworks.name -or
            'Microsoft.WindowsDesktop.App' -notin $options.includedFrameworks.name) {
            throw 'The package does not declare a self-contained .NET and WPF runtime.'
        }
    } finally {
        $runtime.Dispose()
    }
} finally {
    if ($archive) { $archive.Dispose() }
}

$models = if ($item.PSIsContainer) { Join-Path $item.FullName 'Models' } else { $item.FullName }
& (Join-Path $PSScriptRoot 'Test-DemucsModels.ps1') -Path $models
Write-Host "Verified Windows x64 package: $($item.Name)"

if (-not $RunOffline) { return }
if (-not $IsWindows) { throw 'The installed-package smoke check needs Windows.' }
if (-not $Report) { throw 'Supply a report path for the offline run.' }
$fixturePath = if ($FixtureDirectory) {
    $fixtureItem = Get-Item -LiteralPath $FixtureDirectory
    if (-not $fixtureItem.PSIsContainer) { throw 'The fixture path must be a directory.' }
    $fixtureItem.FullName
}

$reportPath = [System.IO.Path]::GetFullPath($Report)
New-Item -ItemType Directory -Path ([System.IO.Path]::GetDirectoryName($reportPath)) -Force | Out-Null
if (Test-Path -LiteralPath $reportPath) { throw "Choose a new report path: $reportPath." }
$extraction = $null
$ruleName = 'SaReGaMidi-offline-' + [Guid]::NewGuid().ToString('N')
$ruleAdded = $false
try {
    if ($item.PSIsContainer) {
        $folder = $item.FullName
    } else {
        $extraction = [System.IO.Directory]::CreateTempSubdirectory('SaReGaMidi-qualification-')
        $folder = $extraction.FullName
        Expand-Archive -LiteralPath $item.FullName -DestinationPath $folder
    }

    $exe = Join-Path $folder 'SaReGaMidi.UI.exe'
    $profiles = @(Get-NetConnectionProfile | ForEach-Object {
        if ($_.NetworkCategory -eq 'DomainAuthenticated') { 'Domain' } else { $_.NetworkCategory.ToString() }
    })
    if ((Get-Service MpsSvc).Status -ne 'Running' -or
        @(Get-NetFirewallProfile -PolicyStore ActiveStore | Where-Object { $_.Name -in $profiles -and $_.Enabled -ne 'True' }).Count -gt 0) {
        throw 'The Windows Firewall must be active for the packaged-app offline check.'
    }
    New-NetFirewallRule -Name $ruleName -DisplayName $ruleName -Program $exe -Direction Outbound `
        -Action Block -Profile Any -Enabled True | Out-Null
    $ruleAdded = $true
    $activeRule = Get-NetFirewallRule -PolicyStore ActiveStore -Name $ruleName
    if ($activeRule.Action -ne 'Block' -or $activeRule.Enabled -ne 'True') {
        throw 'The outbound block for the packaged executable is not active.'
    }

    $start = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $folder
    $start.ArgumentList.Add('--verify-offline')
    $start.ArgumentList.Add($reportPath)
    if ($fixturePath) {
        $start.ArgumentList.Add('--fixtures')
        $start.ArgumentList.Add($fixturePath)
    }
    $timeoutMinutes = if ($fixturePath) { 40 } else { 15 }
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        if (-not $process.WaitForExit($timeoutMinutes * 60000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw "The packaged-app check timed out after $timeoutMinutes minutes."
        }
        if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) {
            throw "The packaged application exited with code $($process.ExitCode) before writing a report."
        }
        $result = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
        $result | Add-Member -NotePropertyName NetworkEnforcement -NotePropertyValue 'Windows Firewall blocked outbound traffic for the packaged executable'
        $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportPath -Encoding utf8
        if ($process.ExitCode -ne 0 -or -not $result.Passed) {
            $message = "The offline verification failed. $($result.Failure)"
            if ($env:GITHUB_ACTIONS -eq 'true') {
                $annotation = $message.Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
                Write-Host "::error title=Offline app verification::$annotation"
            }
            throw $message
        }
        Write-Host "Native offline verification passed. Report: $reportPath"
        foreach ($check in $result.Checks | Where-Object { $_.Detail }) {
            $summary = "$($check.Name) ($($check.Seconds) s) $($check.Detail)"
            if ($env:GITHUB_ACTIONS -eq 'true') {
                Write-Host ('::notice title=Offline fixture qualification::' + $summary.Replace('%', '%25'))
            } else {
                Write-Host $summary
            }
        }
    } finally {
        $process.Dispose()
    }
} finally {
    try {
        if ($ruleAdded) { Remove-NetFirewallRule -Name $ruleName }
    } finally {
        if ($extraction) { $extraction.Delete($true) }
    }
}
