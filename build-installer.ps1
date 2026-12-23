# Tests, publishes and packages Prism Cleaner. Result: artifacts\PrismCleaner-Setup-<version>.msi
$ErrorActionPreference = 'Stop'; Set-Location $PSScriptRoot
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
function Invoke-Step { & $dotnet @args; if ($LASTEXITCODE) { throw "Failed: dotnet $args" } }
Invoke-Step test tests/PrismCleaner.Tests -v q --nologo
if (Test-Path artifacts\app) { Remove-Item artifacts\app -Recurse -Force }
Invoke-Step publish src/PrismCleaner.App -c Release -r win-x64 --self-contained true -o artifacts/app '-p:DebugType=none' -v q --nologo
Invoke-Step build installer -c Release -o artifacts '-t:Rebuild' -v q --nologo
Get-Item artifacts\*.msi | ForEach-Object { "$($_.FullName)  $([Math]::Round($_.Length / 1MB)) MB" }
