<#
.SYNOPSIS
    Builds the setup program and the portable zip into the artifacts folder.
.DESCRIPTION
    Needs the .NET 10 SDK and Inno Setup 6 (https://jrsoftware.org/isinfo.php).
.EXAMPLE
    ./build.ps1 -Version 1.2.0
#>
param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string]$Version = '0.1.0'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$artifacts = Join-Path $PSScriptRoot 'artifacts'
$app = Join-Path $artifacts 'app'
if (Test-Path $artifacts) { Remove-Item $artifacts -Recurse -Force }

# Both programs go into one folder so that they share a single copy of .NET.
foreach ($project in 'DdnsWindows.App', 'DdnsWindows.Service') {
    dotnet publish "$PSScriptRoot/src/$project" -c Release -r win-x64 --self-contained -o $app `
        -p:Version=$Version -p:DebugType=embedded
}
Copy-Item "$PSScriptRoot/LICENSE" "$app/LICENSE.txt"

$iscc = (Get-Command iscc -ErrorAction SilentlyContinue).Source
if (-not $iscc) { $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" }
& $iscc /Q "/DAppVersion=$Version" "$PSScriptRoot/installer/DdnsWindows.iss"

Copy-Item "$PSScriptRoot/installer/*.cmd" $app
Compress-Archive "$app/*" (Join-Path $artifacts "DdnsWindows-$Version-portable.zip")
Get-ChildItem $artifacts -File | Format-Table Name, Length
