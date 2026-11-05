<#
.SYNOPSIS
Builds the Windows installer: artifacts\OpenACam-Setup-<version>.exe.

.DESCRIPTION
Publishes the PC app (self-contained, so users need no .NET), the virtual camera (NativeAOT), the signed phone
APK, then compiles installer\OpenACam.iss with Inno Setup.

Needs: the .NET 10 SDK, the MSVC build tools (NativeAOT), the JDK bundled with Android Studio, the release
signing key (android\keystore.properties, see android\app\build.gradle.kts) and Inno Setup 6.
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
# Quotes inside PATH entries break cmd scripts (vcvarsall.bat, used by NativeAOT) and the java.library.path
# Gradle passes to its worker JVMs. Stripping them only affects this process.
$env:PATH = $env:PATH -replace '"', ''
$release = Join-Path $root "artifacts\release"

# One version for both apps.
$version = ([xml](Get-Content (Join-Path $root "pc\Directory.Build.props"))).Project.PropertyGroup.Version
$gradle = Get-Content (Join-Path $root "android\app\build.gradle.kts") -Raw
if ($gradle -notmatch 'versionName = "([^"]+)"') { throw "versionName not found in android\app\build.gradle.kts" }
if ($Matches[1] -ne $version) { throw "Version mismatch: pc\Directory.Build.props has $version, the Android app $($Matches[1])" }

$iscc = @(
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 was not found. Install it, for example: winget install --id JRSoftware.InnoSetup -e" }

if (Test-Path $release) { Remove-Item $release -Recurse -Force }

Write-Host "[1/4] PC app $version" -ForegroundColor Cyan
# Self-contained and trimmed: about 50 MB instead of 230. The app is trim-safe (compiled bindings, source-generated
# JSON and COM interop); a trim warning here is a bug to fix before releasing.
$app = Join-Path $release "app"
dotnet publish (Join-Path $root "pc\src\OpenAcam.App\OpenAcam.App.csproj") -c Release -r win-x64 --self-contained `
    -p:PublishTrimmed=true -o $app --nologo
if ($LASTEXITCODE -ne 0) { throw "Publishing the PC app failed" }
# Debug symbols, SkiaSharp's native ones included (100 MB), stay out of the installer.
Get-ChildItem $app -Recurse -Filter *.pdb | Remove-Item

Write-Host "[2/4] Virtual camera" -ForegroundColor Cyan
# NativeAOT finds the MSVC linker through vswhere.exe, which is not on PATH by default.
$vsInstaller = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if (Test-Path $vsInstaller) { $env:PATH = "$vsInstaller;$env:PATH" }
dotnet publish (Join-Path $root "pc\src\OpenAcam.VirtualCamera\OpenAcam.VirtualCamera.csproj") -c Release -r win-x64 `
    -o (Join-Path $release "virtual-camera") --nologo
if ($LASTEXITCODE -ne 0) { throw "Publishing the virtual camera failed" }

Write-Host "[3/4] Phone app" -ForegroundColor Cyan
if (-not $env:JAVA_HOME) { $env:JAVA_HOME = "C:\Program Files\Android\Android Studio\jbr" }
Push-Location (Join-Path $root "android")
try {
    .\gradlew.bat assembleRelease --console=plain
    if ($LASTEXITCODE -ne 0) { throw "Building the phone app failed" }
}
finally {
    Pop-Location
}
$apk = Join-Path $root "android\app\build\outputs\apk\release\app-release.apk"
if (-not (Test-Path $apk)) { throw "No signed release APK. Create android\keystore.properties (see android\app\build.gradle.kts)." }
Copy-Item $apk (Join-Path $release "OpenACam.apk")

Write-Host "[4/4] Installer" -ForegroundColor Cyan
& $iscc "/DAppVersion=$version" "/DReleaseDir=$release" (Join-Path $PSScriptRoot "OpenACam.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
Write-Host "Done: $(Join-Path $root "artifacts\OpenACam-Setup-$version.exe")" -ForegroundColor Green
