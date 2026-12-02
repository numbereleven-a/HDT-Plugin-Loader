param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot

try {
    Write-Host "=== 1. Clean and build Release ==="
    dotnet build src\HdtPluginLoader\HdtPluginLoader.csproj -c Release /p:VersionPrefix=$Version
    if ($LASTEXITCODE -ne 0) { throw "Release build failed." }

    Write-Host "=== 2. Run automated tests ==="
    dotnet test tests\HdtPluginLoader.Tests\HdtPluginLoader.Tests.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

    Write-Host "=== 3. Stage portable release ==="
    $binDir = Join-Path $repoRoot "src\HdtPluginLoader\bin\Release\net472"
    $artifactVersionDir = Join-Path $repoRoot "artifacts\$Version"
    $stageDir = Join-Path $artifactVersionDir "HDT-Plugin-Loader-$Version-win-x64"
    $zipPath = Join-Path $artifactVersionDir "HDT-Plugin-Loader-$Version-win-x64.zip"

    if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

    $requiredFiles = @(
        "HDT-Plugin-Loader.exe",
        "HDT-Plugin-Loader.exe.config",
        "HdtPluginBootstrap.dll",
        "HdtPluginHost.dll",
        "HdtPluginApiShim.dll",
        "0Harmony.dll",
        "Mono.Cecil.dll"
    )

    foreach ($file in $requiredFiles) {
        $src = Join-Path $binDir $file
        if (-not (Test-Path $src)) { throw "Required output file missing: $src" }
        Copy-Item $src (Join-Path $stageDir $file)
    }

    Write-Host "=== 4. Verify release contents & binary hygiene ==="
    $stagedFiles = Get-ChildItem $stageDir
    foreach ($f in $stagedFiles) {
        if ($f.Name -ieq "HearthstoneDeckTracker.dll") {
            throw "Stub HearthstoneDeckTracker.dll must never be included in release!"
        }
        if ($f.Extension -ieq ".pdb") {
            throw "PDB files must not be included in release: $($f.Name)"
        }
    }

    # Verify our own binaries contain no local workspace/user paths
    $ownBinaries = @("HDT-Plugin-Loader.exe", "HdtPluginBootstrap.dll", "HdtPluginHost.dll", "HdtPluginApiShim.dll")
    $localPathRegex = [regex]'[A-Za-z]:\\(Users|Temp)\\'
    foreach ($binName in $ownBinaries) {
        $bytes = [System.IO.File]::ReadAllBytes((Join-Path $stageDir $binName))
        $ascii = [System.Text.Encoding]::ASCII.GetString($bytes)
        $utf16 = [System.Text.Encoding]::Unicode.GetString($bytes)
        if ($localPathRegex.IsMatch($ascii) -or $localPathRegex.IsMatch($utf16)) {
            throw "Local path leak detected in $binName!"
        }
    }

    Compress-Archive -Path "$stageDir\*" -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host "=== Release ready: $zipPath ==="
    Get-ChildItem $stageDir | Select-Object Name, Length | Format-Table -AutoSize
    Get-Item $zipPath | Select-Object Name, Length | Format-Table -AutoSize
}
finally {
    Pop-Location
}
