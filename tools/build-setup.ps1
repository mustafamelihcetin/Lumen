# Publishes self-contained Lumen (no .NET install needed, ReadyToRun for fast start) and builds the installer.
# Output: artifacts\Lumen-Setup-<version>.exe
param([string]$Version = "1.0.0", [string]$Iscc = "")
$ErrorActionPreference = "Stop"
$root = Resolve-Path "$PSScriptRoot\.."
$pub = Join-Path $root "artifacts\publish"
if (Test-Path $pub) { Remove-Item -Recurse -Force $pub }
dotnet publish "$root\src\Lumen\Lumen.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishReadyToRun=true -p:DebugType=none -p:SatelliteResourceLanguages=tr%3Ben -p:Version=$Version -o $pub
if ($LASTEXITCODE -ne 0) { throw "publish failed" }
if (-not $Iscc) {
    $Iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc) { throw "Inno Setup 6 not found (winget install JRSoftware.InnoSetup)" }
& $Iscc "/DAppVersion=$Version" "/DSourceDir=$pub" "$root\installer\Lumen.iss"
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }
# Keep artifacts\ to the installers only: the publish folder is rebuilt every time.
Remove-Item -Recurse -Force $pub
Get-ChildItem "$root\artifacts\Lumen-Setup-*.exe" | Where-Object Name -ne "Lumen-Setup-$Version.exe" | Remove-Item -Force
Get-ChildItem "$root\artifacts\Lumen-Setup-$Version.exe"
