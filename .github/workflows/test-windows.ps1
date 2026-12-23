# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

$started = [Diagnostics.Stopwatch]::GetTimestamp()
$ErrorActionPreference = 'Stop'
# The release workflow uses this launcher without CI reports and keeps its original share entry point.
if ('--reports' -notin $args) {
    & "$PSScriptRoot/run-windows-share.ps1" @args
    exit $LASTEXITCODE
}
$env:VERICAIRN_CI_TEST_STARTED_TICKS = $started.ToString([Globalization.CultureInfo]::InvariantCulture)
python .github/workflows/run-tests-windows.py @args
exit $LASTEXITCODE
