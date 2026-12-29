<#
.SYNOPSIS
Removes Doorstep. Your settings and pins in %LOCALAPPDATA%\Doorstep are kept unless
you pass -RemoveData.

.DESCRIPTION
If the helper for administrator windows was installed (install.ps1 -Elevated), removing its
scheduled task and Program Files folder asks for administrator rights.
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Doorstep'),
    [switch] $RemoveData,
    # Internal: the elevated half.
    [switch] $RemoveHostOnly
)
$ErrorActionPreference = 'Stop'

$HostDir = Join-Path $env:ProgramFiles 'Doorstep'
$TaskFullName = '\Doorstep\HookHost'
$ShortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'Doorstep.lnk'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

if ($RemoveHostOnly) {
    cmd.exe /c "schtasks /delete /tn `"$TaskFullName`" /f >nul 2>&1"
    if (Test-Path $HostDir) { Remove-Item $HostDir -Recurse -Force }
    return
}

$running = Get-Process Doorstep -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    $running | Stop-Process
    Start-Sleep -Seconds 3 # Lets the elevated helper exit and release its files.
}

# Only remove the autostart entry if it points at this install.
$run = (Get-ItemProperty $RunKey -Name 'Doorstep' -ErrorAction SilentlyContinue).Doorstep
if ($run -and $run.Trim('"').StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) {
    Remove-ItemProperty $RunKey -Name 'Doorstep'
}
if (Test-Path $ShortcutPath) { Remove-Item $ShortcutPath }

# Through cmd: Windows PowerShell turns a native command's stderr into an error under 'Stop'.
cmd.exe /c "schtasks /query /tn `"$TaskFullName`" >nul 2>&1"
if ($LASTEXITCODE -eq 0 -or (Test-Path $HostDir)) {
    Write-Host 'Asking for administrator rights to remove the helper for administrator windows...'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-RemoveHostOnly')
    Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -Wait
}

if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
if ($RemoveData) {
    $data = Join-Path $env:LOCALAPPDATA 'Doorstep'
    if (Test-Path $data) { Remove-Item $data -Recurse -Force }
}
Write-Host 'Doorstep is uninstalled.'
