param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputDir = "",
    [switch]$Zip,
    [string]$ZipPath = ""
)

$ErrorActionPreference = "Stop"
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $root "release\Z8Wall"
}
if ([string]::IsNullOrWhiteSpace($ZipPath)) {
    $ZipPath = Join-Path $root "release\Z8Wall-1.0.0-win-x64.zip"
}

Write-Host "Publishing Z8Wall ($Configuration / $Runtime) -> $OutputDir"
if (Test-Path -LiteralPath $OutputDir) {
    Remove-Item -LiteralPath $OutputDir -Recurse -Force
}

& dotnet publish (Join-Path $root "Z8Wall.csproj") `
    -c $Configuration `
    -r $Runtime `
    --self-contained false `
    -p:PublishReadyToRun=false `
    -p:DebugType=none `
    -o $OutputDir `
    --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

# Ship the user documentation next to the portable executable.
Copy-Item -LiteralPath (Join-Path $root "README.md") -Destination (Join-Path $OutputDir "README.md") -Force
$docsDir = Join-Path $OutputDir "docs"
New-Item -ItemType Directory -Path $docsDir -Force | Out-Null
if (Test-Path -LiteralPath (Join-Path $root "docs\UserGuide.md")) {
    Copy-Item -LiteralPath (Join-Path $root "docs\UserGuide.md") -Destination (Join-Path $docsDir "UserGuide.md") -Force
}

$exe = Join-Path $OutputDir "Z8Wall.exe"
if (-not (Test-Path -LiteralPath $exe)) {
    throw "Published executable was not created: $exe"
}

$total = (Get-ChildItem -LiteralPath $OutputDir -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Published {0} ({1:N1} MB)" -f $OutputDir, ($total / 1MB))

if ($Zip) {
    $releaseDir = Split-Path -Parent $ZipPath
    New-Item -ItemType Directory -Path $releaseDir -Force | Out-Null
    if (Test-Path -LiteralPath $ZipPath) {
        Remove-Item -LiteralPath $ZipPath -Force
    }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $OutputDir,
        $ZipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)

    $zipInfo = Get-Item -LiteralPath $ZipPath
    Write-Host ("Created {0} ({1:N1} MB)" -f $zipInfo.FullName, ($zipInfo.Length / 1MB))
}
