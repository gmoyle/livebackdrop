# Installs, reinstalls and uninstalls LiveBackdrop silently and checks each step.
# On your own PC, give it an installer built with /DSuffix=.Test and pass -Suffix .Test,
# so your real copy isn't touched. -Driver also registers the camera driver from the
# installed folder, to check that uninstalling removes it (needs an elevated shell; CI only).
param(
    [Parameter(Mandatory)][string]$Setup,
    [string]$Suffix = '',
    [switch]$Driver
)
$ErrorActionPreference = 'Stop'
$app = Join-Path $env:LOCALAPPDATA "Programs\LiveBackdrop$Suffix"
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LiveBackdrop${Suffix}_is1"
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runName = "LiveBackdrop$Suffix"
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) "LiveBackdrop$Suffix.lnk"
$driverKey = 'Registry::HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\{60CA7BC7-8057-4CE2-A1DB-F2B5A288E79A}\InprocServer32'

function Assert($ok, $what) { if (-not $ok) { throw "FAILED: $what" }; Write-Host "ok: $what" }
function Install {
    $p = Start-Process $Setup -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait -PassThru
    Assert ($p.ExitCode -eq 0) "setup exit code $($p.ExitCode)"
}

if ((Test-Path $app) -or (Test-Path $uninstallKey)) { throw "LiveBackdrop$Suffix is already installed here; not touching it." }

Install
foreach ($f in 'LiveBackdrop.exe', 'LiveBackdropCam64.dll', 'LiveBackdropCam32.dll', 'go2rtc.exe', 'gwell-proxy.exe', 'ffmpeg.exe') {
    Assert (Test-Path "$app\$f") "installed $f"
}
Assert (Test-Path $shortcut) 'Start menu shortcut'
Assert ((Get-ItemProperty $uninstallKey).DisplayVersion) "listed in Installed apps as $((Get-ItemProperty $uninstallKey).DisplayVersion)"
Assert (-not (Get-ItemProperty $runKey -Name $runName -ErrorAction SilentlyContinue)) 'start at sign-in is left off'

if ($Driver) {
    $p = Start-Process regsvr32.exe -ArgumentList '/s', "`"$app\LiveBackdropCam64.dll`"" -Wait -PassThru
    Assert ($p.ExitCode -eq 0 -and (Test-Path $driverKey)) 'driver registered from the installed folder'
}

# Install again over it, as someone would with a newer installer, while another program has the
# driver loaded, and with start at sign-in pointing at an older, unzipped copy.
if (-not (Test-Path $runKey)) { New-Item $runKey | Out-Null } # a new Windows account may not have it yet
Set-ItemProperty $runKey -Name $runName -Value '"C:\old\LiveBackdrop.exe" --minimized'
$holder = Start-Process powershell.exe -WindowStyle Hidden -PassThru -ArgumentList '-NoProfile', '-Command',
    "Add-Type -Namespace N -Name K -MemberDefinition '[DllImport(\`"kernel32\`", CharSet=CharSet.Unicode)] public static extern IntPtr LoadLibrary(string p);'; if ([N.K]::LoadLibrary('$app\LiveBackdropCam64.dll') -ne 0) { New-Item '$app\held' | Out-Null }; Start-Sleep 300"
try {
    for ($i = 0; $i -lt 60 -and -not (Test-Path "$app\held"); $i++) { Start-Sleep -Milliseconds 500 }
    Assert (Test-Path "$app\held") 'another program has the driver loaded'
    Install
    Assert ((Test-Path "$app\LiveBackdropCam64.dll") -and (Test-Path "$app\LiveBackdropCam64.dll.lbold")) 'driver in use was moved aside and replaced'
    Assert ((Get-ItemProperty $runKey).$runName -eq "`"$app\LiveBackdrop.exe`" --minimized") 'start at sign-in now opens the installed copy'
}
finally { Stop-Process -Id $holder.Id -Force -ErrorAction SilentlyContinue; $holder.WaitForExit() }

# A file an in-app update could have added.
Set-Content "$app\added-later.dll" 'x'
Start-Process "$app\unins000.exe" -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
for ($i = 0; $i -lt 60 -and (Test-Path $app); $i++) { Start-Sleep -Milliseconds 500 } # it finishes from a temporary copy
Assert (-not (Test-Path $app)) 'uninstall removed the folder'
Assert (-not (Test-Path $shortcut)) 'uninstall removed the shortcut'
Assert (-not (Test-Path $uninstallKey)) 'uninstall removed the Installed apps entry'
Assert (-not (Get-ItemProperty $runKey -Name $runName -ErrorAction SilentlyContinue)) 'uninstall removed start at sign-in'
if ($Driver) { Assert (-not (Test-Path $driverKey)) 'uninstall removed the camera driver' }
Write-Host 'Installer OK'
