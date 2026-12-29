[CmdletBinding()]
param(
    [string[]] $Models = @('zh'),
    [string] $Destination = 'TelegramSearchBot/Models/TinyASR',
    [string] $Revision = 'main',
    [string] $BaseUrl = 'https://huggingface.co/TelegramMessenger/TinyASR/resolve',
    [switch] $Force
)

$ErrorActionPreference = 'Stop'

$modelList = @($Models | ForEach-Object { $_ -split '[,\s]+' } | Where-Object { $_ } | Select-Object -Unique)
if ($modelList.Count -eq 0) {
    throw 'At least one TinyASR model must be specified.'
}
foreach ($model in $modelList) {
    if ($model -notmatch '^[A-Za-z0-9_-]+$') {
        throw "Invalid TinyASR model name: $model"
    }
}
if ($Revision -notmatch '^[A-Za-z0-9._/-]+$') {
    throw "Invalid TinyASR revision: $Revision"
}

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$assets = @($modelList | ForEach-Object { @{ Remote = "${_}.tzf.gz"; Local = "${_}.tzf" } })
$assets += @{ Remote = 'silero_vad.onnx.gz'; Local = 'silero_vad.onnx' }

foreach ($asset in $assets) {
    $target = Join-Path $Destination $asset.Local
    if (-not $Force -and (Test-Path -LiteralPath $target) -and (Get-Item -LiteralPath $target).Length -gt 0) {
        Write-Host "Using cached $($asset.Local) in $Destination"
        continue
    }

    $url = "$($BaseUrl.TrimEnd('/'))/$Revision/models/$($asset.Remote)"
    $archive = "$target.download.gz"
    $temp = "$target.tmp"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $archive -MaximumRedirection 10
    try {
        if (-not (Test-Path -LiteralPath $archive) -or (Get-Item -LiteralPath $archive).Length -eq 0) {
            throw "Downloaded an empty file: $url"
        }
        $inputStream = [System.IO.File]::OpenRead($archive)
        $outputStream = [System.IO.File]::Create($temp)
        try {
            $gzip = [System.IO.Compression.GZipStream]::new($inputStream, [System.IO.Compression.CompressionMode]::Decompress)
            try { $gzip.CopyTo($outputStream) } finally { $gzip.Dispose() }
        } finally {
            $inputStream.Dispose()
            $outputStream.Dispose()
        }
        if ((Get-Item -LiteralPath $temp).Length -eq 0) {
            throw "Decompressed an empty file: $target"
        }
        Move-Item -LiteralPath $temp -Destination $target -Force
    } finally {
        Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
    }
    Write-Host "Prepared $target ($((Get-Item -LiteralPath $target).Length) bytes)"
}