<#
.SYNOPSIS
配布用SVGの出力先がリンクなら、編集元への逆上書きを防ぐため停止する。
#>
param(
    [Parameter(Mandatory = $true)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
$output = Get-Item -LiteralPath $OutputDirectory -Force -ErrorAction SilentlyContinue
if ($null -ne $output -and ($output.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "SVG output is a link. Select a separate output directory: $OutputDirectory"
}
