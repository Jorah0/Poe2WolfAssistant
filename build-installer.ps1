# Publishes PoE2 Assistant (self-contained, single file, win-x64) and builds the installer into artifacts\.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version
$publish = Join-Path $PSScriptRoot 'artifacts\publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }

dotnet publish src\Poe2Assistant.App -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $publish -nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 not found: install it from https://jrsoftware.org/isdl.php' }

& $iscc /Q "/DAppVersion=$version" installer\Poe2Assistant.iss
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Get-Item "artifacts\Poe2Assistant-Setup-$version.exe" | Select-Object Name, Length
