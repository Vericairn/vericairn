# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

$ErrorActionPreference = 'Stop'
if ($env:VERICAIRN_CI_TEST_TIMEOUT_SECONDS) {
    $env:VERICAIRN_CI_TEST_STARTED_MS = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds().ToString()
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ($LASTEXITCODE -ne 0 -or !$installation) { throw 'The hosted Visual C++ toolchain is missing.' }

$devShell = Join-Path $installation 'Common7/Tools/Launch-VsDevShell.ps1'
& $devShell -Arch amd64 -HostArch amd64 -SkipAutomaticLocation *> $null
$compiler = Join-Path $env:VCToolsInstallDir 'bin/Hostx64/x64/cl.exe'
if (!(Test-Path -LiteralPath $compiler -PathType Leaf)) { throw 'The hosted Visual C++ compiler is missing.' }

$env:VERICAIRN_TEST_NATIVE_C_COMPILER = $compiler
python .github/workflows/run-tests-windows.py @args
exit $LASTEXITCODE
