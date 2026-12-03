#Requires -Version 7.0
param([switch]$SelfContained)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$verificationRoot = Join-Path ([IO.Path]::GetTempPath()) ('panel-number-patterns-' + [Guid]::NewGuid().ToString('N'))
$package = Join-Path $verificationRoot 'package'
$runner = Join-Path $verificationRoot 'runner'
$source = Join-Path $repo 'NumberWindowCharacters.json'
$svg = Join-Path $repo 'PanelSvg\NumberWindow.svg'
New-Item -ItemType Directory -Path $verificationRoot | Out-Null
Write-Host "Verification output: $verificationRoot"

# CIと同じ単一ファイル発行。外部SVGへのリンクを作らず、一時フォルダーだけに出力する。
dotnet publish (Join-Path $repo 'Tatehama_Interlocking_Panel.csproj') -c Release -r win-x64 --self-contained $SelfContained.IsPresent.ToString().ToLowerInvariant() -p:PublishSingleFile=true -p:CreatePanelSvgLink=false -o $package -v:q
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
$packagedJson = Join-Path $package 'NumberWindowCharacters.json'
if (!(Test-Path -LiteralPath $packagedJson) -or (Get-FileHash $source).Hash -ne (Get-FileHash $packagedJson).Hash) { throw 'Packaged JSON differs from source.' }

# 配布ZIPを経由してもJSONがそのまま残ることを確認する。
$zip = Join-Path $verificationRoot 'package.zip'
Compress-Archive -Path (Join-Path $package '*') -DestinationPath $zip
$extracted = Join-Path $verificationRoot 'extracted'
Expand-Archive -LiteralPath $zip -DestinationPath $extracted
$distributedJson = Join-Path $extracted 'NumberWindowCharacters.json'
if ((Get-FileHash $source).Hash -ne (Get-FileHash $distributedJson).Hash) { throw 'ZIP JSON differs from source.' }

dotnet build (Join-Path $repo 'Tests\NumberWindowPatterns\NumberWindowPatterns.csproj') -c Release -p:CreatePanelSvgLink=false -o $runner -v:q
if ($LASTEXITCODE -ne 0) { throw 'Test build failed.' }
$externalJson = Join-Path $runner 'NumberWindowCharacters.json'
$program = Join-Path $runner 'NumberWindowPatterns.exe'
function Invoke-PatternCase([string]$Mode, [string]$Expected) {
    & $program $Mode $Expected $svg
    if ($LASTEXITCODE -ne 0) { throw "Pattern case failed: $Mode" }
}

Copy-Item -LiteralPath $distributedJson -Destination $externalJson -Force
try {
    Invoke-PatternCase 'package' $distributedJson
    # 組込字形とは異なる合成Aを使い、正常な外部JSONによる全置換を検証する。
    $override = Join-Path $verificationRoot 'override.json'
    $data = @{ Characters = @{ A = @('11111','10001','10101','10001','10101','10001','11111') }; Fallback = @('00000','00000','00000','00000','00000','00000','00000') }
    [IO.File]::WriteAllText($override, ($data | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    Copy-Item -LiteralPath $override -Destination $externalJson -Force
    Invoke-PatternCase 'override' $override
    # 削除対象はこの試験で作った一時出力のJSONだけ。
    Remove-Item -LiteralPath $externalJson
    Invoke-PatternCase 'missing' $source
    [IO.File]::WriteAllText($externalJson, '{"Characters":{"A":["bad"]},"Fallback":[]}', [Text.UTF8Encoding]::new($false))
    Invoke-PatternCase 'invalid' $source
}
finally {
    Copy-Item -LiteralPath $distributedJson -Destination $externalJson -Force
}
Write-Host 'PASS: publish, ZIP, configured WPF glyphs, external override, missing/invalid fallback.'
