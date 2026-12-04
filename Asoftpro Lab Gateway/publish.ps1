param([switch]$IncludePostgres)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$destination = Join-Path $projectRoot 'dist\win-x64'
dotnet publish (Join-Path $projectRoot 'Asoftpro.LabGateway.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o $destination
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination (Join-Path $destination 'README.md') -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'START_HERE.txt') -Destination (Join-Path $destination 'START_HERE.txt') -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'VALIDATION.md') -Destination (Join-Path $destination 'VALIDATION.md') -Force
if ($IncludePostgres) {
    $prerequisites = Join-Path $destination 'prerequisites'
    New-Item -ItemType Directory -Force -Path $prerequisites | Out-Null
    $installer = Join-Path $prerequisites 'postgresql-17.12-2-windows-x64.exe'
    if (-not (Test-Path -LiteralPath $installer)) {
        Invoke-WebRequest -UseBasicParsing -Uri 'https://get.enterprisedb.com/postgresql/postgresql-17.12-2-windows-x64.exe' -OutFile $installer
    }
    $expected = 'b783e094354ddabacad02b4dc9eb89ca7ef901a05c53e430ebef8ac8324a96e9'
    if ((Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) { throw 'PostgreSQL installer checksum mismatch.' }
}
Write-Output "Ready: $destination"
