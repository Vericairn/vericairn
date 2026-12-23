// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static string SelectReturnPoint(string root, bool windows) => windows
        ? $$"""
            $estateRoot = {{root}}
            $point = (Get-Item -LiteralPath (Read-Host 'Restore point directory') -ErrorAction Stop).FullName
            $saved = Join-Path $point 'after-upgrade'
            if (!(Test-Path -LiteralPath (Join-Path $point 'restore-point.json') -PathType Leaf)) { throw 'Restore point description missing' }
            $retention = Get-Item -LiteralPath $saved -Force -ErrorAction SilentlyContinue
            if ($retention -and (!$retention.PSIsContainer -or ($retention.Attributes -band [IO.FileAttributes]::ReparsePoint))) { throw 'Unsafe after-upgrade folder' }
            $moved = Join-Path $saved 'moves-complete'
            """
        : $$"""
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
                if (Test-Path -LiteralPath $stop -PathType Leaf) {
                    if ({{retained}}) {
                        Write-Output 'Continuing with the runtime stopped and the manifest in after-upgrade.'
                    } else {
                        Push-Location -LiteralPath $estateRoot -ErrorAction Stop
                        try { & $stop runtime stop; if ($LASTEXITCODE -ne 0) { throw 'Could not stop the runtime' } }
                        finally { Pop-Location }
                    }
                } else {
                    & vericairn --estate $estateRoot runtime stop
                    if ($LASTEXITCODE -ne 0) { throw 'Could not stop the runtime' }
                }
                """
            : $$"""
                if test -f "$estateRoot/bootstrap"; then
                    if {{retained}}; then
                        printf '%s\n' 'Continuing with the runtime stopped and the manifest in after-upgrade.'
                    else
                        (cd "$estateRoot" && ./bootstrap runtime stop) || exit
                    fi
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

    private static string CopyReturnFiles(bool windows, bool localOnly) => windows
        ? $$"""
            if (!(Test-Path -LiteralPath (Join-Path $saved 'copies-complete') -PathType Leaf)) {
                foreach ($name in $stateNames) {
                    if ($name -eq 'events.db' -or $name -like 'events.db-*') { continue }
                    Check-ReturnPath $clone $name
                    Copy-Item -LiteralPath (Join-Path $state $name) -Destination (Join-Path $clone $name) -ErrorAction Stop
                }
                {{(localOnly ? """
                foreach ($name in $copyNames) {
                    $present = Join-Path $estateRoot $name
                    [IO.Directory]::CreateDirectory((Split-Path $present -Parent)) | Out-Null
                    if ($name -ceq 'estate/manifest.json') {
                        $temp = Join-Path (Split-Path $present -Parent) ([IO.Path]::GetRandomFileName())
                        try {
                            [IO.File]::Copy((Join-Path $estateBefore $name), $temp)
                            if ([IO.File]::Exists($present)) { [IO.File]::Replace($temp, $present, [NullString]::Value) } else { [IO.File]::Move($temp, $present) }
                        } finally {
                            if ([IO.File]::Exists($temp)) { [IO.File]::Delete($temp) }
                        }
                    } else {
                        Copy-Item -LiteralPath (Join-Path $estateBefore $name) -Destination $present -ErrorAction Stop
                    }
                }
                """ : "")}}
                [IO.File]::WriteAllText((Join-Path $saved 'copies-complete'), '')
            }
            """
        : $$"""
            if ! test -f "$saved/copies-complete"; then
                if test -n "$stateNames"; then
                    printf '%s\n' "$stateNames" | while IFS= read -r name; do
                        case "$name" in events.db|events.db-*) continue ;; esac
                        safe_return_path "$clone" "$name" && cp -p "$state/$name" "$clone/$name" || exit
                    done || exit
                fi
                {{(localOnly ? """
                printf '%s\n' "$copyNames" | while IFS= read -r name; do
                    present="$estateRoot/$name"
                    mkdir -p "${present%/*}" || exit
                    if test "$name" = estate/manifest.json; then
                        temp=$(mktemp "${present%/*}/.return-manifest.XXXXXX") || exit
                        trap 'rm -f "$temp"' EXIT
                        cp -p "$estateBefore/$name" "$temp" && mv "$temp" "$present" || exit
                        trap - EXIT
                    else
                        cp -p "$estateBefore/$name" "$present" || exit
                    fi
                done || exit
                """ : "")}}
                (set -C; : > "$saved/copies-complete") || exit
            fi
            """;
}
