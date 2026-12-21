param(
    [Parameter(Mandatory)]
    [string]$Path
)

$ErrorActionPreference = 'Stop'
$models = [ordered]@{
    'htdemucs_ft_vocals.onnx' = '8c5d5e2da1f27050240bb80236673307ee3b40d4b064066d9350f4d64bfd544d'
    'htdemucs_ft_drums.onnx' = 'f76b68af36066e38885b369299b5032a861038f9b49da5aa6cf1c31cfa69cf27'
    'htdemucs_ft_bass.onnx' = '2a74d9283fc2336fcc58d50f87a7080aff57aea372f65cfe3f0211ea1ff16182'
    'htdemucs_ft_other.onnx' = '90e11806c1bb558ca9d9c7e909d28a2854f7f217982e90482dbed6442513daad'
}

$item = Get-Item -LiteralPath $Path
$archive = $null
if (-not $item.PSIsContainer) {
    $archive = [System.IO.Compression.ZipFile]::OpenRead($item.FullName)
}

try {
    foreach ($name in $models.Keys) {
        if ($archive) {
            $entryName = "Models/$name"
            $entry = $archive.GetEntry($entryName) ?? $archive.GetEntry($entryName.Replace('/', '\'))
            if (-not $entry) {
                throw "Release ZIP is missing $entryName."
            }
            $stream = $entry.Open()
            try {
                $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
            } finally {
                $stream.Dispose()
            }
        } else {
            $model = Join-Path $item.FullName $name
            if (-not (Test-Path -LiteralPath $model -PathType Leaf)) {
                throw "Model folder is missing $name."
            }
            $hash = (Get-FileHash -LiteralPath $model -Algorithm SHA256).Hash
        }

        if ($hash -ne $models[$name]) {
            throw "Unexpected SHA-256 for $name. Supply the pinned ONNX model, including its Git LFS contents."
        }
        Write-Host "Verified $name"
    }
} finally {
    if ($archive) {
        $archive.Dispose()
    }
}
