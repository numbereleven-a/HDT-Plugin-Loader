param(
    [ValidatePattern('^\d+\.\d+(\.\d+)?$')]
    [string]$Version = "1.3.1",
    [ValidatePattern('^([a-zA-Z0-9_-][a-zA-Z0-9_.-]*)?$')]
    [string]$OutputSubDir = "",
    [string]$DependencyArchive = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($DependencyArchive) { $DependencyArchive = (Resolve-Path -LiteralPath $DependencyArchive).Path }

function Copy-ReleaseDependencies([string]$Archive, [string]$Stage) {
    # NuGet ships these versions with absolute CodeView paths. Use the reviewed,
    # path-free copies from the project release without modifying signed assemblies.
    $sha256 = '293370a01f92d3e3329b6eaa249c6fcc5ededf539cac9806aea328d39643ba79'
    if (!$Archive) {
        $name = 'HDT-Plugin-Loader-1.1.1-win-x64.zip'
        $cache = Join-Path $repoRoot 'obj\release-dependencies'
        New-Item -ItemType Directory -Path $cache -Force | Out-Null
        $Archive = Join-Path $cache $name
        if (!(Test-Path -LiteralPath $Archive)) {
            $url = "https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/download/v1.1.1/$name"
            $temp = "$Archive.$([Guid]::NewGuid()).download"
            try {
                Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp
                if ((Get-FileHash -LiteralPath $temp).Hash -ne $sha256) { throw "Dependency download hash mismatch." }
                Move-Item -LiteralPath $temp -Destination $Archive
            }
            finally {
                if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
            }
        }
    }

    if ((Get-FileHash -LiteralPath $Archive).Hash -ne $sha256) { throw "Dependency archive hash mismatch." }
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        foreach ($name in '0Harmony.dll', 'Mono.Cecil.dll') {
            $output = Join-Path $Stage $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($name), $output, $true)
        }
    }
    finally { $zip.Dispose() }
}

function Assert-ReleaseFile([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    if (!$bytes.Length) { throw "Empty release file: $(Split-Path -Leaf $Path)" }
    # Managed string data may start on either byte alignment.
    $pattern = [regex]'(?i)[a-z]:[\\/](?![\\/])(?:[^\\/:*?"<>|\x00-\x1f]+[\\/]|[\w .-]+\.pdb)|\\\\[^\\/\s\x00]+\\[^\s\x00]+\.pdb|/(?:Users|home|tmp)/[^/\x00]+/'
    if ($pattern.IsMatch([Text.Encoding]::UTF8.GetString($bytes)) -or
        $pattern.IsMatch([Text.Encoding]::Unicode.GetString($bytes)) -or
        $pattern.IsMatch([Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1))) {
        throw "Absolute path detected in $(Split-Path -Leaf $Path)."
    }
}

Push-Location $repoRoot

try {
    Write-Host "=== 1. Prepare dependencies and build in Release (v$Version) ==="
    $binDir = Join-Path $repoRoot "src\HdtPluginLoader\bin\Release\net472"
    $artifactFolder = if ([string]::IsNullOrWhiteSpace($OutputSubDir)) { $Version } else { $OutputSubDir }
    $artifactVersionDir = Join-Path $repoRoot "artifacts\$artifactFolder"
    $stageDir = Join-Path $artifactVersionDir "HDT-Plugin-Loader-$Version-win-x64"
    $zipPath = Join-Path $artifactVersionDir "HDT-Plugin-Loader-$Version-win-x64.zip"

    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
    Copy-ReleaseDependencies $DependencyArchive $stageDir
    dotnet build HDT-Plugin-Loader.sln -c Release /p:VersionPrefix=$Version "/p:ReleaseDependencyDir=$stageDir"
    if ($LASTEXITCODE -ne 0) { throw "Release build failed." }

    Write-Host "=== 2. Stage portable release ==="
    $projectFiles = @(
        "HDT-Plugin-Loader.exe",
        "HDT-Plugin-Loader.exe.config",
        "HdtPluginBootstrap.dll",
        "HdtPluginHost.dll",
        "HdtPluginApiShim.dll"
    )
    $requiredFiles = $projectFiles + @("0Harmony.dll", "Mono.Cecil.dll")

    foreach ($file in $projectFiles) {
        $src = Join-Path $binDir $file
        if (-not (Test-Path $src)) { throw "Required output file missing: $src" }
        Copy-Item $src (Join-Path $stageDir $file)
    }

    foreach ($name in '0Harmony.dll', 'Mono.Cecil.dll') {
        $reference = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $binDir $name))
        if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $stageDir $name)).FullName -ne $reference.FullName) {
            throw "Update the reviewed dependency for $name to match the build."
        }
    }

    Write-Host "=== 3. Verify release contents, version consistency & binary hygiene ==="
    $stagedFiles = Get-ChildItem -LiteralPath $stageDir -Force
    if (Compare-Object $requiredFiles $stagedFiles.Name -CaseSensitive) {
        throw "Unexpected or missing files in the release directory."
    }
    $releaseHashes = @{}
    foreach ($file in $stagedFiles) {
        Assert-ReleaseFile $file.FullName
        $releaseHashes[$file.Name] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }

    $ownBinaries = @("HDT-Plugin-Loader.exe", "HdtPluginBootstrap.dll", "HdtPluginHost.dll", "HdtPluginApiShim.dll")
    $expectedVer = [Version]::new(([Version]$Version).Major, ([Version]$Version).Minor, [Math]::Max(0, ([Version]$Version).Build), 0)
    foreach ($binName in $ownBinaries) {
        $binPath = Join-Path $stageDir $binName
        $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($binPath)
        $asmVer = [System.Reflection.AssemblyName]::GetAssemblyName($binPath).Version
        if ($vi.ProductVersion -ne $Version) {
            throw "ProductVersion mismatch in ${binName}: expected '$Version', actual '$($vi.ProductVersion)'."
        }
        if ($vi.FileVersion -ne $expectedVer.ToString()) {
            throw "FileVersion mismatch in ${binName}: expected '$expectedVer', actual '$($vi.FileVersion)'."
        }
        if ($asmVer -ne $expectedVer) {
            throw "AssemblyVersion mismatch in ${binName}: expected '$expectedVer', actual '$asmVer'."
        }
    }
    Write-Host "Version verified across all 4 own binaries: ProductVersion=$Version, FileVersion=$expectedVer, AssemblyVersion=$expectedVer"

    Write-Host "=== 4. Test with the staged release binaries ==="
    $testBin = Join-Path $repoRoot 'tests\HdtPluginLoader.Tests\bin\Release\net472'
    foreach ($file in $stagedFiles) {
        Copy-Item -LiteralPath $file.FullName -Destination $testBin -Force
    }
    dotnet test tests\HdtPluginLoader.Tests\HdtPluginLoader.Tests.csproj -c Release --no-build -- RunConfiguration.TreatNoTestsAsError=true
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

    Write-Host "=== 5. Verify archived files against the staged release ==="
    $candidate = Join-Path $artifactVersionDir "$([Guid]::NewGuid()).zip"
    try {
        Compress-Archive -LiteralPath $stagedFiles.FullName -DestinationPath $candidate -CompressionLevel Optimal
        $zip = [IO.Compression.ZipFile]::OpenRead($candidate)
        try {
            if (Compare-Object $requiredFiles $zip.Entries.FullName -CaseSensitive) { throw "Unexpected ZIP contents." }
            foreach ($entry in $zip.Entries) {
                $stream = $entry.Open()
                try { $hash = (Get-FileHash -InputStream $stream).Hash }
                finally { $stream.Dispose() }
                if ($hash -ne $releaseHashes[$entry.Name]) {
                    throw "Archive verification failed for $($entry.Name)."
                }
            }
        }
        finally { $zip.Dispose() }
        Move-Item -LiteralPath $candidate -Destination $zipPath -Force
    }
    finally {
        if (Test-Path -LiteralPath $candidate) { Remove-Item -LiteralPath $candidate }
    }
    Write-Host "=== Release ready: $zipPath ==="
    Get-ChildItem $stageDir | Select-Object Name, Length | Format-Table -AutoSize
    Get-Item $zipPath | Select-Object Name, Length | Format-Table -AutoSize
}
finally {
    Pop-Location
}
