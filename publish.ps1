<#
.SYNOPSIS
    Builds Lean D2R Extractor as a single native executable (NativeAOT) with CascLib linked in.

.DESCRIPTION
    Produces dist\LeanD2RExtractor.exe and a SHA-256 beside it. The exe needs no .NET runtime, and
    a default LeanD2RExtractor.ini is published beside it, to edit before the first run.

    Needs the Visual Studio C++ build tools (MSVC, Windows SDK, CMake) and the CascLib
    submodule:  git submodule update --init external/CascLib

.EXAMPLE
    .\publish.ps1
    .\publish.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    # Where the exe lands. Defaults to dist\ off the repo root.
    [string] $OutputDirectory,

    # Publish without running the tests first. For a local trial build only; the release workflow
    # never passes this.
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'

$root   = $PSScriptRoot
$csproj = Join-Path $root 'D2RExtractor\D2RExtractor.csproj'
$stage  = Join-Path $root 'build\publish'

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'dist' }

$version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw "No <Version> found in $csproj." }

# The NativeAOT toolchain looks for vswhere on PATH to find the C++ tools. It lives in a fixed
# place but is not on PATH outside a developer prompt, and without it the link step fails with a
# confusing "filename syntax is incorrect".
$installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if (Test-Path $installer) { $env:PATH += ";$installer" }

# CascLib is compiled from source, not committed as a binary.
& (Join-Path $root 'build-casclib.ps1')

# Tests before anything is built for release. The things they cover - which files the store
# holds, which links are ours to touch, where a locale file lands - all fail quietly in the app,
# so shipping past a red suite means shipping a fault nobody will report.
if (-not $SkipTests) {
    Write-Host 'Running tests...'
    dotnet test (Join-Path $root 'D2RExtractor.sln') -c Release -p:Platform=x64 --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed; not publishing.' }
}

Write-Host "Publishing Lean D2R Extractor v$version..."

if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }

dotnet publish $csproj -c Release -p:Platform=x64 -r win-x64 -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

$exe = Join-Path $stage 'LeanD2RExtractor.exe'
if (-not (Test-Path $exe)) { throw "Publish finished but $exe was not produced." }

New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$dest = Join-Path $OutputDirectory 'LeanD2RExtractor.exe'
Copy-Item $exe $dest -Force

# The default settings, shipped beside the exe so there is something to edit before the first run.
Copy-Item (Join-Path $root 'D2RExtractor\LeanD2RExtractor.ini') (Join-Path $OutputDirectory 'LeanD2RExtractor.ini') -Force

# The binary is not code-signed, so a checksum beside it is the one thing that lets a cautious
# person confirm they got the file this build produced.
$hash = (Get-FileHash $dest -Algorithm SHA256).Hash
"$hash  LeanD2RExtractor.exe" | Out-File -FilePath "$dest.sha256" -Encoding ascii

$size = [math]::Round((Get-Item $dest).Length / 1MB, 1)
Write-Host ''
Write-Host "Built $dest ($size MB)"
Write-Host "SHA256: $hash"
