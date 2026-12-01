param(
    [Parameter(Mandatory=$true)][string]$TemplatePath,
    [Parameter(Mandatory=$true)][string]$OutputPath
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Xml.Linq
$inputPath = (Resolve-Path -LiteralPath $TemplatePath).Path
$outputFull = [IO.Path]::GetFullPath($OutputPath)
$xml = [Xml.Linq.XDocument]::Load($inputPath, [Xml.Linq.LoadOptions]::PreserveWhitespace)
$sample = [Xml.Linq.XDocument]::Load((Join-Path $PSScriptRoot '..\Samples\IlluminatedButtons.svg'))
$root = $xml.Root
if ($root.Descendants() | Where-Object { $_.Attribute('id').Value -eq 'demo-illuminated-section' }) {
    throw '仮部品は追加済みです。二重追加しません。'
}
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
$section = [Xml.Linq.XElement]::new($root.Name.Namespace.GetName('g'))
$section.SetAttributeValue('id','demo-illuminated-section')
$section.SetAttributeValue('transform', ('translate({0} {1})' -f $x.ToString($culture),$y.ToString($culture)))
foreach ($element in $sample.Root.Elements()) { $section.Add([Xml.Linq.XElement]::new($element)) }
$root.Add($section)
$addedHeight = [double]::Parse($sample.Root.Attribute('height').Value, $culture) + 20
$height = [double]::Parse($root.Attribute('height').Value, $culture)
$root.SetAttributeValue('height',($height * ($v[3] + $addedHeight) / $v[3]).ToString($culture))
$root.SetAttributeValue('viewBox',('{0} {1} {2} {3}' -f $v[0].ToString($culture),$v[1].ToString($culture),$v[2].ToString($culture),($v[3]+$addedHeight).ToString($culture)))
if ($inputPath -eq $outputFull) {
    $backup = $inputPath + '.before-illuminated-' + (Get-Date -Format 'yyyyMMddHHmmss') + '.svg'
    [IO.File]::Copy($inputPath,$backup,$false)
    Write-Output "Backup: $backup"
}
$xml.Save($outputFull, [Xml.Linq.SaveOptions]::DisableFormatting)
Write-Output "Updated: $outputFull"
