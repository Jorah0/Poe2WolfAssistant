# Publishes PoE2 Assistant (self-contained, win-x64: one exe and the five WPF DLLs next to it, which would otherwise be unpacked into TEMP for every version) and builds the installer into artifacts\.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$publish = Join-Path $PSScriptRoot 'artifacts\publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

dotnet publish src\Poe2Assistant.App -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:DebugType=none -o $publish -nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Code-sign what was just built (the app inside the installer, then the installer): self-update only installs an
# installer signed with the same certificate as the running app. The key stays in this PC's certificate store.
$signer = Join-Path $HOME '.claude\hooks\signed-push.py'
function Sign-Program([string]$file) {
    if (-not (Test-Path $signer)) { Write-Warning "Not signed (no signing tool on this PC): $file"; return }
    & python $signer sign --new --as 'PoE2 Assistant' $file
    if ($LASTEXITCODE -ne 0) { throw "Signing failed: $file" }
}
Sign-Program (Join-Path $publish 'Poe2Assistant.exe')

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found: install it from https://jrsoftware.org/isdl.php' }

& $iscc /Q "/DAppVersion=$version" installer\Poe2Assistant.iss
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Sign-Program (Resolve-Path "artifacts\Poe2Assistant-Setup-$version.exe")
Get-Item "artifacts\Poe2Assistant-Setup-$version.exe" | Select-Object Name, Length
