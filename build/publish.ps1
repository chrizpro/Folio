<#
.SYNOPSIS
  Tests, publishes and (if Inno Setup is installed) packages Folio for Windows.
.EXAMPLE
  ./build/publish.ps1                # test, publish, build the installer
  ./build/publish.ps1 -SkipTests     # just publish and package
.NOTES
  Output: artifacts\publish\win-x64 (the app) and artifacts\installer\Folio-Setup-<version>.exe.
  The installer needs Inno Setup 6 (https://jrsoftware.org/isdl.php); without it you still get the app folder.
#>
param(
    [switch]$SkipTests,
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

if (-not $Version) {
    $Version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
Write-Host "Folio $Version" -ForegroundColor Cyan

if (-not $SkipTests) {
    foreach ($project in 'tests\Folio.Core.Tests', 'tests\Folio.Pdf.Tests', 'tests\Folio.UI.Tests') {
        dotnet test $project -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "Tests failed in $project" }
    }
}

$publishDir = "$root\artifacts\publish\win-x64"
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish src\Folio.Desktop -c Release -r win-x64 --self-contained -o $publishDir -p:Version=$Version --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Write-Host "Published to $publishDir" -ForegroundColor Green

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    Write-Warning 'Inno Setup 6 not found, so no installer was built. Install it from https://jrsoftware.org/isdl.php and run this again.'
    return
}
& $iscc "/DAppVersion=$Version" "/DPublishDir=$publishDir" "$root\installer\Folio.iss"
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed' }
Write-Host "Installer: $root\artifacts\installer\Folio-Setup-$Version.exe" -ForegroundColor Green
