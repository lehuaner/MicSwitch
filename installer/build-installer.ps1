[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$publishDir = Join-Path $repo "artifacts\publish\$Runtime"
$project = Join-Path $repo "Sources\MicSwitch\MicSwitch.csproj"
$iss = Join-Path $PSScriptRoot "MicSwitch.iss"

if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}

dotnet publish $project `
    -c $Configuration `
    -r $Runtime `
    --self-contained true `
    -p:PublishSingleFile=false `
    -p:PublishTrimmed=false `
    -o $publishDir

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$iscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
if (-not (Test-Path $iscc)) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($null -eq $command) {
        throw "ISCC.exe not found. Install Inno Setup 6 first."
    }
    $iscc = $command.Source
}

& $iscc $iss
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup compile failed with exit code $LASTEXITCODE"
}

Write-Host "Installer: $(Join-Path $repo 'artifacts\installer\MicSwitch-Setup-1.0.253-custom.1-x64.exe')"

