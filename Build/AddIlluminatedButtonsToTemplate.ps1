param(
    [Parameter(Mandatory=$true)][string]$TemplatePath,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [switch]$ReplaceExisting
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Xml.Linq
$inputPath = (Resolve-Path -LiteralPath $TemplatePath).Path
$inputHash = (Get-FileHash -LiteralPath $inputPath -Algorithm SHA256).Hash
$outputFull = [IO.Path]::GetFullPath($OutputPath)
$xml = [Xml.Linq.XDocument]::Load($inputPath, [Xml.Linq.LoadOptions]::PreserveWhitespace)
$sample = [Xml.Linq.XDocument]::Load((Join-Path $PSScriptRoot '..\Samples\IlluminatedButtons.svg'))
$root = $xml.Root
$previous = @($root.Elements() | Where-Object { $_.Attribute('id').Value -eq 'demo-illuminated-section' })
if ($previous.Count -gt 1) { throw '仮部品領域が重複しています。' }
if ($previous.Count -eq 1 -and !$ReplaceExisting) {
    throw '仮部品は追加済みです。更新時は -ReplaceExisting を明示してください。'
}
if ($ReplaceExisting -and $previous.Count -ne 1) { throw '更新対象の仮部品領域がありません。' }
$following = $null
if ($previous.Count -eq 1) { $following = $previous[0].NextNode; $previous[0].Remove() }
$existingIds = @($root.Descendants() | ForEach-Object { $_.Attribute('id').Value })
foreach ($id in @($sample.Root.Descendants() | ForEach-Object { $_.Attribute('id').Value } | Where-Object { $_ })) {
    if ($existingIds -contains $id) { throw "IDが重複します: $id" }
}
$culture = [Globalization.CultureInfo]::InvariantCulture
$box = ($root.Attribute('viewBox').Value).Trim() -split '[,\s]+'
if ($box.Length -ne 4) { throw '4値のviewBoxが必要です。' }
$v = @($box | ForEach-Object { [double]::Parse($_, $culture) })
if ($v[2] -lt 620 -or ($root.Attribute('height').Value) -notmatch '^\d+(\.\d+)?$') { throw '幅620以上・単位なしheightのひな形を指定してください。' }
$x = $v[0] + ($v[2] - 620) / 2
$y = $v[1] + $v[3] + 20
if ($previous.Count -eq 1) {
    $position = $previous[0].Attribute('transform').Value
    if ($position -notmatch '^translate\(\s*([-+\d.]+)[,\s]+([-+\d.]+)\s*\)$') { throw '仮部品領域の変換を確認してください。自動で拡縮しません。' }
    $x = [double]::Parse($Matches[1], $culture)
    $y = [double]::Parse($Matches[2], $culture)
}
$section = [Xml.Linq.XElement]::new($root.Name.Namespace.GetName('g'))
$section.SetAttributeValue('id','demo-illuminated-section')
$section.SetAttributeValue('transform', ('translate({0} {1})' -f $x.ToString($culture),$y.ToString($culture)))
foreach ($element in $sample.Root.Elements()) { $section.Add([Xml.Linq.XElement]::new($element)) }
if ($following) { $following.AddBeforeSelf($section) } else { $root.Add($section) }
$addedHeight = [Math]::Max(0, $y + [double]::Parse($sample.Root.Attribute('height').Value, $culture) - ($v[1] + $v[3]))
$height = [double]::Parse($root.Attribute('height').Value, $culture)
$root.SetAttributeValue('height',($height * ($v[3] + $addedHeight) / $v[3]).ToString($culture))
$root.SetAttributeValue('viewBox',('{0} {1} {2} {3}' -f $v[0].ToString($culture),$v[1].ToString($culture),$v[2].ToString($culture),($v[3]+$addedHeight).ToString($culture)))
if ($inputPath -eq $outputFull) {
    if ((Get-FileHash -LiteralPath $inputPath -Algorithm SHA256).Hash -ne $inputHash) { throw '読み込み後にひな形が変更されました。上書きしません。' }
    $backup = $inputPath + '.before-illuminated-' + (Get-Date -Format 'yyyyMMddHHmmss') + '.svg'
    [IO.File]::Copy($inputPath,$backup,$false)
    Write-Output "Backup: $backup"
}
$xml.Save($outputFull, [Xml.Linq.SaveOptions]::DisableFormatting)
Write-Output "Updated: $outputFull"
