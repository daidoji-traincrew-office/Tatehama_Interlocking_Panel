<#
.SYNOPSIS
編集元直下のSVGをリポジトリの配布用フォルダへ追加・更新する。
#>
param(
    [string]$SourceDirectory = 'E:\Soft\TATEHAMA_Tools\新連動盤'
)

$ErrorActionPreference = 'Stop'
$sourcePath = [IO.Path]::GetFullPath($SourceDirectory)
$targetPath = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\PanelSvg'))
if (-not (Test-Path -LiteralPath $sourcePath -PathType Container)) {
    throw "SVGの編集元フォルダが存在しません。$sourcePath"
}

$target = Get-Item -LiteralPath $targetPath -Force -ErrorAction SilentlyContinue
if ($null -ne $target -and ($target.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "配布用フォルダにリンクは使用できません。$targetPath"
}

New-Item -ItemType Directory -Path $targetPath -Force | Out-Null
$files = @(Get-ChildItem -LiteralPath $sourcePath -Filter '*.svg' -File)
foreach ($file in $files) {
    $destination = Join-Path $targetPath $file.Name
    $existing = Get-Item -LiteralPath $destination -Force -ErrorAction SilentlyContinue
    if ($null -ne $existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "配布用SVGにリンクは使用できません。$destination"
    }
    Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
}
Write-Host "SVG同期完了 ($($files.Count)ファイル)"
