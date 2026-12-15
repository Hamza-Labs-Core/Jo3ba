#!/usr/bin/env pwsh
# Build Jo3ba for Windows x64 (Self-Contained)

param(
    [string]$Version = "0.1.0-alpha",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Jo3ba Build Script" -ForegroundColor Cyan
Write-Host "  Version: $Version" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""

$project = "src/MakeItOffline/MakeItOffline.Avalonia.csproj"
$outputDir = "publish/win-x64"
$archiveName = "Make-It-Offline-$Version-win-x64.zip"

# Clean previous build
Write-Host "[1/4] Cleaning previous build..." -ForegroundColor Yellow
if (Test-Path $outputDir) {
    Remove-Item -Recurse -Force $outputDir
    Write-Host "  Cleaned: $outputDir" -ForegroundColor Gray
}

# Build/Publish
Write-Host ""
Write-Host "[2/4] Publishing Windows x64 (Self-Contained)..." -ForegroundColor Yellow
Write-Host "  This may take a few minutes..." -ForegroundColor Gray

dotnet publish $project `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:PublishTrimmed=false `
    -o $outputDir

if ($LASTEXITCODE -ne 0) {
    Write-Host ""
    Write-Host "Build failed!" -ForegroundColor Red
    exit 1
}

Write-Host "  Published to: $outputDir" -ForegroundColor Green

# Verify tools folder was copied
Write-Host ""
Write-Host "[3/4] Verifying deployment package..." -ForegroundColor Yellow

$requiredFiles = @(
    "$outputDir/MakeItOffline.Avalonia.exe",
    "$outputDir/tools/convert_tartube_db.py"
)

$allGood = $true
foreach ($file in $requiredFiles) {
    if (Test-Path $file) {
        Write-Host "  ✓ Found: $file" -ForegroundColor Green
    } else {
        Write-Host "  ✗ Missing: $file" -ForegroundColor Red
        $allGood = $false
    }
}

if (-not $allGood) {
    Write-Host ""
    Write-Host "Deployment verification failed! Required files are missing." -ForegroundColor Red
    exit 1
}

# Create ZIP archive
Write-Host ""
Write-Host "[4/4] Creating distribution archive..." -ForegroundColor Yellow

if (Test-Path $archiveName) {
    Remove-Item -Force $archiveName
}

Compress-Archive -Path "$outputDir/*" -DestinationPath $archiveName -CompressionLevel Optimal
Write-Host "  Created: $archiveName" -ForegroundColor Green

# Get file size
$archiveSize = (Get-Item $archiveName).Length / 1MB
Write-Host "  Size: $([math]::Round($archiveSize, 2)) MB" -ForegroundColor Gray

# Summary
Write-Host ""
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  Build Complete!" -ForegroundColor Green
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "Distribution package:" -ForegroundColor White
Write-Host "  $archiveName" -ForegroundColor Cyan
Write-Host ""
Write-Host "Deployment directory:" -ForegroundColor White
Write-Host "  $outputDir" -ForegroundColor Cyan
Write-Host ""
Write-Host "Next steps:" -ForegroundColor White
Write-Host "  1. Test the deployment on a clean Windows machine" -ForegroundColor Gray
Write-Host "  2. Verify Tartube import finds convert_tartube_db.py" -ForegroundColor Gray
Write-Host "  3. Create GitHub release and upload $archiveName" -ForegroundColor Gray
Write-Host ""
