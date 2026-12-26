param(
    [string]$SourceDir = (Join-Path $PSScriptRoot "..\design\app-icon"),
    [string]$Out = (Join-Path $PSScriptRoot "..\src\FancyADBMirror.App\Assets\fancyadbmirror.ico")
)
$ErrorActionPreference = 'Stop'
# Многоразмерный ICO из принятой графики дизайнера: PNG-кадры встраиваются без изменений.
$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
if (-not (Test-Path $SourceDir)) { throw "Папка с исходными PNG не найдена: $SourceDir" }
$entries = @()
foreach ($sz in $sizes) {
    $file = Join-Path $SourceDir "$sz.png"
    if (-not (Test-Path $file)) { throw "Не найден кадр иконки: $file" }
    $bytes = [IO.File]::ReadAllBytes($file)
    if ($bytes.Length -lt 8 -or $bytes[0] -ne 0x89 -or $bytes[1] -ne 0x50) { throw "Файл не PNG: $file" }
    $entries += ,@($sz, $bytes)
}
$dir = Split-Path -Parent $Out
if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
$fs = [IO.File]::Create($Out)
$bw = New-Object IO.BinaryWriter($fs)
$bw.Write([uint16]0)                # reserved
$bw.Write([uint16]1)                # type: icon
$bw.Write([uint16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
    $sz = [int]$e[0]; $data = [byte[]]$e[1]
    $dim = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
    $bw.Write($dim); $bw.Write($dim)   # width, height (0 = 256)
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1)               # planes
    $bw.Write([uint16]32)              # bpp
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($e in $entries) { $bw.Write([byte[]]$e[1]) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()
Write-Output "ICO: $Out ($((Get-Item $Out).Length) bytes, размеры: $($sizes -join ', '))"
