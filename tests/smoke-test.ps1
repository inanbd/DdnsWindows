<#
.SYNOPSIS
    Installs, uses, upgrades and removes the packages made by build.ps1. Changes this computer, so it is meant for CI.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = New-Item -ItemType Directory -Force (Join-Path $root 'artifacts/smoke-test')
$setup = (Get-Item "$root/artifacts/DdnsWindows-*-setup.exe").FullName
$app = "$env:ProgramFiles\DdnsWindows"
$service = "$app\DdnsWindows.Service.exe"
$data = "$env:ProgramData\DdnsWindows"

function Step($name) { Write-Host "`n=== $name" -ForegroundColor Cyan }
function Check($condition, $message) { if ($condition) { Write-Host "ok: $message" } else { throw "FAILED: $message" } }

# Start-Process -Wait also waits for child processes, and setup leaves the tray icon running.
function WaitFor($process) {
    $null = $process.Handle # Without this, PowerShell loses the exit code.
    if (-not $process.WaitForExit(120000)) { $process.Kill($true); throw "FAILED: $($process.ProcessName) did not finish in time" }
}
function WaitUntil([scriptblock]$condition) {
    for ($i = 0; $i -lt 60 -and -not (& $condition); $i++) { Start-Sleep 1 }
    & $condition
}
function Install {
    $process = Start-Process $setup '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$out\setup.log" -PassThru
    WaitFor $process
    Check ($process.ExitCode -eq 0) "setup exits with 0 (got $($process.ExitCode))"
    Check ((Get-Service DdnsWindows).Status -eq 'Running') 'the service is running'
}

try {
    Step 'Install'
    Install
    $info = Get-CimInstance Win32_Service -Filter "Name='DdnsWindows'"
    Check ($info.StartName -eq 'NT AUTHORITY\LocalService') 'the service runs as LocalService'
    Check ($info.StartMode -eq 'Auto') 'the service starts with Windows'

    Step 'Permissions'
    $acl = Get-Acl $data
    $acl.Access | Format-Table IdentityReference, FileSystemRights | Out-String | Write-Host
    Check $acl.AreAccessRulesProtected 'the data folder does not inherit permissions'
    $who = $acl.Access.IdentityReference.Value | Sort-Object -Unique
    Check (-not (Compare-Object $who @('BUILTIN\Administrators', 'NT AUTHORITY\SYSTEM', 'NT SERVICE\DdnsWindows'))) 'only administrators, the system and the service have access'

    Step 'Status'
    Start-Sleep 8
    $status = & $service status
    $status | Write-Host
    Check ($LASTEXITCODE -eq 0) 'status works'
    Check ($status -match 'Access +full') 'an administrator has full access'

    Step 'Update a record through the installed service'
    $env:DDNSWINDOWS_TEST_INSTALLED_SERVICE = '1'
    dotnet test "$root/tests/DdnsWindows.Tests" -c Release --no-build --filter InstalledServiceTests
    Check ($LASTEXITCODE -eq 0) 'the installed service updates a record'

    Step 'Standard user'
    $password = 'Aa1!' + [guid]::NewGuid().ToString('N')
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    New-LocalUser ddnstest -Password $secure | Out-Null
    Add-LocalGroupMember -SID S-1-5-32-545 -Member ddnstest
    $credential = [pscredential]::new("$env:COMPUTERNAME\ddnstest", $secure)
    $common = "$env:PUBLIC\ddnstest"
    New-Item -ItemType Directory -Force $common | Out-Null
    icacls $common /grant 'ddnstest:(OI)(CI)M' | Out-Null
    WaitFor (Start-Process cmd.exe "/c `"`"$service`" status > $common\status.txt 2>&1 & type $data\config.json > $common\config.txt 2>&1`"" -Credential $credential -WorkingDirectory $common -PassThru)
    $seen = Get-Content "$common\status.txt"
    $seen | Write-Host
    Check ($seen -match 'Access +view only') 'a standard user can only view'
    Check ((Get-Content "$common\config.txt" -Raw) -match 'denied') 'a standard user cannot read the configuration'

    Step 'Desktop app'
    # Setup already started the tray icon, so this asks that copy to show its window and exits.
    WaitFor (Start-Process "$app\DdnsWindows.exe" -PassThru)
    Check (WaitUntil { (Get-Process DdnsWindows).MainWindowTitle -eq 'DdnsWindows' }) 'the running app shows its window'
    Start-Sleep 5
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
    $image.Save("$out\app.png")

    Step 'Upgrade while everything is running'
    Install
    Check ((& $service status) -match 'Access +full') 'the service answers after the upgrade'

    Step 'Uninstall'
    Start-Process "$app\unins000.exe" '/VERYSILENT', '/SUPPRESSMSGBOXES'
    Check (WaitUntil { -not (Get-Service DdnsWindows -ErrorAction SilentlyContinue) }) 'the service is gone'
    Check (WaitUntil { -not (Test-Path $service) }) 'the program files are gone'
    Check (Test-Path "$data\config.json") 'the settings are kept'

    Step 'Portable version'
    $portable = 'C:\DdnsWindowsPortable'
    Expand-Archive (Get-Item "$root/artifacts/DdnsWindows-*-portable.zip").FullName $portable
    & "$portable\DdnsWindows.Service.exe" install
    Check ($LASTEXITCODE -eq 0) 'the portable version installs its service'
    & "$portable\DdnsWindows.Service.exe" status
    Check ($LASTEXITCODE -eq 0) 'the portable service answers'
    & "$portable\DdnsWindows.Service.exe" uninstall --delete-data
    Check ($LASTEXITCODE -eq 0) 'the portable version removes its service'
    Check (-not (Test-Path $data)) 'the settings are deleted on request'

    Step 'Portable version from a user folder'
    $download = "$env:USERPROFILE\Downloads\DdnsWindows-portable"
    Copy-Item $portable $download -Recurse
    & "$download\DdnsWindows.Service.exe" install
    Check ($LASTEXITCODE -eq 0) 'it installs from the Downloads folder'
    Check ((Get-CimInstance Win32_Service -Filter "Name='DdnsWindows'").PathName -eq "`"$service`"") 'the service runs from Program Files'
    Check (Test-Path "$app\DdnsWindows.exe") 'the app was copied too'
    & $service status
    Check ($LASTEXITCODE -eq 0) 'the copied service answers'
    & $service uninstall --delete-data
    Check ($LASTEXITCODE -eq 0) 'the copied service can be removed'
}
finally {
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-15) } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in 'DdnsWindows', '.NET Runtime', 'Application Error' } |
        Format-List TimeCreated, ProviderName, LevelDisplayName, Message | Out-String -Width 300 | Tee-Object "$out\events.txt" | Write-Host
}
