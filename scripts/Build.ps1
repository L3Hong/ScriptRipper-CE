[CmdletBinding()]
param(
    [switch]$SkipNative
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$native = Join-Path $root 'build/native'
New-Item -ItemType Directory -Force -Path $native | Out-Null

if (-not $SkipNative) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -prerelease -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (-not $vs) {
        throw 'Visual Studio C++ x64 build tools are required.'
    }

    Import-Module (Join-Path $vs 'Common7/Tools/Microsoft.VisualStudio.DevShell.dll')
    Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64'

    $src = Join-Path $root 'native/extractor'
    Push-Location $native
    try {
        & cl.exe /nologo /O2 /W3 /TC /DMINIZ_NO_ARCHIVE_APIS /DMINIZ_NO_ZLIB_APIS /c "$src/third_party/miniz/miniz_tinfl.c" /Fo:inflate.obj
        if ($LASTEXITCODE) { throw 'DEFLATE build failed.' }

        $common = @("$src/Core.cpp", "$src/Crypto.cpp", "$src/Bytecode.cpp", 'inflate.obj')
        & cl.exe /nologo /std:c++20 /EHsc /O2 /W4 /WX "$src/main.cpp" @common /Fe:ScriptRipper.Extractor.exe /link bcrypt.lib version.lib
        if ($LASTEXITCODE) { throw 'Native extractor build failed.' }

        & cl.exe /nologo /std:c++20 /EHsc /O2 /W4 /WX "$src/tests.cpp" @common /Fe:extractor_tests.exe /link bcrypt.lib
        if ($LASTEXITCODE) { throw 'Native tests build failed.' }

        & ./extractor_tests.exe
        if ($LASTEXITCODE) { throw 'Native tests failed.' }
    }
    finally {
        Pop-Location
    }
}

Push-Location $root
try {
    & dotnet build src/ScriptRipper.App -c Release --nologo
    if ($LASTEXITCODE) { throw 'App build failed.' }

    & dotnet run --project tests/ScriptRipper.Tests -c Release
    if ($LASTEXITCODE) { throw 'Managed tests failed.' }

    & dotnet publish src/ScriptRipper.App -c Release --no-restore --self-contained false -o build/app --nologo
    if ($LASTEXITCODE) { throw 'Publish failed.' }
}
finally {
    Pop-Location
}

Copy-Item -LiteralPath "$root/LICENSE", "$root/THIRD-PARTY.md" -Destination "$root/build/app"
Copy-Item -LiteralPath "$root/native/extractor/third_party/miniz/LICENSE" -Destination "$root/build/app/LICENSE-miniz.txt"

Write-Output "Ready: $root/build/app/ScriptRipper-CE.exe"
