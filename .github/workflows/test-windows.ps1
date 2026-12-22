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
if ($args[0] -eq '--share' -and $args[1] -eq '1') {
    $env:VERICAIRN_CI_TEST_TIMEOUT_SECONDS = '90'
    python .github/workflows/run-tests-windows.py @args
    $status = $LASTEXITCODE
    $elapsed = [Diagnostics.Stopwatch]::GetElapsedTime($started)
    if ($status -ne 124 -or $elapsed.TotalSeconds -gt 90) {
        throw "The deliberate hang returned $status after $elapsed. Expected exit 124 within 90 seconds."
    }

    $testPids = Get-Content -LiteralPath (Join-Path $env:RUNNER_TEMP 'ci-22-hang-pids.txt')
    if ($testPids.Count -ne 2) { throw 'The deliberate hang did not record the host and child.' }
    foreach ($testPid in $testPids) {
        $testProcess = Get-Process -Id ([int]$testPid) -ErrorAction SilentlyContinue
        $remainingMs = [Math]::Max(0, [Math]::Floor((90 - [Diagnostics.Stopwatch]::GetElapsedTime($started).TotalSeconds) * 1000))
        if ($testProcess -and !$testProcess.WaitForExit([int]$remainingMs)) {
            throw "The test job left process $testPid running."
        }
    }
    $folder = 'artifacts/test-reports/windows-hangs'
    $dump = Join-Path $folder "test-host-$($testPids[0]).dmp"
    if (!(Test-Path -LiteralPath $dump -PathType Leaf)) {
        throw 'The watchdog did not produce a validated stack dump for the deliberately hung host.'
    }
    if (Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Extension -ne '.dmp' }) {
        throw 'The Windows test reports contain an unpublished dump file.'
    }
    Write-Host "The deliberate hang returned 124 after $elapsed, left no host or child, and produced its validated stack dump."
    exit $status
}
python .github/workflows/run-tests-windows.py @args
exit $LASTEXITCODE
