#requires -Version 7.0
<#
.SYNOPSIS
Creates four harmless attachment fixtures for API download testing (not Selenium execution).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateSet('Login', 'Search')][string]$Scenario = 'Login'
)
$ErrorActionPreference = 'Stop'
$directory = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $directory) -and @(Get-ChildItem -LiteralPath $directory -Force).Count) {
    throw "Choose a new or empty directory: $directory"
}
New-Item -ItemType Directory -Path $directory -Force | Out-Null
@"
; API fixture: $Scenario - NOT a production PASelenium configuration
WRITETODATABASE = No
OBJECTREPOPATH = Demo_objectrepo.ini
EXCELPATH = Demo.xlsx
LOGFILEPATH = logs
TESTOUTPUTPATH = tests
"@ | Set-Content -LiteralPath (Join-Path $directory 'MasterConfig.ini') -Encoding utf8
@"
; API fixture: $Scenario
OIMCTS_SAT = https://example.invalid/$($Scenario.ToLowerInvariant())
"@ | Set-Content -LiteralPath (Join-Path $directory 'ProjectConfig.ini') -Encoding utf8
@"
; API fixture only; replace with real PASelenium element definitions
[$Scenario]
ExampleElement = id=example
"@ | Set-Content -LiteralPath (Join-Path $directory 'Demo_objectrepo.ini') -Encoding utf8

$parts = [ordered]@{
    '[Content_Types].xml' = '<?xml version="1.0" encoding="UTF-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>'
    '_rels/.rels' = '<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>'
    'xl/workbook.xml' = '<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Download fixture" sheetId="1" r:id="rId1"/></sheets></workbook>'
    'xl/_rels/workbook.xml.rels' = '<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>'
    'xl/worksheets/sheet1.xml' = "<?xml version=`"1.0`" encoding=`"UTF-8`"?><worksheet xmlns=`"http://schemas.openxmlformats.org/spreadsheetml/2006/main`"><sheetData><row r=`"1`"><c r=`"A1`" t=`"inlineStr`"><is><t>$Scenario API download fixture - not a PASelenium test</t></is></c></row></sheetData></worksheet>"
}
$archive = [IO.Compression.ZipFile]::Open((Join-Path $directory 'Demo.xlsx'), [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($part in $parts.Keys) {
        $writer = [IO.StreamWriter]::new($archive.CreateEntry($part).Open(), [Text.UTF8Encoding]::new($false))
        try { $writer.Write($parts[$part]) } finally { $writer.Dispose() }
    }
} finally {
    $archive.Dispose()
}
Write-Host "Created API fixtures in $directory. Attach all four files to the matching Test Case."
