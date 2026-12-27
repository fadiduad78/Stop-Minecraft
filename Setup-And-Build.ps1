$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$requirements = Get-Content (Join-Path $root 'requirements.json') -Raw | ConvertFrom-Json
$tools = Join-Path $root '.tools'
$dotnetRoot = Join-Path $tools 'dotnet'
$installer = Join-Path $tools 'dotnet-install.ps1'
$dotnet = Join-Path $dotnetRoot 'dotnet.exe'

if (-not [Environment]::Is64BitOperatingSystem) {
    throw 'Windows x64 is required.'
}

New-Item -ItemType Directory -Force -Path $tools | Out-Null
if (-not (Test-Path $installer)) {
    Write-Host 'Downloading the official .NET SDK installer...'
    Invoke-WebRequest -Uri $requirements.dotnetInstallScript -OutFile $installer -UseBasicParsing
}

if (-not (Test-Path $dotnet)) {
    Write-Host "Installing .NET SDK $($requirements.dotnetSdk) into .tools\dotnet..."
    & powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $installer `
        -Version $requirements.dotnetSdk -InstallDir $dotnetRoot `
        -Architecture $requirements.architecture -NoPath
    if ($LASTEXITCODE -ne 0) { throw ".NET SDK installation failed with exit code $LASTEXITCODE." }
}

$env:DOTNET_ROOT = $dotnetRoot
$env:PATH = "$dotnetRoot;$env:PATH"

Write-Host 'Restoring and building Minecraft Time Guardian...'
& $dotnet build (Join-Path $root 'MinecraftGuardian.sln') -c Release -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }

Write-Host 'Running tests...'
& $dotnet run --project (Join-Path $root 'tests\Tests.csproj') -c Release --no-build
if ($LASTEXITCODE -ne 0) { throw "Tests failed with exit code $LASTEXITCODE." }

$releaseRoot = Join-Path $root 'release'
$bundle = Join-Path $releaseRoot 'MinecraftTimeGuardian-win-x64'
$zip = Join-Path $releaseRoot 'MinecraftTimeGuardian-win-x64.zip'
if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
if (Test-Path $zip) { Remove-Item $zip -Force }
New-Item -ItemType Directory -Force -Path $bundle | Out-Null

foreach ($project in @('Service', 'Admin', 'Notifications')) {
    Copy-Item (Join-Path $root "src\$project\bin\Release\net48\MinecraftGuardian.$project.exe") $bundle
}
Copy-Item (Join-Path $root 'src\Core\bin\Release\net48\MinecraftGuardian.Core.dll') $bundle
Copy-Item (Join-Path $root 'README.md') $bundle
Copy-Item (Join-Path $root 'Install.cmd') $bundle
Copy-Item (Join-Path $root 'Uninstall.cmd') $bundle
Compress-Archive -Path (Join-Path $bundle '*') -DestinationPath $zip -CompressionLevel Optimal

Write-Host ''
Write-Host 'Build complete.' -ForegroundColor Green
Write-Host "Release ZIP: $zip"
Write-Host 'Extract that ZIP on the target Windows PC and run Install.cmd as administrator.'
