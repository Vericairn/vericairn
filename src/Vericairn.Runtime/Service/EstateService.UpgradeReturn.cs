// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Events;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    internal const string DirtyUpgradeWarning = "The working tree has uncommitted changes. Commit or stash your own work before upgrading if you want it kept apart from the upgrade. Commit the upgrade by itself.";

    // The applied response adds the restore point's identity to the same instructions the check showed.
    private UpgradeReturn ReturnOf(UpgradeReadability readability, UpgradePlan plan, RepositoryObservation? repository, IReadOnlyList<string> legacyEstateFiles)
    {
        bool windows = OperatingSystem.IsWindows();
        bool synced = session.Manifest.Profile == "repository-synced";
        string root = ReturnQuote(session.Root, windows);
        string clone = ReturnQuote(Path.GetDirectoryName(session.Live.Path)!, windows);
        string git = $"git -C {root} -c core.autocrlf=false";
        var steps = new List<string>();
        void Step(string text, string? command = null) =>
            steps.Add(command is null ? text : text + "\n    " + command.Replace("\n", "\n    ", StringComparison.Ordinal));

        Step($"Applying records a restore point before it writes anything. {(repository is null
            ? "The point names no repository commit."
            : $"The point names pre-upgrade commit {repository.Commit}. Commit the upgrade by itself.")}"
            + (repository is { Clean: false } ? " " + DirtyUpgradeWarning : string.Empty));
        Step($"Stop the runtime serving the estate on this machine. Close other clients writing to this estate and let in-flight commands finish. Run these commands in the same {(windows ? "PowerShell" : "shell")} session. Stop if any command fails.",
            $"vericairn --estate {root} runtime stop" + (windows
                ? "\nif ($LASTEXITCODE -ne 0) { throw 'Could not stop the runtime' }" : string.Empty));
        Step("Select the restore point for this upgrade. Enter the exact directory named in the applied upgrade output on the runtime's machine. The after-upgrade folder must be new. Keep it and the restore point until the returned estate and the saved records have been checked.",
            windows
                ? """
                  $point = Read-Host 'Restore point directory'
                  $point = (Get-Item -LiteralPath $point -ErrorAction Stop).FullName
                  if (!(Test-Path -LiteralPath (Join-Path $point 'restore-point.json') -PathType Leaf)) { throw 'Restore point description missing' }
                  $saved = Join-Path $point 'after-upgrade'
                  if (Test-Path -LiteralPath $saved) { throw 'The after-upgrade folder already exists' }
                  [IO.Directory]::CreateDirectory($saved) | Out-Null
                  """
                : """
                  printf '%s\n' 'Restore point directory:'
                  IFS= read -r point
                  point="${point%/}"
                  saved="$point/after-upgrade"
                  if test -f "$point/restore-point.json"; then (umask 077 && mkdir "$saved"); else printf '%s\n' 'Restore point description missing' >&2; false; fi
                  """);

        if (!synced)
        {
            string legacyNames = string.Join(windows ? ", " : " ", legacyEstateFiles.Select(path => ReturnQuote(path, windows)));
            Step("For a local-only estate, select the files from before the upgrade. New restore points hold the exact manifest and other replaced estate files. Older restore points have no saved manifest. For an older point, enter the root of your complete pre-upgrade estate folder backup, which must contain the exact estate/manifest.json for the previous pin. If you lack that backup, stop here and recover it before moving any files.",
                windows
                    ? $$"""
                        $estateBefore = Join-Path $point 'estate-files'
                        if (Test-Path -LiteralPath $estateBefore -PathType Container) {
                            $returnNames = @(Get-Content -LiteralPath (Join-Path $point '{{UpgradeReturns.EstatePathsFileName}}') -Encoding UTF8 -ErrorAction Stop)
                        } else {
                            $estateBefore = Read-Host 'Pre-upgrade estate folder backup'
                            $returnNames = @({{legacyNames}})
                        }
                        if (!$estateBefore -or 'estate/manifest.json' -cnotin $returnNames -or !(Test-Path -LiteralPath (Join-Path $estateBefore 'estate/manifest.json') -PathType Leaf)) { throw 'Pre-upgrade estate/manifest.json missing' }
                        foreach ($name in $returnNames) {
                            if (!$name -or $name -match '[:\\\x00-\x1f\x7f]') { throw 'Unsafe restore file path' }
                            foreach ($part in $name.Split('/')) {
                                if (!$part -or $part.TrimEnd([char[]]' .') -cne $part) { throw 'Unsafe restore file path' }
                            }
                        }
                        """
                    : $$"""
                        estateBefore="$point/estate-files"
                        if test -d "$estateBefore"; then
                            returnNames=$(cat "$point/{{UpgradeReturns.EstatePathsFileName}}")
                        else
                            printf '%s\n' 'Pre-upgrade estate folder backup:'
                            IFS= read -r estateBefore
                            returnNames=$(printf '%s\n' {{legacyNames}})
                        fi
                        if ! test -n "$estateBefore" || ! test -f "$estateBefore/estate/manifest.json" ||
                            ! printf '%s\n' "$returnNames" | grep -Fx 'estate/manifest.json' >/dev/null; then
                            printf '%s\n' 'Pre-upgrade estate/manifest.json missing' >&2
                            false
                        else
                            printf '%s\n' "$returnNames" | while IFS= read -r name; do
                                case "/$name/" in */../*|*/./*|*//*|*'\'*|*:*) printf '%s\n' 'Unsafe restore file path' >&2; exit 1 ;; esac
                            done
                        fi
                        """);
        }
        else if (repository is not null)
        {
            Step("Keep the repository as it is now. The named local branch saves the current commits. If there are uncommitted tracked or untracked files, the stash holds those files, including any uncommitted records and any uncommitted upgrade. Look there for working tree changes. Keep both the branch and the stash.",
                windows
                    ? $$"""
                        $savedBranch = 'vericairn-after-upgrade-' + (Split-Path $point -Leaf)
                        {{git}} branch -- $savedBranch
                        if ($LASTEXITCODE -ne 0) { throw 'Could not save the current commits' }
                        Write-Output "Retained Git branch: $savedBranch"
                        $changes = {{git}} status --porcelain --untracked-files=normal
                        if ($LASTEXITCODE -ne 0) { throw 'Could not check for uncommitted changes' }
                        if ($changes) { {{git}} stash push --include-untracked -m $savedBranch; if ($LASTEXITCODE -ne 0) { throw 'Could not stash uncommitted changes' } }
                        """
                    : $$"""
                        savedBranch="vericairn-after-upgrade-${point##*/}"
                        {{git}} branch -- "$savedBranch" &&
                        printf 'Retained Git branch: %s\n' "$savedBranch" &&
                        changes=$({{git}} status --porcelain --untracked-files=normal) &&
                        { test -z "$changes" || {{git}} stash push --include-untracked -m "$savedBranch"; }
                        """);
            Step("If the upgrade was committed, revert it and every later commit on this branch that changed estate records, newest first. Find the upgrade commit in this log and enter its full commit ID. For an uncommitted upgrade, press Enter without an ID. The stash has its files, and the commands still revert any records that were committed after the restore point's commit. A merge is reverted relative to its first parent. If a revert conflicts, stop and resolve it before continuing to the next commit in the printed list.",
                CommittedReturn(git, repository.Commit, windows));
        }
        else
        {
            Step($"This repository-synced estate's restore point has no repository commit. Preserve the entire current working tree, including uncommitted work, in a separate copy before proceeding. Use your repository history or a complete pre-upgrade estate folder backup to return {EstateLayout.ManifestPath}, the records, and the files the upgrade rewrote to their exact pre-upgrade state. Stop here if you cannot identify and recover that state.");
        }

        Step("Move the present local state into after-upgrade inside the restore point. This keeps the databases and their sidecars together, including the event journal. On a local-only estate this is where the only copy of records written since the upgrade is kept.",
            MoveReturnState(clone, windows));

        if (!synced)
        {
            Step("Put back the estate files from before the upgrade. First save the present versions in after-upgrade/estate-files inside the restore point.",
                RestoreEstateFiles(root, windows));
        }

        Step("Put back the exported local state, except the event journal and its sidecars. The earlier runtime starts a new journal, so a client holding a cursor from before the return must refresh its view. A repository-synced estate with no exported live store rebuilds it from its records.",
            CopyReturnState(clone, windows));

        if (session.Manifest.Mode == "release")
        {
            Step($"Run the previous release. The bootstrap reads the restored manifest and starts {plan.FromPin}.",
                windows
                    ? $"Set-Location -LiteralPath {root} -ErrorAction Stop\n& .\\bootstrap.ps1 runtime start"
                        + "\nif ($LASTEXITCODE -ne 0) { throw 'Could not start the previous release' }"
                    : $"cd {root} && ./bootstrap runtime start");
        }
        else
        {
            Step($"Run the previous build, {plan.FromPin}, from the source commit in the restored manifest. Enter the full path to that build's executable.",
                windows
                    ? $"$previous = Read-Host 'Previous vericairn executable'\n& $previous --estate {root} runtime start"
                        + "\nif ($LASTEXITCODE -ne 0) { throw 'Could not start the previous build' }"
                    : $"printf '%s\\n' 'Previous vericairn executable:'\nIFS= read -r previous\n\"$previous\" --estate {root} runtime start");
        }

        string retained = !synced ? "in the saved live.db and objects.db in after-upgrade"
            : repository is null ? "in the separate copy of the repository's current working tree and history"
            : "in the saved Git branch and any stash made above";
        Step(readability.Readability switch
        {
            UpgradeReadability.Readable => $"The readability check covers the upgrade itself. Records written afterward stay {retained}. A record can be carried back only if {plan.FromPin} reads its format and kind and all dependencies are available in the returned estate.",
            UpgradeReadability.OneWay => $"This upgrade is one-way ({string.Join("; ", readability.Reasons)}). Records written afterward stay {retained}. Leave newer formats and kinds that {plan.FromPin} cannot read there.",
            _ => $"Whether {plan.FromPin} reads the estate after the upgrade could not be confirmed ({string.Join("; ", readability.Reasons)}). Records written afterward stay {retained}. Check compatibility with that build before bringing anything back.",
        });

        if (repository is not null)
            Step("To bring back a wanted file, first verify it and its dependencies with the earlier release in a separate copy. Leave later checkpoints and records that the earlier release cannot read in the saved branch or stash. Choose a source for one compatible file. Enter the saved branch name for a committed file, the saved stash's ID for a tracked uncommitted file, or that stash ID followed by ^3 for a previously untracked file. Then enter that file's estate-relative path. Keep the stash and branch even after restoring selected files.",
                windows
                    ? $$"""
                        {{git}} stash list --format='%H %gs'
                        $source = Read-Host 'Saved branch or stash revision'
                        $wanted = Read-Host 'Estate-relative file path'
                        $changes = {{git}} --literal-pathspecs status --porcelain --ignored --untracked-files=all -- $wanted
                        if ($LASTEXITCODE -ne 0 -or $changes) { throw 'Keep the uncommitted changes to the selected file before restoring it' }
                        {{git}} --literal-pathspecs restore "--source=$source" --worktree -- $wanted
                        if ($LASTEXITCODE -ne 0) { throw 'Could not restore the selected file' }
                        """
                    : $$"""
                        {{git}} stash list --format='%H %gs'
                        printf '%s\n' 'Saved branch or stash revision:'
                        IFS= read -r source
                        printf '%s\n' 'Estate-relative file path:'
                        IFS= read -r wanted
                        changes=$({{git}} --literal-pathspecs status --porcelain --ignored --untracked-files=all -- "$wanted") &&
                        if test -z "$changes"; then {{git}} --literal-pathspecs restore --source="$source" --worktree -- "$wanted"; else printf '%s\n' 'Keep the uncommitted changes to the selected file before restoring it' >&2; false; fi
                        """);

        return new UpgradeReturn(plan.FromPin, readability.Readability, readability.Reasons, steps);
    }

    private static string CommittedReturn(string git, string before, bool windows) =>
        windows
            ? $$"""
                {{git}} log --first-parent --oneline '{{before}}..HEAD' -- estate/manifest.json
                if ($LASTEXITCODE -ne 0) { throw 'Could not read the upgrade history' }
                $upgrade = Read-Host 'Full upgrade commit ID, or Enter if uncommitted'
                $history = {{git}} rev-list --first-parent $savedBranch
                if ($LASTEXITCODE -ne 0 -or '{{before}}' -notin $history) { throw 'Pre-upgrade commit is not on this branch' }
                $range = "{{before}}..$savedBranch"
                if ($upgrade) {
                    $commits = {{git}} rev-list --first-parent $range
                    if ($LASTEXITCODE -ne 0 -or $upgrade -notin $commits) { throw 'Upgrade commit not found after the pre-upgrade commit on this branch' }
                    $range = "$upgrade^..$savedBranch"
                }
                $reverts = {{git}} log --first-parent --format=%H $range -- records/ estate/manifest.json
                if ($LASTEXITCODE -ne 0 -or ($upgrade -and $upgrade -notin $reverts)) { throw 'Could not list the commits to revert, including the upgrade if committed' }
                $reverts
                foreach ($commit in $reverts) { {{git}} revert --no-edit -m 1 $commit; if ($LASTEXITCODE -ne 0) { throw "Revert stopped at $commit" } }
                """
            : $$"""
                (
                    {{git}} log --first-parent --oneline '{{before}}..HEAD' -- estate/manifest.json || exit
                    printf '%s\n' 'Full upgrade commit ID, or Enter if uncommitted:'
                    IFS= read -r upgrade || exit
                    returnHistory=$({{git}} rev-list --first-parent "$savedBranch") || exit
                    if ! printf '%s\n' "$returnHistory" | grep -Fx -- '{{before}}' >/dev/null; then
                        printf '%s\n' 'Pre-upgrade commit is not on this branch' >&2
                        exit 1
                    fi
                    range="{{before}}..$savedBranch"
                    if test -n "$upgrade"; then
                        commits=$({{git}} rev-list --first-parent "$range") || exit
                        if ! printf '%s\n' "$commits" | grep -Fx -- "$upgrade" >/dev/null; then
                            printf '%s\n' 'Upgrade commit not found after the pre-upgrade commit on this branch' >&2
                            exit 1
                        fi
                        range="$upgrade^..$savedBranch"
                    fi
                    reverts=$({{git}} log --first-parent --format=%H "$range" -- records/ estate/manifest.json) || exit
                    if test -n "$upgrade" && ! printf '%s\n' "$reverts" | grep -Fx -- "$upgrade" >/dev/null; then
                        printf '%s\n' 'Upgrade commit not found in the return range' >&2
                        exit 1
                    fi
                    if test -n "$reverts"; then
                        printf '%s\n' "$reverts"
                        printf '%s\n' "$reverts" | while IFS= read -r commit; do {{git}} revert --no-edit -m 1 "$commit" </dev/null || exit; done
                    fi
                )
                """;

    private static string MoveReturnState(string clone, bool windows)
    {
        string databases = windows ? "'live.db', 'objects.db', 'events.db'" : "live.db objects.db events.db";
        string sidecars = windows ? "'', '-wal', '-shm', '-journal'" : "'' -wal -shm -journal";
        return windows
            ? $$"""
                $clone = {{clone}}
                $state = Join-Path $point 'state'
                $names = @(Get-ChildItem -LiteralPath $state -File -Force -ErrorAction Stop | ForEach-Object { $_.Name })
                $names += {{databases}}
                foreach ($name in ($names | Select-Object -Unique)) {
                    foreach ($suffix in @({{sidecars}})) {
                        $present = Join-Path $clone ($name + $suffix)
                        if (Test-Path -LiteralPath $present) { Move-Item -LiteralPath $present -Destination $saved -ErrorAction Stop }
                    }
                }
                """
            : $$"""
                clone={{clone}}
                state="$point/state"
                test -d "$state" &&
                (
                    if test -n "${ZSH_VERSION:-}"; then setopt NULL_GLOB; fi
                    for exported in "$state"/* "$state"/.[!.]* "$state"/..?*; do
                        test -f "$exported" || continue
                        name="${exported##*/}"
                        for suffix in {{sidecars}}; do
                            present="$clone/$name$suffix"
                            if test -e "$present" || test -L "$present"; then mv "$present" "$saved/" || exit; fi
                        done
                    done
                    for name in {{databases}}; do
                        for suffix in {{sidecars}}; do
                            present="$clone/$name$suffix"
                            if test -e "$present" || test -L "$present"; then mv "$present" "$saved/" || exit; fi
                        done
                    done
                )
                """;
    }

    private static string RestoreEstateFiles(string root, bool windows) =>
        windows
            ? $$"""
                foreach ($name in $returnNames) {
                    $part = $name
                    while ($part) {
                        foreach ($folder in @({{root}}, $estateBefore)) {
                            $item = Get-Item -LiteralPath (Join-Path $folder $part) -Force -ErrorAction SilentlyContinue
                            if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Linked estate path: $part" }
                        }
                        $part = Split-Path $part -Parent
                    }
                }
                foreach ($name in $returnNames) {
                    $present = Join-Path {{root}} $name
                    $original = Join-Path $estateBefore $name
                    $held = Join-Path (Join-Path $saved 'estate-files') $name
                    if (Test-Path -LiteralPath $present) {
                        [IO.Directory]::CreateDirectory((Split-Path $held -Parent)) | Out-Null
                        Move-Item -LiteralPath $present -Destination $held -ErrorAction Stop
                    }
                    if (Test-Path -LiteralPath $original -PathType Leaf) {
                        [IO.Directory]::CreateDirectory((Split-Path $present -Parent)) | Out-Null
                        Copy-Item -LiteralPath $original -Destination $present -ErrorAction Stop
                    }
                }
                """
            : $$"""
                (
                    printf '%s\n' "$returnNames" | ( while IFS= read -r name; do
                        part="$name"
                        while :; do
                            if test -L {{root}}/"$part" || test -L "$estateBefore/$part"; then
                                printf 'Linked estate path: %s\n' "$part" >&2
                                exit 1
                            fi
                            case "$part" in */*) part="${part%/*}" ;; *) break ;; esac
                        done
                    done ) &&
                    printf '%s\n' "$returnNames" | ( while IFS= read -r name; do
                        present={{root}}/"$name"
                        original="$estateBefore/$name"
                        held="$saved/estate-files/$name"
                        if test -e "$present" || test -L "$present"; then mkdir -p "${held%/*}" && mv "$present" "$held" || exit; fi
                        if test -f "$original"; then mkdir -p "${present%/*}" && cp -p "$original" "$present" || exit; fi
                    done )
                )
                """;

    private static string CopyReturnState(string clone, bool windows) =>
        windows
            ? $$"""
                Get-ChildItem -LiteralPath $state -File -Force -ErrorAction Stop | Where-Object { $_.Name -ne '{{EventJournal.FileName}}' -and $_.Name -notlike '{{EventJournal.FileName}}-*' } | ForEach-Object {
                    Copy-Item -LiteralPath $_.FullName -Destination {{clone}} -ErrorAction Stop
                }
                """
            : $$"""
                (
                    if test -n "${ZSH_VERSION:-}"; then setopt NULL_GLOB; fi
                    for exported in "$state"/* "$state"/.[!.]* "$state"/..?*; do
                        test -f "$exported" || continue
                        case "${exported##*/}" in {{EventJournal.FileName}}|{{EventJournal.FileName}}-*) continue ;; esac
                        cp -p "$exported" {{clone}}/ || exit
                    done
                )
                """;

    // The estate repository's checked-out commit and working tree, read without changing it.
    private RepositoryObservation? RestoreRepository(string root)
    {
        try
        {
            return Providers.Source("git") is { } git && git.IsRepository(root) ? git.Inspect(root) : null;
        }
        catch (ProviderRefusedException)
        {
            return null;
        }
    }

    internal static string ReturnQuote(string path, bool windows)
    {
        string quoted = path.Replace("'", windows ? "''" : "'\"'\"'", StringComparison.Ordinal);
        // PowerShell also treats these typographic characters as single-quote delimiters.
        if (windows)
        {
            foreach (char quote in "\u2018\u2019\u201A\u201B")
                quoted = quoted.Replace(quote.ToString(), new string(quote, 2), StringComparison.Ordinal);
        }

        return "'" + quoted + "'";
    }
}
