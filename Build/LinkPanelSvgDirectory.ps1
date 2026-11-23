<#
.SYNOPSIS
SVGの編集元フォルダへ、出力先からコピーせずに参照するジャンクションを作成する。
#>
param(
    [Parameter(Mandatory = $true)][string]$SourceDirectory,
    [Parameter(Mandatory = $true)][string]$LinkDirectory
)

$ErrorActionPreference = 'Stop'
$sourcePath = [IO.Path]::GetFullPath($SourceDirectory).TrimEnd('\')
$linkPath = [IO.Path]::GetFullPath($LinkDirectory).TrimEnd('\')
if (-not (Test-Path -LiteralPath $sourcePath -PathType Container)) {
    throw "SVGの編集元フォルダが存在しません。$sourcePath"
}

$existing = Get-Item -LiteralPath $linkPath -Force -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    if ($existing.LinkType -eq 'Junction' -and
        [string]::Equals([IO.Path]::GetFullPath($existing.Target[0]).TrimEnd('\'), $sourcePath, [StringComparison]::OrdinalIgnoreCase)) {
        return
    }
    throw "出力先に別のファイルまたはフォルダが存在します。$linkPath"
}

New-Item -ItemType Junction -Path $linkPath -Target $sourcePath | Out-Null
