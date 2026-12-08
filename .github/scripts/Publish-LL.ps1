#Requires -Version 7.2
<#
.SYNOPSIS
    Publishes LL.App self-contained for one runtime identifier and packages it as
    LL-<version>-<rid>.zip plus LL-<version>-<rid>.zip.sha256.

.DESCRIPTION
    Asset names must contain the RID token (win-x64, osx-arm64, linux-x64, ...) and ship a sibling
    ".sha256" file: SelfUpdateService.MatchPlatformAsset and its checksum lookup depend on that contract.
    - Windows: zip of the publish folder (icon embedded via <ApplicationIcon>).
    - macOS:   LL.app bundle (Info.plist stamped with the version + ll-icon.icns), ad-hoc signed, zipped with ditto.
    - Linux:   zip of the publish folder created with `zip -y` so the executable bit survives.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Rid,
    [Parameter(Mandatory)] [string] $Version,
    [string] $OutputDirectory = 'artifacts',
    [string] $Project = 'src/LL.App/LL.App.csproj'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$packageName = "LL-$Version-$Rid"
$workRoot = Join-Path ([System.IO.Path]::GetTempPath()) "ll-publish-$Rid-$([guid]::NewGuid().ToString('N'))"
$publishDir = Join-Path $workRoot 'publish'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
$zipPath = Join-Path $OutputDirectory "$packageName.zip"

Write-Host "Publishing $Project for $Rid (v$Version)..."
dotnet publish $Project `
    -c Release `
    -r $Rid `
    --self-contained true `
    -o $publishDir `
    -p:Version=$Version `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:ContinuousIntegrationBuild=true

try {
    if ($Rid.StartsWith('osx-')) {
        $appDir = Join-Path $workRoot 'LL.app'
        $macOsDir = Join-Path $appDir 'Contents/MacOS'
        $resourcesDir = Join-Path $appDir 'Contents/Resources'
        New-Item -ItemType Directory -Force -Path $macOsDir, $resourcesDir | Out-Null

        Copy-Item -Path (Join-Path $publishDir '*') -Destination $macOsDir -Recurse
        Copy-Item -LiteralPath 'src/LL.App/Assets/ll-icon.icns' -Destination $resourcesDir
        $plistPath = Join-Path $appDir 'Contents/Info.plist'
        Copy-Item -LiteralPath 'src/LL.App/Packaging/macos/Info.plist' -Destination $plistPath

        $shortVersion = ($Version -split '[-+]')[0]
        /usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString $shortVersion" $plistPath
        /usr/libexec/PlistBuddy -c "Add :CFBundleVersion string $Version" $plistPath

        chmod +x (Join-Path $macOsDir 'LL.App')
        # Apple Silicon refuses to run unsigned binaries; an ad-hoc signature keeps the bundle launchable.
        codesign --force --deep --sign - $appDir
        ditto -c -k --sequesterRsrc --keepParent $appDir $zipPath
    }
    elseif ($Rid.StartsWith('linux-')) {
        $stageDir = Join-Path $workRoot $packageName
        Move-Item -LiteralPath $publishDir -Destination $stageDir
        chmod +x (Join-Path $stageDir 'LL.App')
        chmod +x (Join-Path $stageDir 'Packaging/linux/install-desktop.sh')
        Push-Location $workRoot
        try { zip -r -y -q $zipPath $packageName } finally { Pop-Location }
    }
    else {
        $stageDir = Join-Path $workRoot $packageName
        Move-Item -LiteralPath $publishDir -Destination $stageDir
        [System.IO.Compression.ZipFile]::CreateFromDirectory(
            $stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    }
}
finally {
    Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
}

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaLine = "$hash  $packageName.zip"
Set-Content -LiteralPath "$zipPath.sha256" -Value $shaLine -Encoding utf8NoBOM -NoNewline

$sizeMb = [math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 1)
Write-Host "Created $zipPath ($sizeMb MB)"
Write-Host "SHA-256: $shaLine"
