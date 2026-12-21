# One verify command: build with warnings as errors, then run every test.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet build Poe2Assistant.sln -warnaserror -nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet test Poe2Assistant.sln --no-build -nologo -v q
exit $LASTEXITCODE
