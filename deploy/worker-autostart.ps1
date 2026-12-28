<#
Starts the restoration worker whenever you sign in to Windows, without a window. Run again after changing something.
  powershell -ExecutionPolicy Bypass -File deploy\worker-autostart.ps1 [-Address http://localhost:8490] [-Program path] [-Remove]
Its log is work\worker.log. To pause it: Stop-ScheduledTask "Simplz.Upscale worker"
#>
param([string]$Address = 'http://localhost:8490', [string]$Program = 'bin\worker\Simplz.Upscale.exe', [switch]$Remove)
$ErrorActionPreference = 'Stop'
$name = 'Simplz.Upscale worker'
if ($Remove) { Unregister-ScheduledTask $name -Confirm:$false; "Removed."; return }

$root = Split-Path $PSScriptRoot
$exe = (Resolve-Path (Join-Path $root $Program)).Path
New-Item -ItemType Directory -Force (Join-Path $root 'work') | Out-Null
$me = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$action = New-ScheduledTaskAction -Execute 'conhost.exe' -WorkingDirectory $root `
    -Argument "--headless `"$exe`" --worker $Address --log `"$(Join-Path $root 'work\worker.log')`""
# It waits by itself until the web app answers. If it ever stops, it is started again.
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit 0 -MultipleInstances IgnoreNew -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
    -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask $name -Force -Action $action -Settings $settings -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $me) `
    -Principal (New-ScheduledTaskPrincipal -UserId $me -LogonType Interactive) | Out-Null
Start-ScheduledTask $name
"Started, and it will start by itself when you sign in."
