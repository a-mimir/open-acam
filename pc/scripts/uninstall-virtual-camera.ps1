<#
.SYNOPSIS
Unregisters the OpenACam virtual camera media source and removes it from Program Files (asks for administrator rights).
#>
param([switch] $Elevated)

$ErrorActionPreference = "Stop"
$installDir = Join-Path $env:ProgramFiles "OpenAcam\VirtualCamera"
$dll = Join-Path $installDir "OpenAcam.VirtualCamera.dll"

if (-not $Elevated) {
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"", "-Elevated")
    $process = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList $arguments
    if ($process.ExitCode -ne 0) { throw "Uninstallation failed (exit code $($process.ExitCode))" }
    Write-Host "OpenACam virtual camera removed"
    return
}

try {
    if (Test-Path $dll) {
        $regsvr = Start-Process regsvr32.exe -ArgumentList "/u", "/s", "`"$dll`"" -Wait -PassThru
        if ($regsvr.ExitCode -ne 0) { throw "regsvr32 /u failed with exit code $($regsvr.ExitCode)" }
    }
    foreach ($service in "FrameServerMonitor", "FrameServer") {
        Stop-Service $service -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path $installDir) { Remove-Item $installDir -Recurse -Force }
    exit 0
}
catch {
    Write-Host $_ -ForegroundColor Red
    Start-Sleep -Seconds 10
    exit 1
}
