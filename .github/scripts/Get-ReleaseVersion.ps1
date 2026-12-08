#Requires -Version 7.2
<#
.SYNOPSIS
    Release version gate: reads <Version> from Directory.Build.props and fails unless it is strictly
    greater than every published v* tag, so a release can never ship with an unchanged version.

.DESCRIPTION
    Requires full tag history (actions/checkout with fetch-depth: 0). When running inside GitHub Actions
    the resolved values are written to $GITHUB_OUTPUT as: version, tag, previous_tag, prerelease.
#>
[CmdletBinding()]
param(
    [string] $PropsPath = 'Directory.Build.props'
)

$ErrorActionPreference = 'Stop'

function Fail([string] $message) {
    Write-Host "::error title=Release version gate::$message"
    exit 1
}

if (-not (Test-Path -LiteralPath $PropsPath)) {
    Fail "Arquivo '$PropsPath' não encontrado."
}

[xml] $props = Get-Content -LiteralPath $PropsPath -Raw
$rawVersion = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ }) | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($rawVersion)) {
    Fail "Nenhum <Version> encontrado em '$PropsPath'."
}

$rawVersion = $rawVersion.Trim()
[System.Management.Automation.SemanticVersion] $version = $null
if (-not [System.Management.Automation.SemanticVersion]::TryParse($rawVersion, [ref] $version)) {
    Fail "<Version> '$rawVersion' não é um SemVer válido (ex.: 0.2.0 ou 0.2.0-beta.1)."
}

$tag = "v$version"

$published = @(git tag --list 'v*') | ForEach-Object {
    [System.Management.Automation.SemanticVersion] $parsed = $null
    if ([System.Management.Automation.SemanticVersion]::TryParse($_.Substring(1), [ref] $parsed)) {
        [pscustomobject] @{ Tag = $_; Version = $parsed }
    }
}

if ($published | Where-Object { $_.Tag -eq $tag }) {
    Fail "A versão $version já foi publicada (tag $tag existe). Incremente <Version> em $PropsPath antes de publicar na branch release."
}

$latest = $published | Sort-Object -Property Version -Descending | Select-Object -First 1
if ($latest -and $version -le $latest.Version) {
    Fail "A versão $version não é maior que a última release ($($latest.Tag)). Incremente <Version> em $PropsPath."
}

$previousTag = if ($latest) { $latest.Tag } else { '' }
$prerelease = if ([string]::IsNullOrEmpty($version.PreReleaseLabel)) { 'false' } else { 'true' }

Write-Host "Versão aprovada: $version (tag $tag; anterior: $(if ($previousTag) { $previousTag } else { 'nenhuma' }); prerelease: $prerelease)"

if ($env:GITHUB_OUTPUT) {
    @(
        "version=$version"
        "tag=$tag"
        "previous_tag=$previousTag"
        "prerelease=$prerelease"
    ) | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
}
