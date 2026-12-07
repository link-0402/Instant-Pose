# Builds Instant Pose's ReShade add-on, runs its native checks and, with -Ship, copies the add-on, its shader and its licences
# into InstantPose/Resources/ReShade, where the plugin ships them and its setup installs them from.
param(
    [switch]$ValidateShader,
    [switch]$Ship
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$source = Join-Path $repo 'ReShadeAddon'
$build = Join-Path $source 'build'
$cmakeCommand = Get-Command cmake -ErrorAction SilentlyContinue
$cmake = if ($cmakeCommand) { $cmakeCommand.Source } else { Join-Path $source 'vendor/cmake-3.31.8-windows-x86_64/bin/cmake.exe' }
if (!(Test-Path -LiteralPath $cmake)) { throw 'Install CMake 3.24 or newer and add it to PATH.' }
if (!(Get-Command cl -ErrorAction SilentlyContinue)) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $installation = if (Test-Path $vswhere) { & $vswhere -latest -products '*' -property installationPath }
    $devcmd = if ($installation) { Join-Path $installation 'Common7/Tools/VsDevCmd.bat' }
    if ($devcmd -and (Test-Path $devcmd)) {
        & $env:ComSpec /d /c "`"$devcmd`" -arch=x64 >nul && set" | ForEach-Object {
            if ($_ -match '^([^=]+)=(.*)$') { [Environment]::SetEnvironmentVariable($matches[1], $matches[2], 'Process') }
        }
    } else {
        # A portable compiler/SDK setup is useful on machines with an incomplete VS registration.
        $tools = Get-ChildItem "${env:ProgramFiles(x86)}/Microsoft Visual Studio/*/*/VC/Tools/MSVC/*" -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending | Select-Object -First 1
        if (!$tools) { throw 'Run from an x64 Visual Studio developer shell with the C++ workload installed.' }
        $env:PATH = "$($tools.FullName)/bin/Hostx64/x64;" + $env:PATH
        $env:INCLUDE = "$($tools.FullName)/include;" + $env:INCLUDE
        $env:LIB = "$($tools.FullName)/lib/x64;" + $env:LIB
    }
}
$portableSdk = Join-Path $source 'vendor/microsoft.windows.sdk.cpp/c'
if (Test-Path $portableSdk) {
    $headers = Join-Path $portableSdk 'Include/10.0.28000.0'
    $libraries = Join-Path $source 'vendor/microsoft.windows.sdk.cpp.x64/c'
    $env:INCLUDE = "$headers/ucrt;$headers/shared;$headers/um;$headers/winrt;" + $env:INCLUDE
    $env:LIB = "$libraries/um/x64;$libraries/ucrt/x64;" + $env:LIB
    $env:PATH = "$portableSdk/bin/10.0.28000.0/x64;" + $env:PATH
}
$options = @('-S', $source, '-B', $build, '-G', 'NMake Makefiles', '-DCMAKE_BUILD_TYPE=Release', '-DBUILD_TESTING=ON')
if ($ValidateShader) {
    $upstream = Join-Path $source 'vendor/reshade-6.8.0'
    $archive = Join-Path $source 'vendor/reshade-6.8.0.zip'
    $hash = '936D3E9CC0506F16E635266299F43A6B9DB49023AF1573FAE572195506E5B764'
    New-Item -ItemType Directory -Force (Split-Path $archive) | Out-Null
    if (!(Test-Path $archive)) { Invoke-WebRequest 'https://github.com/crosire/reshade/archive/refs/tags/v6.8.0.zip' -OutFile $archive }
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $hash) { throw 'ReShade source checksum mismatch.' }
    if (!(Test-Path $upstream)) { Expand-Archive -LiteralPath $archive -DestinationPath (Split-Path $archive) }
    $options += "-DRESHADE_SOURCE=$upstream"
} else { $options += '-DRESHADE_SOURCE=' }
& $cmake @options
if ($LASTEXITCODE) { throw 'Companion configure failed.' }
& $cmake --build $build
if ($LASTEXITCODE) { throw 'Companion build failed.' }
& (Join-Path (Split-Path $cmake) 'ctest.exe') --test-dir $build --output-on-failure
if ($LASTEXITCODE) { throw 'Companion checks failed.' }
if ($Ship) {
    $shipped = Join-Path $repo 'InstantPose/Resources/ReShade'
    New-Item -ItemType Directory -Force $shipped | Out-Null
    Copy-Item -LiteralPath (Join-Path $build 'InstantPoseReShade.addon64') -Destination $shipped -Force
    Copy-Item -LiteralPath (Join-Path $source 'shaders/InstantPose.addonfx') -Destination $shipped -Force
    Copy-Item -LiteralPath (Join-Path $source 'third_party/reshade/LICENSE.md') -Destination (Join-Path $shipped 'ReShade-LICENSE.md') -Force
    Copy-Item -LiteralPath (Join-Path $source 'third_party/imgui/LICENSE.txt') -Destination (Join-Path $shipped 'ImGui-LICENSE.txt') -Force
}
