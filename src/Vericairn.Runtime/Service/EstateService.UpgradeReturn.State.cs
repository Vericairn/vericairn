// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static string SelectReturnPoint(string root, bool windows) => windows
        ? $$"""
            $ErrorActionPreference = 'Stop'
            $estateRoot = {{root}}
            $point = (Get-Item -LiteralPath (Read-Host 'Restore point directory') -ErrorAction Stop).FullName
            $saved = Join-Path $point 'after-upgrade'
            if (!(Test-Path -LiteralPath (Join-Path $point 'restore-point.json') -PathType Leaf)) { throw 'Restore point description missing' }
            $retention = Get-Item -LiteralPath $saved -Force -ErrorAction SilentlyContinue
            if ($retention -and (!$retention.PSIsContainer -or ($retention.Attributes -band [IO.FileAttributes]::ReparsePoint))) { throw 'Unsafe after-upgrade folder' }
            $moved = Join-Path $saved 'moves-complete'
            """
        : $$"""
            set -e
            estateRoot={{root}}
            printf '%s\n' 'Restore point directory:'
            IFS= read -r point && test -n "$point" || exit 1
            case "$point" in /*) ;; *) point="./$point" ;; esac
            point=$(cd -P "$point" && pwd -P) || exit
            saved="$point/after-upgrade"
            test -f "$point/restore-point.json" || { printf '%s\n' 'Restore point description missing' >&2; exit 1; }
            if test -L "$saved" || { test -e "$saved" && ! test -d "$saved"; }; then printf '%s\n' 'Unsafe after-upgrade folder' >&2; exit 1; fi
            moved="$saved/moves-complete"
            """;

    private static string StopReturnRuntime(bool windows, bool localOnly)
    {
        string retained = localOnly
            ? windows
                ? "!(Test-Path -LiteralPath (Join-Path $estateRoot 'estate/manifest.json')) -and (Test-Path -LiteralPath (Join-Path $saved 'estate-files/estate/manifest.json') -PathType Leaf)"
                : "! test -e \"$estateRoot/estate/manifest.json\" && test -f \"$saved/estate-files/estate/manifest.json\""
            : windows ? "$false" : "false";
        return windows
            ? $$"""
                $stop = Join-Path $estateRoot 'bootstrap.ps1'
                if ({{retained}}) {
                    Write-Output 'Continuing with the runtime stopped and the manifest in after-upgrade.'
                } elseif (Test-Path -LiteralPath $stop -PathType Leaf) {
                    Push-Location -LiteralPath $estateRoot -ErrorAction Stop
                    try { & $stop runtime stop; if ($LASTEXITCODE -ne 0) { throw 'Could not stop the runtime' } }
                    finally { Pop-Location }
                } else {
                    & vericairn --estate $estateRoot runtime stop
                    if ($LASTEXITCODE -ne 0) { throw 'Could not stop the runtime' }
                }
                """
            : $$"""
                if {{retained}}; then
                    printf '%s\n' 'Continuing with the runtime stopped and the manifest in after-upgrade.'
                elif test -f "$estateRoot/bootstrap"; then
                    (cd "$estateRoot" && ./bootstrap runtime stop) || exit
                else
                    vericairn --estate "$estateRoot" runtime stop || exit
                fi
                """;
    }

    private static string PreflightReturnCopies(string clone, string legacyNames, bool windows, bool localOnly)
    {
        string legacy = !localOnly
            ? windows ? "throw 'Saved estate file lists missing'" : "printf '%s\\n' 'Saved estate file lists missing' >&2; exit 1"
            : windows
                ? """
                  $estateBefore = Read-Host 'Pre-upgrade estate folder backup'
                  if (!$estateBefore) { throw 'Pre-upgrade estate folder backup missing' }
                  """
                : """
                  printf '%s\n' 'Pre-upgrade estate folder backup:'
                  IFS= read -r estateBefore && test -n "$estateBefore" || exit 1
                  """;
        return windows
            ? $$"""
                $clone = {{clone}}
                $state = Join-Path $point 'state'
                $estateBefore = Join-Path $point 'estate-files'
                $stateNames = @(Get-Content -LiteralPath (Join-Path $point '{{UpgradeReturns.StatePathsFileName}}') -Encoding UTF8 -ErrorAction Stop)
                $paths = Join-Path $point '{{UpgradeReturns.EstatePathsFileName}}'
                $copies = Join-Path $point '{{UpgradeReturns.EstateCopiesFileName}}'
                function Check-ReturnPath($folder, $name) {
                    if (!$name -or $name -match '[:\\\x00-\x1f\x7f]') { throw "Unsafe return path: $name" }
                    foreach ($part in $name.Split('/')) {
                        if (!$part -or $part.TrimEnd([char[]]' .') -cne $part -or $part -ieq '.git') { throw "Unsafe return path: $name" }
                        $folder = Join-Path $folder $part
                        $item = Get-Item -LiteralPath $folder -Force -ErrorAction SilentlyContinue
                        if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked return path: $name" }
                    }
                }
                function Check-SavedCopy($folder, $name) {
                    Check-ReturnPath $folder $name
                    if (!(Test-Path -LiteralPath (Join-Path $folder $name) -PathType Leaf)) { throw "Saved copy missing: $name" }
                }
                Check-ReturnPath $point 'state'
                Check-ReturnPath $point 'estate-files'
                foreach ($name in $stateNames) {
                    if ($name.Contains('/')) { throw "Unsafe saved state name: $name" }
                    Check-SavedCopy $state $name
                }
                if ((Test-Path -LiteralPath $paths) -or (Test-Path -LiteralPath $copies) -or (Test-Path -LiteralPath $estateBefore)) {
                    $returnNames = @(Get-Content -LiteralPath $paths -Encoding UTF8 -ErrorAction Stop)
                    $copyNames = @(Get-Content -LiteralPath $copies -Encoding UTF8 -ErrorAction Stop)
                } else {
                    {{legacy}}
                    $returnNames = @({{legacyNames}})
                    $copyNames = @('estate/manifest.json')
                    foreach ($name in $returnNames) {
                        Check-ReturnPath $estateBefore $name
                        if ($name -cne 'estate/manifest.json' -and (Test-Path -LiteralPath (Join-Path $estateBefore $name) -PathType Leaf)) { $copyNames += $name }
                    }
                }
                if ('estate/manifest.json' -cnotin $copyNames) { throw 'Saved copy missing: estate/manifest.json' }
                foreach ($name in $copyNames) { Check-SavedCopy $estateBefore $name }
                {{(localOnly ? "foreach ($name in $returnNames) { Check-ReturnPath $estateRoot $name; Check-ReturnPath $saved ('estate-files/' + $name) }" : "")}}
                """
            : $$"""
                clone={{clone}}
                state="$point/state"
                estateBefore="$point/estate-files"
                stateNames=$(cat "$point/{{UpgradeReturns.StatePathsFileName}}") || exit
                paths="$point/{{UpgradeReturns.EstatePathsFileName}}"
                copies="$point/{{UpgradeReturns.EstateCopiesFileName}}"
                safe_return_path() (
                    folder="$1"; name="$2"
                    case "/$name/" in */../*|*/./*|*//*|*'\'*|*:*|*/.[gG][iI][tT]/*)
                        printf 'Unsafe return path: %s\n' "$name" >&2; exit 1 ;;
                    esac
                    part="$name"
                    while :; do
                        if test -L "$folder/$part"; then printf 'Linked return path: %s\n' "$name" >&2; exit 1; fi
                        case "$part" in */*) part="${part%/*}" ;; *) break ;; esac
                    done
                )
                saved_copy() {
                    safe_return_path "$1" "$2" || return
                    test -f "$1/$2" || { printf 'Saved copy missing: %s\n' "$2" >&2; return 1; }
                }
                safe_return_path "$point" state && safe_return_path "$point" estate-files || exit
                if test -n "$stateNames"; then
                    printf '%s\n' "$stateNames" | while IFS= read -r name; do
                        case "$name" in */*) printf 'Unsafe saved state name: %s\n' "$name" >&2; exit 1 ;; esac
                        saved_copy "$state" "$name" || exit
                    done || exit
                fi
                if test -e "$paths" || test -e "$copies" || test -d "$estateBefore"; then
                    returnNames=$(cat "$paths") && copyNames=$(cat "$copies") || exit
                else
                    {{legacy}}
                    returnNames=$(printf '%s\n' {{legacyNames}})
                    copyNames=$(printf '%s\n' "$returnNames" | while IFS= read -r name; do
                        safe_return_path "$estateBefore" "$name" || exit
                        if test -f "$estateBefore/$name" || test "$name" = estate/manifest.json; then printf '%s\n' "$name"; fi
                    done) || exit
                fi
                printf '%s\n' "$copyNames" | grep -Fxq 'estate/manifest.json' || { printf '%s\n' 'Saved copy missing: estate/manifest.json' >&2; exit 1; }
                printf '%s\n' "$copyNames" | while IFS= read -r name; do saved_copy "$estateBefore" "$name" || exit; done || exit
                {{(localOnly ? """
                printf '%s\n' "$returnNames" | while IFS= read -r name; do
                    safe_return_path "$estateRoot" "$name" && safe_return_path "$saved" "estate-files/$name" || exit
                done || exit
                """ : "")}}
                """;
    }

    private static string MoveReturnFiles(bool windows, bool localOnly) => windows
        ? $$"""
            function Move-ReturnFile($present, $held) {
                if (!(Test-Path -LiteralPath $present)) { return }
                if (!(Test-Path -LiteralPath $present -PathType Leaf) -or (Test-Path -LiteralPath $held)) { throw "Cannot retain $present at $held. Keep both and resolve the collision before retrying." }
                [IO.Directory]::CreateDirectory((Split-Path $held -Parent)) | Out-Null
                Move-Item -LiteralPath $present -Destination $held -ErrorAction Stop
            }
            if (!(Test-Path -LiteralPath $moved -PathType Leaf)) {
                [IO.Directory]::CreateDirectory($saved) | Out-Null
                $names = @($stateNames) + @('live.db', 'objects.db', 'events.db')
                foreach ($name in ($names | Select-Object -Unique)) {
                    foreach ($suffix in @('', '-wal', '-shm', '-journal')) {
                        Move-ReturnFile (Join-Path $clone ($name + $suffix)) (Join-Path $saved ($name + $suffix))
                    }
                }
                {{(localOnly ? """
                foreach ($name in $returnNames) {
                    Move-ReturnFile (Join-Path $estateRoot $name) (Join-Path (Join-Path $saved 'estate-files') $name)
                }
                """ : "")}}
                [IO.File]::WriteAllText($moved, '')
            }
            """
        : $$"""
            move_return_file() {
                if test -e "$1" || test -L "$1"; then
                    if ! test -f "$1" || test -e "$2" || test -L "$2"; then
                        printf 'Cannot retain %s at %s. Keep both and resolve the collision before retrying.\n' "$1" "$2" >&2
                        return 1
                    fi
                    mkdir -p "${2%/*}" && mv -n "$1" "$2" && ! test -e "$1"
                fi
            }
            if ! test -f "$moved"; then
                (umask 077 && mkdir -p "$saved") || exit
                { if test -n "$stateNames"; then printf '%s\n' "$stateNames"; fi; printf '%s\n' live.db objects.db events.db; } |
                    sort -u | while IFS= read -r name; do
                        for suffix in '' -wal -shm -journal; do
                            move_return_file "$clone/$name$suffix" "$saved/$name$suffix" || exit
                        done
                    done || exit
                {{(localOnly ? """
                printf '%s\n' "$returnNames" | while IFS= read -r name; do
                    move_return_file "$estateRoot/$name" "$saved/estate-files/$name" || exit
                done || exit
                """ : "")}}
                (set -C; : > "$moved") || exit
            fi
            """;

    // Exports contain the SQLite main file with its companions folded in, so publishing the
    // live store needs only one rename. An unexpected companion conflicts with that whole copy.
    private static string CopyReturnFiles(bool windows, bool localOnly) => windows
        ? $$"""
            function Copy-ReturnGroup($put, $kind, $source, $destination, $names) {
                $number = 0
                foreach ($name in $names) {
                    $number++
                    if ($kind -eq 'state' -and ($name -eq 'events.db' -or $name -like 'events.db-*')) { continue }
                    $markName = "copy-marks/$kind/$name"
                    $markDir = Join-Path $saved $markName
                    $done = Join-Path $markDir 'done'
                    Check-ReturnPath $saved "$markName/done"
                    if (Test-Path -LiteralPath $done -PathType Leaf) { continue }
                    Check-ReturnPath $destination $name
                    $present = Join-Path $destination $name
                    $from = Join-Path $source $name
                    $folder = Split-Path -LiteralPath $present
                    $temp = Join-Path $folder ('.return-' + [IO.Path]::GetFileName($point) + "-$kind-$number")
                    $tempItem = Get-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
                    if ($tempItem -and ($tempItem.PSIsContainer -or ($tempItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or !(Test-Path -LiteralPath $markDir -PathType Container))) {
                        throw "Temporary return path already exists: $temp. Move it aside and run the steps again."
                    }
                    $advice = 'Move that version aside and run the steps again.'
                    if ($kind -eq 'state' -and $name -ceq 'live.db') {
                        $advice = 'Move live.db and its companion files aside together, then run the steps again.'
                        foreach ($suffix in @('-wal', '-shm', '-journal')) {
                            Check-ReturnPath $destination ($name + $suffix)
                            if (Test-Path -LiteralPath ($present + $suffix)) { throw "Return found $present$suffix. $advice" }
                        }
                    }
                    $presentExists = Test-Path -LiteralPath $present
                    if ($presentExists) {
                        if (!(Test-Path -LiteralPath $present -PathType Leaf)) { throw "Return found a directory at $present. $advice" }
                        & (Join-Path ([Environment]::SystemDirectory) 'fc.exe') /b $from $present | Out-Null
                        if ($LASTEXITCODE -ne 0) { throw "Return cannot match $present to its saved copy. $advice" }
                    }
                    if (!$put) { continue }
                    [IO.Directory]::CreateDirectory($markDir) | Out-Null
                    if (Test-Path -LiteralPath $temp -PathType Leaf) { [IO.File]::Delete($temp) }
                    if (!$presentExists) {
                        [IO.Directory]::CreateDirectory($folder) | Out-Null
                        [IO.File]::Copy($from, $temp)
                        [IO.File]::Move($temp, $present)
                    }
                    [IO.File]::WriteAllText($done, '')
                }
            }
            if (!(Test-Path -LiteralPath (Join-Path $saved 'copies-complete') -PathType Leaf)) {
                foreach ($put in @($false, $true)) {
                    Copy-ReturnGroup $put state $state $clone $stateNames
                    {{(localOnly ? "Copy-ReturnGroup $put estate $estateBefore $estateRoot $copyNames" : "")}}
                }
                [IO.File]::WriteAllText((Join-Path $saved 'copies-complete'), '')
            }
            """
        : $$"""
            copy_return_group() {
                if test -z "$5"; then return 0; fi
                printf '%s\n' "$5" | (
                    number=0
                    while IFS= read -r name; do
                        number=$((number + 1))
                        case "$2/$name" in state/events.db|state/events.db-*) continue ;; esac
                        mark="copy-marks/$2/$name"
                        markDir="$saved/$mark"
                        safe_return_path "$saved" "$mark/done" || exit
                        if test -f "$markDir/done"; then continue; fi
                        safe_return_path "$4" "$name" || exit
                        present="$4/$name"
                        from="$3/$name"
                        temp="${present%/*}/.return-${point##*/}-$2-$number"
                        if test -L "$temp" || { test -e "$temp" && { ! test -f "$temp" || ! test -d "$markDir"; }; }; then
                            printf 'Temporary return path already exists: %s. Move it aside and run the steps again.\n' "$temp" >&2; exit 1
                        fi
                        advice='Move that version aside and run the steps again.'
                        if test "$2/$name" = state/live.db; then
                            advice='Move live.db and its companion files aside together, then run the steps again.'
                            for suffix in -wal -shm -journal; do
                                safe_return_path "$4" "$name$suffix" || exit
                                if test -e "$present$suffix"; then printf 'Return found %s. %s\n' "$present$suffix" "$advice" >&2; exit 1; fi
                            done
                        fi
                        needsCopy=yes
                        if test -e "$present"; then
                            if ! test -f "$present" || ! cmp -s "$from" "$present"; then
                                printf 'Return cannot match %s to its saved copy. %s\n' "$present" "$advice" >&2; exit 1
                            fi
                            needsCopy=no
                        fi
                        if test "$1" = check; then continue; fi
                        mkdir -p "$markDir" && rm -f "$temp" || exit
                        if test "$needsCopy" = yes; then
                            mkdir -p "${present%/*}" && cp -p "$from" "$temp" && mv -n "$temp" "$present" && ! test -e "$temp" || exit 1
                        fi
                        (set -C; : > "$markDir/done") || exit
                    done
                )
            }
            if ! test -f "$saved/copies-complete"; then
                for pass in check put; do
                    copy_return_group "$pass" state "$state" "$clone" "$stateNames" || exit
                    {{(localOnly ? "copy_return_group \"$pass\" estate \"$estateBefore\" \"$estateRoot\" \"$copyNames\" || exit" : "")}}
                done
                (set -C; : > "$saved/copies-complete") || exit
            fi
            """;
}
