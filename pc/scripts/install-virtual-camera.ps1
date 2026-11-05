<#
.SYNOPSIS
Builds the OpenACam virtual camera media source (NativeAOT) and registers it with Windows.

.DESCRIPTION
The build runs as the current user; the installation step asks for administrator rights (UAC) because
the DLL is registered in HKLM and loaded by Windows services (Frame Server runs as LocalService, its
monitor as LocalSystem). It is installed under Program Files so that only administrators can replace it.
Run it again after changing OpenAcam.VirtualCamera.
#>
param(
    [switch] $Elevated,
    [string] $Source
)

$ErrorActionPreference = "Stop"
$pcRoot = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $pcRoot "artifacts\virtual-camera"
$installDir = Join-Path $env:ProgramFiles "OpenAcam\VirtualCamera"
$logDir = Join-Path $env:ProgramData "OpenAcam\logs"
$dllName = "OpenAcam.VirtualCamera.dll"

if (-not $Elevated) {
    # A quote inside a PATH entry breaks vcvarsall.bat, which NativeAOT runs to find the linker.
    $env:PATH = $env:PATH -replace '"', ''
    # NativeAOT finds the MSVC linker through vswhere.exe, which is not on PATH by default.
    $vsInstaller = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
    if (Test-Path $vsInstaller) { $env:PATH = "$vsInstaller;$env:PATH" }

    $project = Join-Path $pcRoot "src\OpenAcam.VirtualCamera\OpenAcam.VirtualCamera.csproj"
    dotnet publish $project -c Release -r win-x64 -o $artifacts --nologo
    if ($LASTEXITCODE -ne 0) { throw "Building the virtual camera failed" }

    Write-Host "Installing (Windows will ask for administrator rights)..."
    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"", "-Elevated", "-Source", "`"$artifacts`"")
    $process = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList $arguments
    if ($process.ExitCode -ne 0) { throw "Installation failed (exit code $($process.ExitCode))" }
    Write-Host "OpenACam virtual camera installed in $installDir"
    return
}

try {
    # Frame Server keeps the DLL loaded; stop it so the file can be replaced. Windows restarts it on demand.
    foreach ($service in "FrameServerMonitor", "FrameServer") {
        Stop-Service $service -Force -ErrorAction SilentlyContinue
    }

    New-Item -ItemType Directory -Force $installDir | Out-Null
    Copy-Item (Join-Path $Source $dllName) $installDir -Force
    $dll = Join-Path $installDir $dllName

    $regsvr = Start-Process regsvr32.exe -ArgumentList "/s", "`"$dll`"" -Wait -PassThru
    if ($regsvr.ExitCode -ne 0) { throw "regsvr32 failed with exit code $($regsvr.ExitCode)" }

    # The media source logs here; the services must be able to write (S-1-5-19 LocalService, S-1-5-18 LocalSystem).
    New-Item -ItemType Directory -Force $logDir | Out-Null
    icacls $logDir /grant "*S-1-5-19:(OI)(CI)M" "*S-1-5-18:(OI)(CI)M" | Out-Null
    exit 0
}
catch {
    Write-Host $_ -ForegroundColor Red
    Start-Sleep -Seconds 10
    exit 1
}
