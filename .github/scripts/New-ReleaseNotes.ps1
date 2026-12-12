#Requires -Version 7.2
<#
.SYNOPSIS
    Builds the GitHub Release body from Conventional Commits between the previous v* tag and HEAD.

.DESCRIPTION
    The body is also rendered inside LL's own updater (MarkdownDocumentParser), so it only uses
    headings, bullets, **bold**, `code`, and links — no tables, HTML, or emoji.

    A hand-written note for the version (docs/releases/v<Version>.md, e.g. what users should do after
    updating) goes right below the title, before the commit list.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Version,
    [string] $PreviousTag = '',
    [string] $Repository = $env:GITHUB_REPOSITORY,
    [string] $OutputPath = 'release-notes.md',
    [string] $NotesDirectory = (Join-Path $PSScriptRoot '..' '..' 'docs' 'releases')
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$sections = [ordered] @{
    'feat'     = 'Novidades'
    'fix'      = 'Correções'
    'perf'     = 'Desempenho'
    'refactor' = 'Refatorações'
    'docs'     = 'Documentação'
    'test'     = 'Testes'
    'other'    = 'Manutenção'
}
$buckets = @{}
foreach ($key in $sections.Keys) { $buckets[$key] = [System.Collections.Generic.List[string]]::new() }

$range = if ([string]::IsNullOrWhiteSpace($PreviousTag)) { 'HEAD' } else { "$PreviousTag..HEAD" }
$separator = [char] 0x1f
$lines = @(git log $range --no-merges "--pretty=format:%h$separator%s")

$pattern = '^(?<type>[a-zA-Z]+)(\((?<scope>[^)]+)\))?(?<breaking>!)?:\s*(?<subject>.+)$'
foreach ($line in $lines) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    $hash, $subject = $line -split $separator, 2

    $type = 'other'
    $text = $subject
    if ($subject -match $pattern) {
        $candidate = $Matches.type.ToLowerInvariant()
        $type = if ($buckets.Contains($candidate)) { $candidate } else { 'other' }
        $text = $Matches.subject
        if ($Matches.scope) { $text = "**$($Matches.scope)**: $text" }
        if ($Matches.breaking) { $text = "**BREAKING** $text" }
    }

    $commitRef = if ($Repository) { "[$hash](https://github.com/$Repository/commit/$hash)" } else { "``$hash``" }
    $buckets[$type].Add("- $text ($commitRef)")
}

$sb = [System.Text.StringBuilder]::new()
[void] $sb.AppendLine("## LL v$Version")
[void] $sb.AppendLine()

$versionNote = Join-Path $NotesDirectory "v$Version.md"
if (Test-Path -LiteralPath $versionNote) {
    [void] $sb.AppendLine((Get-Content -LiteralPath $versionNote -Raw -Encoding utf8).Trim())
    [void] $sb.AppendLine()
}

$hasChanges = $false
foreach ($key in $sections.Keys) {
    if ($buckets[$key].Count -eq 0) { continue }
    $hasChanges = $true
    [void] $sb.AppendLine("### $($sections[$key])")
    foreach ($entry in $buckets[$key]) { [void] $sb.AppendLine($entry) }
    [void] $sb.AppendLine()
}

if (-not $hasChanges) {
    [void] $sb.AppendLine('- Nenhuma alteração registrada desde a release anterior.')
    [void] $sb.AppendLine()
}

[void] $sb.AppendLine('### Downloads')
[void] $sb.AppendLine("- **Windows**: ``LL-$Version-win-x64.zip`` / ``LL-$Version-win-arm64.zip``")
[void] $sb.AppendLine("- **Linux**: ``LL-$Version-linux-x64.zip`` / ``LL-$Version-linux-arm64.zip`` — rode ``Packaging/linux/install-desktop.sh`` para criar o atalho.")
[void] $sb.AppendLine('- Builds self-contained (não exigem .NET instalado). Cada pacote tem um arquivo `.sha256` usado pelo auto-updater do LL.')
[void] $sb.AppendLine('- O LL não contém arquivos, chaves ou assets de jogos (BYOF).')

if ($Repository -and -not [string]::IsNullOrWhiteSpace($PreviousTag)) {
    [void] $sb.AppendLine()
    [void] $sb.AppendLine("Comparação completa: [$PreviousTag...v$Version](https://github.com/$Repository/compare/$PreviousTag...v$Version)")
}

Set-Content -LiteralPath $OutputPath -Value $sb.ToString() -Encoding utf8NoBOM
Write-Host "Release notes written to $OutputPath ($($lines.Count) commit(s) since $(if ($PreviousTag) { $PreviousTag } else { 'o início' }))."
