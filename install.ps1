$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host "  JK glTF 2.0 Importer - Auto Installer (3ds Max 2022+)" -ForegroundColor Cyan
Write-Host "=====================================================" -ForegroundColor Cyan
Write-Host ""

# 1. Detect installed 3ds Max versions (2022+)
$detectedMax = @{}

# Check environment variables ADSK_3DSMAX_x64_20XX
Get-ChildItem Env:ADSK_3DSMAX_x64_* -ErrorAction SilentlyContinue | ForEach-Object {
    if ($_.Name -match 'ADSK_3DSMAX_x64_(\d{4})') {
        $ver = [int]$Matches[1]
        if ($ver -ge 2022 -and (Test-Path $_.Value)) {
            $detectedMax[$ver] = $_.Value.TrimEnd('\')
        }
    }
}

# Check Registry HKLM:\SOFTWARE\Autodesk\3dsMax
$regBase = "HKLM:\SOFTWARE\Autodesk\3dsMax"
if (Test-Path $regBase) {
    Get-ChildItem $regBase -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
        $inst = $_.GetValue("Installdir")
        if ($inst -and (Test-Path $inst)) {
            if ($inst -match '20(2[2-9]|3[0-9])') {
                $ver = [int]("20" + $Matches[1])
                if (-not $detectedMax.ContainsKey($ver)) {
                    $detectedMax[$ver] = $inst.TrimEnd('\')
                }
            }
        }
    }
}

# Check common installation folders
foreach ($ver in 2022..2027) {
    if (-not $detectedMax.ContainsKey($ver)) {
        $candidates = @(
            "C:\Program Files\Autodesk\3ds Max $ver",
            "D:\Program Files\Autodesk\3ds Max $ver",
            "D:\3ds Max $ver"
        )
        foreach ($c in $candidates) {
            if (Test-Path (Join-Path $c "3dsmax.exe")) {
                $detectedMax[$ver] = $c
                break
            }
        }
    }
}

if ($detectedMax.Count -eq 0) {
    Write-Host "WARNING: No 3ds Max (2022+) installation was auto-detected." -ForegroundColor Yellow
    Write-Host "Installing universal ApplicationPlugins package for 3ds Max 2022-2024..." -ForegroundColor Yellow
    $minVer = 2022
    $maxVer = 2024
} else {
    Write-Host "Detected 3ds Max installations:" -ForegroundColor Green
    $detectedMax.Keys | Sort-Object | ForEach-Object {
        Write-Host ("  - 3ds Max {0}: {1}" -f $_, $detectedMax[$_]) -ForegroundColor White
    }
    $minVer = ($detectedMax.Keys | Measure-Object -Minimum).Minimum
    $maxVer = [Math]::Max(2024, ($detectedMax.Keys | Measure-Object -Maximum).Maximum)
}
Write-Host ""

# 2. Check if 3dsmax.exe is currently running
$runningMax = Get-Process -Name "3dsmax" -ErrorAction SilentlyContinue
if ($runningMax) {
    Write-Host "WARNING: 3ds Max is currently running! Please close 3ds Max if file replacement fails." -ForegroundColor Yellow
}

# 3. Build DLL if MSBuild is available (or use pre-built DLL)
$DllSource = Join-Path $Root "bin\Release\net48\JK_glTF_Importer.dll"
$csproj = Join-Path $Root "JK_glTF_Importer.csproj"

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$msbuild = $null
if (Test-Path $vswhere) {
    $vsPath = & $vswhere -latest -requires Microsoft.Component.MSBuild -property installationPath
    if ($vsPath) {
        $candidate = Join-Path $vsPath "MSBuild\Current\Bin\MSBuild.exe"
        if (Test-Path $candidate) { $msbuild = $candidate }
    }
}

if ($msbuild -and (Test-Path $csproj)) {
    Write-Host "Building JK_glTF_Importer..." -ForegroundColor Cyan
    # Use any detected Autodesk.Max.dll (prefer 2022 for widest compatibility)
    $refMaxDir = $null
    foreach ($v in ($detectedMax.Keys | Sort-Object)) {
        $d = $detectedMax[$v]
        if (Test-Path (Join-Path $d "Autodesk.Max.dll")) {
            $refMaxDir = $d
            break
        }
    }
    if ($refMaxDir) {
        & $msbuild $csproj /p:Configuration=Release /p:Max2022Dir="$refMaxDir" /v:minimal
    } else {
        & $msbuild $csproj /p:Configuration=Release /v:minimal
    }
    if ($LASTEXITCODE -ne 0) {
        throw "Build failed!"
    }
} elseif (-not (Test-Path $DllSource)) {
    throw "Pre-built DLL not found at $DllSource and MSBuild.exe is not installed."
}

if (-not (Test-Path $DllSource)) {
    throw "Built DLL not found at $DllSource"
}

# 4. Choose install location (ProgramData if writable, else AppData)
$TargetBase = "C:\ProgramData\Autodesk\ApplicationPlugins\JK_glTF_Importer"
try {
    New-Item -ItemType Directory -Path $TargetBase -Force | Out-Null
    $testFile = Join-Path $TargetBase ".write_test"
    [IO.File]::WriteAllText($testFile, "ok")
    Remove-Item $testFile -Force
} catch {
    Write-Host "No write access to ProgramData, installing for current user in AppData..." -ForegroundColor Yellow
    $TargetBase = Join-Path $env:APPDATA "Autodesk\ApplicationPlugins\JK_glTF_Importer"
}

$BinDir = Join-Path $TargetBase "Contents\bin\net48"
$ScriptsDir = Join-Path $TargetBase "Contents\scripts"

New-Item -ItemType Directory -Path $BinDir -Force | Out-Null
New-Item -ItemType Directory -Path $ScriptsDir -Force | Out-Null

# 5. Write PackageContents.xml tailored to detected versions
$pkgXml = @"
<?xml version="1.0" encoding="utf-8"?>
<ApplicationPackage
  SchemaVersion="1.0"
  AutodeskProduct="3ds Max"
  ProductType="Application"
  Name="JK glTF 2.0 Importer"
  Description="Full-featured glTF 2.0 (GLB/GLTF) Scene Importer for 3ds Max 2022+"
  AppVersion="1.0.0"
  FriendlyVersion="1.0.0"
  Author="JK Tools"
  ProductCode="{B8A2E914-7D4C-4F1A-9E3B-6C5A1D8F2022}"
  UpgradeCode="{C9F3D025-8E5D-4A2B-AF4C-7D6B2E9A2022}">
  <RuntimeRequirements OS="Win64" Platform="3ds Max" SeriesMin="$minVer" SeriesMax="$maxVer" />
  <CompanyDetails Name="JK Tools" />
  <Components Description="post-start-up scripts parts">
    <RuntimeRequirements OS="Win64" Platform="3ds Max" SeriesMin="$minVer" SeriesMax="$maxVer" />
    <ComponentEntry ModuleName="./Contents/scripts/JK_glTF_Importer_Startup.ms" />
  </Components>
</ApplicationPackage>
"@

[IO.File]::WriteAllText((Join-Path $TargetBase "PackageContents.xml"), $pkgXml, [System.Text.UTF8Encoding]::new($false))
Copy-Item $DllSource (Join-Path $BinDir "JK_glTF_Importer.dll") -Force
Copy-Item (Join-Path $Root "Contents\scripts\JK_glTF_Importer_Startup.ms") (Join-Path $ScriptsDir "JK_glTF_Importer_Startup.ms") -Force

Write-Host ""
Write-Host "SUCCESS! Installed JK glTF 2.0 Importer to:" -ForegroundColor Green
Write-Host "  $TargetBase" -ForegroundColor White
Write-Host "  Supported 3ds Max versions: $minVer - $maxVer" -ForegroundColor Green
Write-Host ""
Write-Host "Start 3ds Max and open: File -> Import -> glTF 2.0 (GLB/GLTF)..." -ForegroundColor Cyan
