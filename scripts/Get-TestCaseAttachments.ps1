#requires -Version 7.0
<#
.SYNOPSIS
Downloads PASelenium inputs attached to explicitly selected Azure Test Plans cases.
.DESCRIPTION
Uses SYSTEM_ACCESSTOKEN or AZURE_DEVOPS_ACCESS_TOKEN as a bearer token, or
AZURE_DEVOPS_EXT_PAT as a PAT. Never put tokens in the script or command line.
By default each case must have exactly one MasterConfig.ini, ProjectConfig.ini,
*.xlsx, and a same-stem .ini (Demo.xlsx uses Demo.ini).
InputKind ProjectConfig downloads only ProjectConfig.ini
for a pipeline download smoke test. Other attachments are ignored.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^https://dev\.azure\.com/[^/?#]+/?$')]
    [string]$OrganizationUrl,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Project,
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$PlanId,
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$SuiteId,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$TestCaseIds,
    [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$OutputDirectory,
    [ValidateSet('All', 'ProjectConfig')][string]$InputKind = 'All'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($TestCaseIds -notmatch '^\s*[1-9]\d*(\s*,\s*[1-9]\d*)*\s*$') {
    throw 'TestCaseIds must be comma-separated positive work-item IDs, for example 107,108. Wildcards are not supported.'
}
$selectedIds = @($TestCaseIds.Split(',') | ForEach-Object { [int]$_.Trim() } | Select-Object -Unique)
$headers = @{ Accept = 'application/json' }
if (-not [string]::IsNullOrWhiteSpace($env:SYSTEM_ACCESSTOKEN)) {
    $headers.Authorization = "Bearer $env:SYSTEM_ACCESSTOKEN"
} elseif (-not [string]::IsNullOrWhiteSpace($env:AZURE_DEVOPS_ACCESS_TOKEN)) {
    $headers.Authorization = "Bearer $env:AZURE_DEVOPS_ACCESS_TOKEN"
} elseif (-not [string]::IsNullOrWhiteSpace($env:AZURE_DEVOPS_EXT_PAT)) {
    $headers.Authorization = 'Basic ' + [Convert]::ToBase64String(
        [Text.Encoding]::UTF8.GetBytes(':' + $env:AZURE_DEVOPS_EXT_PAT)
    )
} else {
    throw 'Set SYSTEM_ACCESSTOKEN, AZURE_DEVOPS_ACCESS_TOKEN, or AZURE_DEVOPS_EXT_PAT before downloading.'
}

$baseUri = $OrganizationUrl.TrimEnd('/') + '/' + [Uri]::EscapeDataString($Project) + '/_apis'
$suiteUri = "$baseUri/testplan/Plans/$PlanId/Suites/$SuiteId/TestCase?api-version=7.1"
$suiteCaseIds = @(
    $continuation = ''
    do {
        $uri = $suiteUri
        if ($continuation) { $uri += '&continuationToken=' + [Uri]::EscapeDataString($continuation) }
        $page = Invoke-RestMethod -Uri $uri -Headers $headers -ResponseHeadersVariable responseHeaders
        if (-not $page -or -not $page.PSObject.Properties['value']) {
            throw 'Test suite API did not return JSON with a value collection. Check authentication, project, plan, and suite.'
        }
        foreach ($case in $page.value) { [int]$case.workItem.id }
        $continuation = ''
        if ($responseHeaders.ContainsKey('x-ms-continuationtoken')) {
            $continuation = $responseHeaders['x-ms-continuationtoken'] -join ''
        }
    } while ($continuation)
)
foreach ($id in $selectedIds) {
    if ($id -notin $suiteCaseIds) { throw "Test case $id is not in plan $PlanId / suite $SuiteId. Child suites are not included." }
}

$outputPath = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $outputPath) {
    if (-not (Test-Path -LiteralPath $outputPath -PathType Container) -or
        @(Get-ChildItem -LiteralPath $outputPath -Force).Count -gt 0) {
        throw "OutputDirectory must be new or empty to prevent stale inputs: $outputPath"
    }
}
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
$manifest = @(
    foreach ($id in $selectedIds) {
        $item = Invoke-RestMethod -Uri "$baseUri/wit/workitems/${id}?`$expand=relations&api-version=7.1" -Headers $headers
        if (-not $item -or -not $item.PSObject.Properties['fields'] -or
            $item.fields.'System.WorkItemType' -ne 'Test Case') {
            throw "Work item $id is not a Test Case or the response is not valid work-item JSON."
        }
        $attachments = @()
        if ($item.PSObject.Properties['relations']) {
            $attachments = @($item.relations | Where-Object rel -EQ 'AttachedFile')
        }
        $groups = [ordered]@{
            MasterConfigPath = @($attachments | Where-Object { $_.attributes.name -ieq 'MasterConfig.ini' })
            ProjectConfigPath = @($attachments | Where-Object { $_.attributes.name -ieq 'ProjectConfig.ini' })
            ExcelPath = @($attachments | Where-Object { $_.attributes.name -ilike '*.xlsx' })
            ObjectRepositoryPath = @()
        }
        if ($InputKind -eq 'ProjectConfig') {
            $groups = [ordered]@{ ProjectConfigPath = $groups.ProjectConfigPath }
        }
        $caseDirectory = Join-Path $outputPath $id
        New-Item -ItemType Directory -Path $caseDirectory | Out-Null
        $entry = [ordered]@{ TestCaseId = $id; Title = $item.fields.'System.Title' }
        foreach ($key in $groups.Keys) {
            $matchingAttachments = $groups[$key]
            if ($key -eq 'ObjectRepositoryPath') {
                $repositoryName = [IO.Path]::ChangeExtension([IO.Path]::GetFileName($entry.ExcelPath), '.ini')
                if ($repositoryName -iin @('MasterConfig.ini', 'ProjectConfig.ini')) {
                    throw "Test case ${id}: workbook requires object repository '$repositoryName', which conflicts with a configuration attachment."
                }
                $matchingAttachments = @($attachments | Where-Object { $_.attributes.name -ieq $repositoryName })
                if ($matchingAttachments.Count -ne 1) {
                    throw "Test case ${id}: expected exactly one ObjectRepositoryPath attachment named '$repositoryName'; found $($matchingAttachments.Count)."
                }
            }
            if ($matchingAttachments.Count -ne 1) {
                throw "Test case ${id}: expected exactly one $key attachment; found $($matchingAttachments.Count)."
            }
            $attachment = $matchingAttachments[0]
            $name = [string]$attachment.attributes.name
            if ($name -match '[<>:"/\\|?*\x00-\x1f]' -or $name.EndsWith('.') -or
                $name.EndsWith(' ') -or $name -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)') {
                throw "Test case ${id}: unsafe attachment filename '$name'."
            }
            # Rebuild the URL from a GUID; never send credentials to an attachment-supplied host.
            if ([string]$attachment.url -notmatch '/_apis/wit/attachments/([0-9a-fA-F-]{36})(?:\?|$)') {
                throw "Test case ${id}: invalid attachment URL for '$name'."
            }
            $attachmentId = [guid]$Matches[1]
            $filePath = Join-Path $caseDirectory $name
            $downloadUri = "$baseUri/wit/attachments/${attachmentId}?download=true&api-version=7.1"
            Write-Host "Downloading test case ${id}: $name"
            $response = Invoke-WebRequest -Uri $downloadUri -Headers $headers -OutFile $filePath -PassThru
            if (($response.Headers['Content-Type'] -join '') -match 'text/html' -or
                (Get-Item -LiteralPath $filePath).Length -eq 0) {
                throw "Test case ${id}: empty download or HTML sign-in response for '$name'."
            }
            $entry[$key] = $filePath
        }
        if ($InputKind -eq 'All') {
            $entry.ExcelFile = [IO.Path]::GetFileName($entry.ExcelPath)
            $entry.ObjectRepositoryFile = [IO.Path]::GetFileName($entry.ObjectRepositoryPath)
        }
        [pscustomobject]$entry
    }
)
$manifestPath = Join-Path $outputPath 'manifest.json'
ConvertTo-Json -InputObject $manifest -Depth 5 | Set-Content -LiteralPath $manifestPath -Encoding utf8
Write-Host "Prepared $($manifest.Count) test case(s). Manifest: $manifestPath"
$manifest
