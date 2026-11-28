<#
.SYNOPSIS
    Builds CascLib from the external\CascLib submodule.

.DESCRIPTION
    Always builds the static library, build\casclib\Release\casc.lib, which the app links into
    its exe. With -Dll it also builds build\casclib-dll\Release\CascLib.dll, which only the
    CascDiagnostic tool uses.

    Needs the Visual Studio C++ build tools (MSVC, Windows SDK and CMake); the Build Tools
    edition is enough.

    git submodule update --init external/CascLib      # first time only
    .\build-casclib.ps1
    .\build-casclib.ps1 -Dll
#>
[CmdletBinding()]
param(
    # Also build CascLib.dll, for CascDiagnostic.
    [switch] $Dll,

    # Rebuild even if the outputs exist.
    [switch] $Force
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$src  = Join-Path $root 'external\CascLib'

if (-not (Test-Path (Join-Path $src 'CMakeLists.txt'))) {
    throw "external\CascLib is empty. Run: git submodule update --init external/CascLib"
}

# CMake is on PATH in a developer prompt, but not otherwise; the Visual Studio copy is found
# through vswhere so this works from any shell.
$cmake = (Get-Command cmake -ErrorAction SilentlyContinue).Source
if (-not $cmake) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $vs = & $vswhere -latest -products * -property installationPath
        $candidate = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'
        if (Test-Path $candidate) { $cmake = $candidate }
    }
}
if (-not $cmake) { throw 'CMake not found. Install the Visual Studio C++ build tools (with CMake).' }

# CMake writes warnings to stderr, which Windows PowerShell 5.1 would turn into a terminating error
# under 'Stop'. Exit codes are checked explicitly instead.
$ErrorActionPreference = 'Continue'

# Pick the generator for the Visual Studio that is actually installed, rather than naming one: the
# CI runner images move to a newer Visual Studio over time. If it can't be told, CMake's default
# generator on Windows is the newest Visual Studio it can find.
$generator = @()
$vswhereExe = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path $vswhereExe) {
    $vsVersion = & $vswhereExe -latest -products * -property installationVersion
    switch -Regex ($vsVersion) {
        '^17\.' { $generator = @('-G', 'Visual Studio 17 2022') }
        '^18\.' { $generator = @('-G', 'Visual Studio 18 2026') }
    }
}

function Build-CascLib {
    param([string] $OutDir, [string] $Product, [string] $Target, [string[]] $Options)

    if ((Test-Path $Product) -and -not $Force) {
        Write-Host "Already built: $Product (pass -Force to rebuild)"
        return
    }

    # ANSI (the P/Invoke declarations are CharSet.Ansi), x64.
    # CMAKE_POLICY_VERSION_MINIMUM: CascLib declares an ancient cmake_minimum_required, which
    # CMake 4 (on the CI runners) refuses. Older CMake ignores the variable.
    # The value is quoted: unquoted, PowerShell splits "=3.5" at the dot and CMake sees "3" and ".5".
    & $cmake -S $src -B $OutDir @generator -A x64 '-DCMAKE_POLICY_VERSION_MINIMUM=3.5' @Options
    if ($LASTEXITCODE -ne 0) { throw 'CMake configure failed.' }

    & $cmake --build $OutDir --config Release --target $Target
    if ($LASTEXITCODE -ne 0) { throw 'CascLib build failed.' }

    if (-not (Test-Path $Product)) { throw "Build finished but $Product was not produced." }
    Write-Host "Built $Product"
}

# The app's copy: static, with the static C runtime (/MT), which is what NativeAOT links against.
# A /MD library would pull in a second runtime.
Build-CascLib `
    -OutDir  (Join-Path $root 'build\casclib') `
    -Product (Join-Path $root 'build\casclib\Release\casc.lib') `
    -Target  casc_static `
    -Options @('-DCASC_BUILD_SHARED_LIB=OFF', '-DCASC_BUILD_STATIC_LIB=ON',
               '-DCMAKE_POLICY_DEFAULT_CMP0091=NEW', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded')

if ($Dll) {
    # CascDiagnostic is a normal .NET program, so it wants a normal DLL.
    Build-CascLib `
        -OutDir  (Join-Path $root 'build\casclib-dll') `
        -Product (Join-Path $root 'build\casclib-dll\Release\CascLib.dll') `
        -Target  casc `
        -Options @('-DCASC_BUILD_SHARED_LIB=ON', '-DCASC_BUILD_STATIC_LIB=OFF')
}
