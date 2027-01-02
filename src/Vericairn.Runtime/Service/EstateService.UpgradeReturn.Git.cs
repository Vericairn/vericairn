// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.RegularExpressions;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // A person's own Git settings must not change what the steps do. Each setting of Git's list was tried, and each one here stopped a
    // step or changed its result. The pager and the file monitor did not, and are off so that no program of the person's waits or runs.
    // What the person needs stays theirs: who they are, what Git ignores, filters, line endings and safe folders.
    private const string ReturnGitSettings = " --no-pager -c core.quotePath=false -c core.fsmonitor=false -c core.hooksPath=/dev/null"
        + " -c core.safecrlf=false -c submodule.recurse=false -c diff.orderFile=/dev/null -c log.showSignature=false -c color.ui=false"
        + " -c color.grep=false -c grep.lineNumber=false -c grep.column=false -c grep.fullName=false -c grep.patternType=default"
        + " -c i18n.commitEncoding=UTF-8 -c i18n.logOutputEncoding=UTF-8";

    // The steps' own Git command. The variables that it clears change what grep prints, or make Git refuse the option for literal paths.
    private static string GitCommand(string git, bool windows) =>
        windows
            ? $$"""
                Remove-Item Env:GIT_GLOB_PATHSPECS, Env:GIT_ICASE_PATHSPECS -ErrorAction Ignore
                function G {
                    $encoding = [Console]::OutputEncoding
                    try {
                        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
                        # Handle Git's exit codes below, including grep's no-match status.
                        $PSNativeCommandUseErrorActionPreference = $false
                        $lines = @({{git}}{{ReturnGitSettings}} @args)
                        if ($LASTEXITCODE -ne 0 -and !($args[0] -ceq 'grep' -and $LASTEXITCODE -eq 1)) {
                            throw "Git $($args[0]) failed (exit $LASTEXITCODE)."
                        }
                        $lines
                    } finally { [Console]::OutputEncoding = $encoding }
                }
                """
            : $$"""
                unset GREP_OPTIONS GIT_GLOB_PATHSPECS GIT_ICASE_PATHSPECS
                G() { {{git}}{{ReturnGitSettings}} "$@"; }
                """;

    private static string GitReturnSetup(string git, string before, bool windows) =>
        windows
            ? $$"""
                {{GitCommand(git, windows)}}
                $before = '{{before}}'
                $savedBranch = 'vericairn-after-upgrade-' + (Split-Path $point -Leaf)
                $savedRef = "refs/heads/$savedBranch"
                $returnGit = {{ReturnQuote(git, windows)}}
                $mark = 'Returned from restore point ' + (Split-Path $point -Leaf)
                if ((G log --format=%s --fixed-strings "--grep=$mark" HEAD) -ccontains $mark) {
                    Write-Output 'Already returned.'
                    exit 0
                }
                """
            : $$"""
                {{GitCommand(git, windows)}}
                before='{{before}}'
                savedBranch="vericairn-after-upgrade-${point##*/}"
                savedRef="refs/heads/$savedBranch"
                returnGit={{ReturnQuote(git, windows)}}
                mark="Returned from restore point ${point##*/}"
                marks=$(G log --format=%s --fixed-strings --grep="$mark" HEAD) || exit
                if printf '%s\n' "$marks" | grep -Fx -- "$mark" >/dev/null; then
                    printf '%s\n' 'Already returned.'
                    exit 0
                fi
                """;

    private static IEnumerable<DocumentGeneratorDescriptor> RegisterDescriptors() => DocumentGenerators.All
        .Select(generator => generator.Descriptor).OfType<DocumentGeneratorDescriptor>()
        .Where(descriptor => descriptor.RequiredPattern?.StartsWith("docs/registers/", StringComparison.Ordinal) == true);

    // Use the generator's own header and destination pattern to recognize exact generated members.
    private static string RegisterHeaderArguments(bool windows) =>
        string.Join(' ', RegisterDescriptors().Select(descriptor => "-e " + ReturnQuote(
            $"^Recorded revision; Internal[.] Generator: {DocumentMarkdown.Text(descriptor.Id)}; contract {descriptor.ContractVersion}[.]$", windows)));

    private static string RegisterNamePattern() =>
        "^(" + string.Join('|', RegisterDescriptors().Select(descriptor => Regex.Escape(DocumentPatterns.Prefix(descriptor.RequiredPattern!))))
        + ")[0-9]{4}-[0-9]{2}/[0-9]{4}-[0-9]{2}-[0-9]{2}-[a-z0-9-]+-[0-9A-HJKMNP-TV-Z]{26}[.]md$";

    private static string PrepareGitReturn(string git, bool windows) =>
        RefuseSparseCheckout(git, windows) + "\n" + (windows ? RefuseClosedWindowsFolder + "\n" + PrepareWindowsGitReturn
            : RefuseClosedShellFolder + "\n" + PrepareShellGitReturn);

    // Git only warns about a folder that it cannot open, and leaves out what is in it.
    private const string RefuseClosedShellFolder = """
        for folder in records estate; do
            if test -d "$estateRoot/$folder" && ! find "$estateRoot/$folder" -type d > /dev/null; then
                printf '%s\n' 'The folder named above cannot be opened, so the steps cannot save what is in it. Nothing changed. Give yourself access to it, then run the steps again.' >&2
                exit 1
            fi
        done
        """;

    private const string RefuseClosedWindowsFolder = """
        foreach ($folder in 'records', 'estate') {
            $path = Join-Path $estateRoot $folder
            if (!(Test-Path -LiteralPath $path -PathType Container)) { continue }
            try { Get-ChildItem -LiteralPath $path -Recurse -Force -ErrorAction Stop | Out-Null }
            catch { throw "A folder of the estate cannot be opened, so the steps cannot save what is in it. Nothing changed. Give yourself access to it, then run the steps again. $($_.Exception.Message)" }
        }
        """;

    // In a sparse checkout, git add passes over a changed file outside it without an error, so a restore could replace the only
    // copy of that change. Git reads the setting for the estate's own worktree.
    private static string RefuseSparseCheckout(string git, bool windows) =>
        windows
            ? $$"""
                $sparse = {{git}} config --type=bool --default=false --get core.sparseCheckout
                if ($LASTEXITCODE -ne 0) { throw 'Could not read whether the estate is a sparse checkout.' }
                if ($sparse -ceq 'true') {
                    Write-Output 'Nothing changed. Bring every file back with this command, then run the same steps again:'
                    Write-Output ({{ReturnQuote(git, windows)}} + ' sparse-checkout disable')
                    throw 'The estate is a sparse checkout, and these steps can neither save nor restore the files outside it.'
                }
                """
            : $$"""
                sparse=$({{git}} config --type=bool --default=false --get core.sparseCheckout) || exit
                if test "$sparse" = true; then
                    printf '%s\n' 'The estate is a sparse checkout, and these steps can neither save nor restore the files outside it.' \
                        'Nothing changed. Bring every file back with this command, then run the same steps again:' >&2
                    printf '%s sparse-checkout disable\n' {{ReturnQuote(git, windows)}} >&2
                    exit 1
                fi
                """;

    private const string StoredFormAdvice = "Nothing changed. If the record is damaged, move it aside, commit the move and run the steps again. "
        + "Otherwise a filter is the usual reason, such as one that encrypts the records. Then commit everything on a branch of its own, and put the "
        + "records, the estate folder and the pages back from commit %s by hand.";

    private static string PrepareShellGitReturn => $$"""
        export LC_ALL=C
        G check-ref-format "$savedRef" || exit
        head=$(G rev-parse --verify HEAD) || exit
        G merge-base --is-ancestor "$before" "$head" || { printf '%s\n' 'The pre-upgrade commit is missing from this history.' >&2; exit 1; }
        scratch=$(mktemp -d "$point/return-git.XXXXXXXX") || exit
        trap 'rm -r -- "$scratch"' EXIT
        merge=$(G rev-parse --path-format=absolute --git-path MERGE_HEAD) || exit
        if test -f "$merge"; then
            printf '%s\n' 'Finish or abort the merge before running these steps again.' >&2
            exit 1
        fi
        index=$(G rev-parse --path-format=absolute --git-path index) || exit
        if test -f "$index"; then cp "$index" "$scratch/index" || exit; fi
        stagedTree=$(export GIT_INDEX_FILE="$scratch/index"; G write-tree) || {
            printf '%s\n' 'The index cannot be written as a tree. Finish or abort the merge before running these steps again.' >&2
            exit 1
        }
        (export GIT_INDEX_FILE="$scratch/working-index"; G read-tree "$stagedTree" && G add -A) || exit
        G ls-files --others --ignored --exclude-standard > "$scratch/ignored" && : > "$scratch/saved-ignored" && : > "$scratch/staying" || exit
        # Git ignores these estate files. The later ones are saved like all others. One that is older than the restore point stays
        # in place, because the earlier release may need it and no commit holds it.
        save_ignored() {
            : > "$scratch/newer" || exit
            while IFS= read -r name; do
                case "/$name" in */.DS_Store) continue ;; esac
                full="$estateRoot/$name"
                list=newer
                if test -f "$full" && ! test -L "$full" && test "$point/{{UpgradeReturns.StatePathsFileName}}" -nt "$full"; then list=staying; fi
                printf '%s\n' "$name" >> "$scratch/$list" || exit
            done
            cat "$scratch/newer" >> "$scratch/saved-ignored" || exit
            export GIT_INDEX_FILE="$scratch/working-index"
            if test -s "$scratch/newer"; then G add --force --pathspec-from-file="$scratch/newer" || exit; fi
            G write-tree
        }
        grep -E '^"?(records|estate)/' "$scratch/ignored" > "$scratch/candidates" || test "$?" -eq 1 || exit
        workingTree=$(save_ignored < "$scratch/candidates") || exit
        original= savedTree= savedIndex=
        refs=$(G for-each-ref --format='%(HEAD) %(refname)' "$savedRef" "$savedRef-[0-9]*") || exit
        checkedOut=$(printf '%s\n' "$refs" | sed -n 's/^[*] refs\/heads\///p')
        if test -n "$checkedOut"; then
            printf '%s\n' "Switch back to the original branch before returning. The saved branch $checkedOut must stay in place." >&2
            exit 1
        fi
        if printf '%s\n' "$refs" | grep -Fx -- "  $savedRef" >/dev/null; then
            subject=$(G log -1 --format=%s "$savedRef") || exit
            if test "$subject" != 'The estate as it stood before the return'; then
                printf '%s\n' "The branch $savedBranch already exists. Keep it and return manually from this restore point." >&2
                exit 1
            fi
            parents=$(G rev-list --parents -n 1 "$savedRef") || exit
            IFS=' ' read -r savedTree original savedIndex <<EOF
        $parents
        EOF
            if test -z "$original"; then printf '%s\n' "Cannot reuse $savedBranch without its original HEAD." >&2; exit 1; fi
        fi
        path_error() {
            printf '%s\n' "Cannot return this estate path: $1" 'Copy the page aside and use the saved point to return that page manually before retrying with a supported path.' >&2
            exit 1
        }
        # The first line keeps the awk name input nonempty, even when there are no named pages.
        printf '\n' > "$scratch/names" || exit
        for tree in "$before" "$head" "$original" "$savedTree" "$savedIndex" "$stagedTree" "$workingTree"; do
            test -n "$tree" || continue
            generated=$(G grep -l -a -E {{RegisterHeaderArguments(false)}} "$tree" -- docs/registers) ||
                test "$?" -eq 1 || exit
            printf '%s\n' "$generated" | sed 's/^[^:]*://' | grep -E {{ReturnQuote(RegisterNamePattern(), false)}} >> "$scratch/names" ||
                test "$?" -eq 1 || exit
            # A filter can store a record in another form, as encryption does. Git then shows no page name in it.
            unread=$(G grep -L -a -e '^[[:space:]]*"path"[[:space:]]*:' "$tree" -- records/document-revision) || test "$?" -eq 1 || exit
            unread=$(printf '%s\n' "$unread" | sed -n '/[.]json$/{s/^[^:]*://p;q;}')
            if test -n "$unread"; then
                printf '%s\n' "The page that this revision record names cannot be read in the form that Git stores: $unread" >&2
                printf '{{StoredFormAdvice}}\n' "$before" >&2
                exit 1
            fi
            revisions=$(G grep -h -a -e '^[[:space:]]*"path"[[:space:]]*:' "$tree" -- records/document-revision) || test "$?" -eq 1 || exit
            printf '%s\n' "$revisions" | while IFS= read -r line; do
                test -n "$line" || continue
                name=$(printf '%s\n' "$line" | sed -n 's/^[[:space:]]*"path"[[:space:]]*:[[:space:]]*"\([^"\\]*\)"[,]\{0,1\}[[:space:]]*$/\1/p')
                if test -z "$name"; then path_error "$line"; fi
                case "/$name/" in
                    *//*|*/./*|*/../*|*/.[gG][iI][tT]/*|*'\'*|*:*|*[.\ ]/*) path_error "$line" ;;
                esac
                if printf '%s' "$name" | grep '[[:cntrl:]]' >/dev/null; then path_error "$line"; fi
                printf '%s\n' "$name" || exit
            done >> "$scratch/names" || exit
        done
        generated=$(G grep -l -a -E {{RegisterHeaderArguments(false)}} --untracked --no-exclude-standard -- docs/registers) || test "$?" -eq 1 || exit
        printf '%s\n' "$generated" | grep -E {{ReturnQuote(RegisterNamePattern(), false)}} >> "$scratch/names" || test "$?" -eq 1 || exit
        awk 'NR==FNR {names[$0]=1; next} $0 in names' "$scratch/names" "$scratch/ignored" > "$scratch/candidates" || exit
        workingTree=$(save_ignored < "$scratch/candidates") || exit
        entries() {
            if test -n "$1"; then G ls-tree -r "$1"; fi
        }
        entries "$before" > "$scratch/before" && entries "$head" > "$scratch/head" &&
        entries "$original" > "$scratch/original" && entries "$savedTree" > "$scratch/saved" &&
        entries "$savedIndex" > "$scratch/saved-index" && entries "$stagedTree" > "$scratch/staged" &&
        entries "$workingTree" > "$scratch/working" || exit
        # The index can name a file that no tree holds, such as one that is marked with intent to add.
        G ls-files > "$scratch/indexed" || exit
        # Each later branch holds what was committed between an interrupted run and its repeat.
        number=2
        while printf '%s\n' "$refs" | grep -Fx -- "  $savedRef-$number" >/dev/null; do
            entries "$savedRef-$number" || exit
            number=$((number + 1))
        done > "$scratch/later" || exit
        for list in put-back remove-committed remove-staged remove-working since; do : > "$scratch/$list" || exit; done
        check=0
        RETURN_GIT_SCRATCH="$scratch" awk -v retry="$savedTree" -v stagedSaved="$savedIndex" '
            BEGIN {
                dir=ENVIRON["RETURN_GIT_SCRATCH"]
                split("head staged working ignored", current, " ")
            }
            NR==FNR { names[$0]=1; next }
            function selected(p) {
                return p in names || p ~ /^(records|estate)(\/|$)/
            }
            function kept(p, value) {
                return value==entry["before",p] || value==entry["original",p] || value==entry["saved",p] ||
                    (stagedSaved!="" && value==entry["saved-index",p]) || (p,value) in later
            }
            function known(p, value) {
                return value==entry["head",p] || kept(p, value)
            }
            function conflict(slot, p, part) {
                if ((slot,p) in descendant) return descendant[slot,p]
                part=p
                while (sub(/\/[^\/]*$/, "", part)) if ((slot,part) in files) return part
                return ""
            }
            function refuseCollision(p, other, slot) {
                print "File and directory paths conflict: " p " and " other ". Move the blocking version aside" \
                    (slot=="head" ? " and commit the move" : slot=="staged" ? " and stage the move" : "") " before retrying."
                exit 4
            }
            {
                tab=index($0,"\t")
                path=slot=="ignored" || slot=="indexed" ? $0 : substr($0,tab+1)
                candidate=substr(path,1,1)=="\"" ? substr(path,2,length(path)-2) : path
                files[slot,candidate]=1
                parent=candidate
                while (sub(/\/[^\/]*$/, "", parent)) descendant[slot,parent]=candidate
                if (!selected(candidate)) next
                if (substr(path,1,1)=="\"" || ("/" path "/") ~ /\/\/|\/(\.|\.\.|\.[gG][iI][tT])\/|[. ]\/|[:\\[:cntrl:]]/) {
                    print "Cannot return this estate path: " path
                    bad=1
                    next
                }
                if (slot=="ignored") { ignored[path]=1; next }
                if (slot=="before" && substr($0,1,6)=="120000") {
                    print "Cannot restore a symbolic link: " path
                    bad=1
                    next
                }
                if (slot=="later") { later[path,substr($0,1,tab-1)]=1; next }
                if (slot=="indexed") { if (entry["before",path]=="") print path >> (dir "/remove-staged"); next }
                paths[path]=1
                entry[slot,path]=substr($0,1,tab-1)
            }
            END {
                if (bad) exit 2
                for (p in paths) {
                    # Only a path that the return puts back can collide.
                    if (entry["before",p]!="") {
                        for (i=1; i<=4; i++) {
                            other=conflict(current[i],p)
                            if (other!="") refuseCollision(p,other,current[i])
                        }
                        if (p in ignored && entry["working",p]=="") unsaved=p
                        print p >> (dir "/put-back")
                    }
                    if (retry!="" && entry["head",p]!="" && !kept(p,entry["head",p])) { print p >> (dir "/since"); since=1 }
                    if (retry!="" && (!known(p,entry["staged",p] "") || !known(p,entry["working",p] ""))) unsaved=p
                    # Each list to remove names only files that its tree or the index holds, so no Git path reaches the ordinary files of a folder.
                    if (entry["before",p]=="") {
                        if (entry["head",p]!="") print p >> (dir "/remove-committed")
                        if (entry["working",p]!="") print p >> (dir "/remove-working")
                    }
                }
                if (since) exit 5
                if (unsaved!="") { print unsaved; exit 3 }
            }
        ' "$scratch/names" slot=before "$scratch/before" slot=head "$scratch/head" slot=original "$scratch/original" \
          slot=saved "$scratch/saved" slot=saved-index "$scratch/saved-index" slot=later "$scratch/later" slot=staged "$scratch/staged" \
          slot=working "$scratch/working" slot=ignored "$scratch/ignored" slot=indexed "$scratch/indexed" > "$scratch/refused" || check=$?
        case "$check" in
            0) ;;
            2) cat "$scratch/refused" >&2; path_error 'See the path above.' ;;
            3) refused=$(cat "$scratch/refused") || exit
               printf 'An unsaved version would be replaced: %s\n' "$refused" >&2
               printf '%s\n' 'Copy that version aside (including the staged version if different). Then put back the saved version and run the steps again.' >&2
               printf 'Set returnBranch to %s and returnPath to the path printed above.\n' "$savedBranch" >&2
               printf '%s restore --ignore-skip-worktree-bits --source="$returnBranch" --staged --worktree -- "$returnPath"\n' "$returnGit" >&2
               printf '%s\n' 'If the saved branch has no such path, remove the copied-aside file from the working tree and index before retrying.' >&2
               exit 1 ;;
            4) cat "$scratch/refused" >&2; exit 1 ;;
            5) {
                   printf '%s\n' "These records and other estate files were committed after an interrupted run saved the estate on ${savedBranch}:"
                   sort "$scratch/since"
                   printf '%s\n' 'Nothing changed. Save them on a second branch with this command, then run the steps again:'
                   printf '%s branch -- %s %s\n' "$returnGit" "$savedBranch-$number" "$head"
               } >&2
               exit 1 ;;
            *) exit 1 ;;
        esac
        {{ShellReturnPathGuard}}
        cat "$scratch/put-back" "$scratch/remove-working" > "$scratch/affected" || exit
        while IFS= read -r name; do GuardReturnPath "$name" || exit; done < "$scratch/affected"
        if test -z "$savedTree"; then
            headTree=$(G rev-parse "$head^{tree}") || exit
            snapshot=$(
                set -- -p "$head"
                if test "$stagedTree" != "$headTree" && test "$stagedTree" != "$workingTree"; then
                    stagedCommit=$(G commit-tree "$stagedTree" -p "$head" -m 'The staged estate before the return') || exit
                    set -- "$@" -p "$stagedCommit"
                fi
                G commit-tree "$workingTree" "$@" -m 'The estate as it stood before the return'
            ) &&
            G branch -- "$savedBranch" "$snapshot" || exit
        fi
        printf 'Saved Git branch: %s\n' "$savedBranch"
        while test "$number" -gt 2; do
            number=$((number - 1))
            printf 'Saved Git branch: %s\n' "$savedBranch-$number"
        done
        if test -s "$scratch/saved-ignored"; then
            printf '%s\n' "Git ignores these files. $savedBranch holds them now, so look at them before you push it:"
            sort -u "$scratch/saved-ignored"
        fi
        if grep -E '^(records|estate)/' "$scratch/staying" > "$scratch/candidates"; then
            printf '%s\n' 'Git ignores these files too. They are older than the upgrade and stay in place:'
            sort "$scratch/candidates"
        fi
        """;

    private static string PrepareWindowsGitReturn => $$"""
        G check-ref-format $savedRef
        $head = G rev-parse --verify HEAD
        G merge-base --is-ancestor $before $head
        $scratch = Join-Path $point ([IO.Path]::GetRandomFileName())
        [IO.Directory]::CreateDirectory($scratch) | Out-Null
        $returnIndex = Join-Path $scratch 'index'
        $merge = G rev-parse --path-format=absolute --git-path MERGE_HEAD
        if (Test-Path -LiteralPath $merge -PathType Leaf) { throw 'Finish or abort the merge before running these steps again.' }
        $index = G rev-parse --path-format=absolute --git-path index
        if (Test-Path -LiteralPath $index -PathType Leaf) { Copy-Item -LiteralPath $index -Destination $returnIndex -ErrorAction Stop }
        $oldIndex = $env:GIT_INDEX_FILE
        try {
            $env:GIT_INDEX_FILE = $returnIndex
            try { $stagedTree = G write-tree }
            catch { throw 'The index cannot be written as a tree. Finish or abort the merge before running these steps again.' }
            $env:GIT_INDEX_FILE = Join-Path $scratch 'working-index'
            G read-tree $stagedTree
            G add -A
        } finally {
            Remove-Item Env:GIT_INDEX_FILE -ErrorAction Ignore
            if ($null -ne $oldIndex) { $env:GIT_INDEX_FILE = $oldIndex }
        }
        $ignoredNames = @(G ls-files --others --ignored --exclude-standard)
        $savedIgnored = [Collections.Generic.List[string]]::new()
        $staying = [Collections.Generic.List[string]]::new()
        $upgraded = (Get-Item -LiteralPath (Join-Path $point '{{UpgradeReturns.StatePathsFileName}}') -Force -ErrorAction Stop).LastWriteTimeUtc
        # Git ignores these estate files. The later ones are saved like all others. One that is older than the restore point stays
        # in place, because the earlier release may need it and no commit holds it.
        function SaveIgnored($candidates) {
            $later = [Collections.Generic.List[string]]::new()
            foreach ($name in $candidates) {
                if ($name -cmatch '(^|/)\.DS_Store$') { continue }
                $item = Get-Item -LiteralPath (Join-Path $estateRoot $name) -Force -ErrorAction SilentlyContinue
                $plain = $item -is [IO.FileInfo] -and !($item.Attributes -band [IO.FileAttributes]::ReparsePoint)
                if ($plain -and $item.LastWriteTimeUtc -lt $upgraded) { $staying.Add($name) } else { $later.Add($name) }
            }
            $savedIgnored.AddRange($later)
            $list = Join-Path $scratch 'newer'
            [IO.File]::WriteAllLines($list, $later, [Text.UTF8Encoding]::new($false))
            try {
                $env:GIT_INDEX_FILE = Join-Path $scratch 'working-index'
                if ($later.Count) { G add --force "--pathspec-from-file=$list" }
                G write-tree
            } finally {
                Remove-Item Env:GIT_INDEX_FILE -ErrorAction Ignore
                if ($null -ne $oldIndex) { $env:GIT_INDEX_FILE = $oldIndex }
            }
        }
        $workingTree = SaveIgnored @($ignoredNames | Where-Object { $_ -cmatch '^"?(records|estate)/' })
        $original = $savedTree = $savedIndex = $null
        $refs = @(G for-each-ref '--format=%(HEAD) %(refname)' $savedRef "$savedRef-[0-9]*")
        foreach ($ref in $refs) {
            if ($ref.StartsWith('* ')) { throw "Switch back to the original branch before returning. The saved branch $($ref.Substring(13)) must stay in place." }
        }
        if ($refs -ccontains "  $savedRef") {
            if ((G log -1 --format=%s $savedRef) -cne 'The estate as it stood before the return') {
                throw "The branch $savedBranch already exists. Keep it and return manually from this restore point."
            }
            $parents = (G rev-list --parents -n 1 $savedRef).Split(' ')
            $savedTree = $parents[0]
            if ($parents.Count -lt 2 -or $parents.Count -gt 3) { throw "Cannot reuse $savedBranch without its original HEAD." }
            $original = $parents[1]
            if ($parents.Count -eq 3) { $savedIndex = $parents[2] }
        }
        function PathError($name) {
            throw "Cannot return this estate path: $name. Copy the page aside and use the saved point to return that page manually before retrying with a supported path."
        }
        function CheckPath($name) {
            if (!$name -or $name -match '[:\\"\x00-\x1f\x7f]') { PathError $name }
            foreach ($part in $name.Split('/')) {
                if (!$part -or $part -ieq '.git' -or $part.TrimEnd([char[]]' .') -cne $part) { PathError $name }
            }
        }
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $estatePrefix = G rev-parse --show-prefix
        foreach ($tree in @($before, $head, $original, $savedTree, $savedIndex, $stagedTree, $workingTree) | Where-Object { $_ }) {
            # grep's exit 1 means that this tree contains no generated register members.
            $generated = G grep -l -a -E {{RegisterHeaderArguments(true)}} $tree '--' docs/registers
            foreach ($line in @($generated)) {
                if (!$line) { continue }
                $name = $line.Substring($line.IndexOf(':') + 1)
                if ($name -cmatch {{ReturnQuote(RegisterNamePattern(), true)}}) { [void]$names.Add($name) }
            }
            foreach ($path in @(G ls-tree -r --name-only $tree '--' records/document-revision)) {
                CheckPath $path
                if ($path -cnotlike '*.json') { continue }
                $json = (G show "${tree}:${estatePrefix}$path") -join "`n"
                # A filter can store a record in another form, as encryption does. Git then shows no page name in it.
                $name = try { (ConvertFrom-Json -InputObject $json -ErrorAction Stop).body.path } catch { $null }
                if (!$name) {
                    Write-Output ('{{StoredFormAdvice}}'.Replace('%s', $before))
                    throw "The page that this revision record names cannot be read in the form that Git stores: $path"
                }
                CheckPath $name
                [void]$names.Add($name)
            }
        }
        foreach ($name in @(G grep -l -a -E {{RegisterHeaderArguments(true)}} --untracked --no-exclude-standard '--' docs/registers)) {
            if ($name -cmatch {{ReturnQuote(RegisterNamePattern(), true)}}) { [void]$names.Add($name) }
        }
        $workingTree = SaveIgnored @($ignoredNames | Where-Object { $names.Contains($_) })
        function Selected($path) {
            return $names.Contains($path) -or $path -cmatch '^(records|estate)(/|$)'
        }
        function Entries($tree) {
            $map = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
            if ($tree) {
                foreach ($line in @(G ls-tree -r $tree)) {
                    $tab = $line.IndexOf("`t")
                    $path = $line.Substring($tab + 1)
                    $map.Add($path.Trim('"'), $line.Substring(0, $tab))
                    if (!(Selected ($path.Trim('"')))) { continue }
                    CheckPath $path
                    if ($tree -ceq $before -and $line.StartsWith('120000 ')) { PathError $path }
                }
            }
            return ,$map
        }
        $beforeEntries = Entries $before
        $headEntries = Entries $head
        $originalEntries = Entries $original
        $savedEntries = Entries $savedTree
        $savedIndexEntries = Entries $savedIndex
        $stageEntries = Entries $stagedTree
        $workEntries = Entries $workingTree
        # Each later branch holds what was committed between an interrupted run and its repeat.
        $laterEntries = [Collections.Generic.List[object]]::new()
        $number = 2
        while ($refs -ccontains "  $savedRef-$number") {
            $laterEntries.Add((Entries "$savedRef-$number"))
            $number++
        }
        # The index can name a file that no tree holds, such as one that is marked with intent to add.
        $indexed = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach ($path in @(G ls-files)) { $indexed[$path.Trim('"')] = '' }
        $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($map in $beforeEntries, $headEntries, $originalEntries, $savedEntries, $savedIndexEntries, $stageEntries, $workEntries, $indexed) {
            foreach ($path in $map.Keys) {
                if (Selected $path) { [void]$paths.Add($path) }
            }
        }
        function Unsaved($path) {
            Write-Error -ErrorAction Continue "An unsaved version would be replaced: $path"
            Write-Error -ErrorAction Continue 'Copy that version aside (including the staged version if different). Then put back the saved version and run the steps again.'
            Write-Error -ErrorAction Continue ('Set $returnBranch to {0} and $returnPath to the path printed above.' -f $savedBranch)
            Write-Error -ErrorAction Continue ($returnGit + ' restore --ignore-skip-worktree-bits "--source=$returnBranch" --staged --worktree -- $returnPath')
            throw 'If the saved branch has no such path, remove the copied-aside file from the working tree and index before retrying.'
        }
        function Parents($entries) {
            $map = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
            foreach ($path in $entries.Keys) {
                $part = $path
                while (($slash = $part.LastIndexOf('/')) -ge 0) {
                    $part = $part.Substring(0, $slash)
                    $map[$part] = $path
                }
            }
            return ,$map
        }
        function CheckCollision($path, $files, $parents, $advice) {
            $blocking = $parents[$path]
            $part = $path
            while (!$blocking -and ($slash = $part.LastIndexOf('/')) -ge 0) {
                $part = $part.Substring(0, $slash)
                if ($files.ContainsKey($part)) { $blocking = $part }
            }
            if ($blocking) { throw "File and directory paths conflict: $path and $blocking. Move the blocking version aside$advice before retrying." }
        }
        $ignored = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach ($path in $ignoredNames) { $ignored[$path.Trim('"')] = '' }
        # Only a path that the return puts back can collide.
        $current = @($headEntries, $stageEntries, $workEntries, $ignored)
        $moves = @(' and commit the move', ' and stage the move', '', '')
        for ($i = 0; $i -lt 4; $i++) {
            $parents = Parents $current[$i]
            foreach ($path in $paths) {
                if ($beforeEntries.ContainsKey($path)) { CheckCollision $path $current[$i] $parents $moves[$i] }
            }
        }
        if ($savedTree) {
            $kept = @($beforeEntries, $originalEntries, $savedEntries) + $laterEntries
            if ($savedIndex) { $kept += $savedIndexEntries }
            $since = [Collections.Generic.List[string]]::new()
            foreach ($path in $paths) {
                if ($headEntries[$path] -and $headEntries[$path] -cnotin @(foreach ($map in $kept) { $map[$path] })) { $since.Add($path) }
            }
            if ($since.Count) {
                Write-Output "These records and other estate files were committed after an interrupted run saved the estate on ${savedBranch}:"
                $since.Sort([StringComparer]::Ordinal)
                Write-Output $since
                Write-Output 'Nothing changed. Save them on a second branch with this command, then run the steps again:'
                Write-Output ($returnGit + " branch '--' $savedBranch-$number $head")
                throw 'Estate files were committed after the interrupted run. Save them with the command above before you repeat the steps.'
            }
        }
        {{WindowsReturnPathGuard}}
        # Each list to remove names only files that its tree or the index holds, so no Git path reaches the ordinary files of a folder.
        $putBack = [Collections.Generic.List[string]]::new()
        $removeCommitted = [Collections.Generic.List[string]]::new()
        $removeStaged = [Collections.Generic.List[string]]::new()
        $removeWorking = [Collections.Generic.List[string]]::new()
        foreach ($path in $paths) {
            if ($beforeEntries.ContainsKey($path) -and $ignored.ContainsKey($path) -and !$workEntries.ContainsKey($path)) { Unsaved $path }
            if ($beforeEntries.ContainsKey($path) -or $workEntries.ContainsKey($path)) { GuardReturnPath $path }
            if ($savedTree) {
                $known = @($headEntries[$path]) + @(foreach ($map in $kept) { $map[$path] })
                if ($stageEntries[$path] -cnotin $known -or $workEntries[$path] -cnotin $known) { Unsaved $path }
            }
            if ($beforeEntries.ContainsKey($path)) { $putBack.Add($path); continue }
            if ($headEntries.ContainsKey($path)) { $removeCommitted.Add($path) }
            if ($indexed.ContainsKey($path)) { $removeStaged.Add($path) }
            if ($workEntries.ContainsKey($path)) { $removeWorking.Add($path) }
        }
        $utf8 = [Text.UTF8Encoding]::new($false)
        [IO.File]::WriteAllLines((Join-Path $scratch 'put-back'), $putBack, $utf8)
        [IO.File]::WriteAllLines((Join-Path $scratch 'remove-committed'), $removeCommitted, $utf8)
        [IO.File]::WriteAllLines((Join-Path $scratch 'remove-staged'), $removeStaged, $utf8)
        [IO.File]::WriteAllLines((Join-Path $scratch 'remove-working'), $removeWorking, $utf8)
        if (!$savedTree) {
            $headTree = G rev-parse "$head^{tree}"
            $parents = @('-p', $head)
            if ($stagedTree -cne $headTree -and $stagedTree -cne $workingTree) {
                $stagedCommit = G commit-tree $stagedTree -p $head -m 'The staged estate before the return'
                $parents += '-p', $stagedCommit
            }
            $snapshot = G commit-tree $workingTree @parents -m 'The estate as it stood before the return'
            G branch '--' $savedBranch $snapshot
        }
        Write-Output "Saved Git branch: $savedBranch"
        while (--$number -gt 1) { Write-Output "Saved Git branch: $savedBranch-$number" }
        if ($savedIgnored.Count) {
            Write-Output "Git ignores these files. $savedBranch holds them now, so look at them before you push it:"
            Write-Output ($savedIgnored | Sort-Object -Unique -CaseSensitive)
        }
        $stayingFiles = @($staying | Where-Object { $_ -cmatch '^(records|estate)/' } | Sort-Object)
        if ($stayingFiles.Count) {
            Write-Output 'Git ignores these files too. They are older than the upgrade and stay in place:'
            Write-Output $stayingFiles
        }
        """;

    // Restoring from an empty tree removes the listed files alone. The temporary index of the working tree lets Git remove
    // working files that the real index does not track. Files are put back last, for a name that changed only in case.
    // Without the option, Git finds no path of a file in the real index that is marked with skip-worktree, and stops half way.
    private static string CommitGitReturn(bool windows) =>
        windows
            ? """
                $oldIndex = $env:GIT_INDEX_FILE
                function Use-ReturnIndex($path) { if ($path) { $env:GIT_INDEX_FILE = $path } else { Remove-Item Env:GIT_INDEX_FILE -ErrorAction Ignore } }
                try {
                    Use-ReturnIndex $returnIndex
                    G read-tree --empty
                    $empty = G write-tree
                    G read-tree $head
                    if ($removeCommitted.Count) { G restore "--source=$empty" --staged "--pathspec-from-file=$(Join-Path $scratch 'remove-committed')" }
                    if ($putBack.Count) { G restore "--source=$before" --staged "--pathspec-from-file=$(Join-Path $scratch 'put-back')" }
                    $tree = G write-tree
                    Use-ReturnIndex (Join-Path $scratch 'working-index')
                    if ($removeWorking.Count) { G restore "--source=$empty" --staged --worktree "--pathspec-from-file=$(Join-Path $scratch 'remove-working')" }
                } finally { Use-ReturnIndex $oldIndex }
                if ($removeStaged.Count) { G restore --ignore-skip-worktree-bits "--source=$empty" --staged "--pathspec-from-file=$(Join-Path $scratch 'remove-staged')" }
                if ($putBack.Count) { G restore --ignore-skip-worktree-bits "--source=$before" --staged --worktree "--pathspec-from-file=$(Join-Path $scratch 'put-back')" }
                $commit = G commit-tree $tree -p $head -m $mark
                G update-ref -m $mark HEAD $commit $head
                Remove-Item -LiteralPath $scratch -Recurse -ErrorAction Stop
                """
            : """
                empty=$(export GIT_INDEX_FILE="$scratch/empty-index"; G read-tree --empty && G write-tree) || exit
                tree=$(
                    export GIT_INDEX_FILE="$scratch/index"
                    G read-tree "$head" &&
                    { ! test -s "$scratch/remove-committed" || G restore --source="$empty" --staged --pathspec-from-file="$scratch/remove-committed"; } &&
                    { ! test -s "$scratch/put-back" || G restore --source="$before" --staged --pathspec-from-file="$scratch/put-back"; } &&
                    G write-tree
                ) || exit
                if test -s "$scratch/remove-working"; then
                    (export GIT_INDEX_FILE="$scratch/working-index"; G restore --source="$empty" --staged --worktree --pathspec-from-file="$scratch/remove-working") || exit
                fi
                if test -s "$scratch/remove-staged"; then G restore --ignore-skip-worktree-bits --source="$empty" --staged --pathspec-from-file="$scratch/remove-staged" || exit; fi
                if test -s "$scratch/put-back"; then G restore --ignore-skip-worktree-bits --source="$before" --staged --worktree --pathspec-from-file="$scratch/put-back" || exit; fi
                commit=$(G commit-tree "$tree" -p "$head" -m "$mark") && G update-ref -m "$mark" HEAD "$commit" "$head" || exit
                """;

    private static string RestoreWantedRecord(string git, bool windows) =>
        windows
            ? $$"""
                $ErrorActionPreference = 'Stop'
                {{GitCommand(git, windows)}}
                $savedBranch = Read-Host 'Saved Git branch, or commit'
                $wanted = Read-Host 'Estate-relative record path'
                $page = Read-Host 'Estate-relative generated page path, or Enter'
                {{RefuseSparseCheckout(git, windows)}}
                $source = if ($savedBranch -cmatch '^[0-9a-f]+$') { $savedBranch } else { "refs/heads/$savedBranch" }
                $paths = @($wanted)
                if ($page) { $paths += $page }
                $repositoryRoot = G rev-parse --show-toplevel
                $prefix = G rev-parse --show-prefix
                $estateRoot = Join-Path $repositoryRoot "$prefix."
                {{WindowsReturnPathGuard}}
                foreach ($name in $paths) {
                    if (!$name -or $name -match '[:\\"\x00-\x1f\x7f]') { throw "Unsafe estate path: $name" }
                    foreach ($part in $name.Split('/')) {
                        if (!$part -or $part -ieq '.git' -or $part.TrimEnd([char[]]' .') -cne $part) { throw "Unsafe estate path: $name" }
                    }
                    GuardReturnPath $name
                    # git status does not show a change in a file that is marked with skip-worktree or assume-unchanged.
                    if (Test-Path -LiteralPath (Join-Path $estateRoot $name) -PathType Leaf) {
                        $present = G hash-object '--' $name
                        $indexed = G ls-files --stage '--' $name
                        if ($indexed -and $indexed -notlike "* $present *") { throw "Copy the changes to $name aside before restoring it." }
                    }
                }
                $changes = G status --porcelain --ignored --untracked-files=all '--' @paths
                if ($changes) { throw 'Copy changes to the selected files aside before restoring them.' }
                G restore --ignore-skip-worktree-bits "--source=$source" --staged --worktree '--' @paths
                """
            : $$"""
                set -e
                (
                    {{GitCommand(git, windows)}}
                    printf '%s\n' 'Saved Git branch, or commit:'
                    IFS= read -r savedBranch || exit
                    printf '%s\n' 'Estate-relative record path:'
                    IFS= read -r wanted || exit
                    printf '%s\n' 'Estate-relative generated page path, or Enter:'
                    IFS= read -r page || exit
                    {{RefuseSparseCheckout(git, windows)}}
                    case "$savedBranch" in ''|*[!0-9a-f]*) source="refs/heads/$savedBranch" ;; *) source="$savedBranch" ;; esac
                    repositoryRoot=$(G rev-parse --show-toplevel)
                    prefix=$(G rev-parse --show-prefix)
                    estateRoot="$repositoryRoot/$prefix."
                    {{ShellReturnPathGuard}}
                    set -- "$wanted"
                    if test -n "$page"; then set -- "$@" "$page"; fi
                    for name do
                        case "/$name/" in *//*|*/./*|*/../*|*/.[gG][iI][tT]/*|*'\'*|*:*) printf 'Unsafe estate path: %s\n' "$name" >&2; exit 1 ;; esac
                        GuardReturnPath "$name" || exit
                        # git status does not show a change in a file that is marked with skip-worktree or assume-unchanged.
                        if test -f "$estateRoot/$name"; then
                            present=$(G hash-object -- "$name") && indexed=$(G ls-files --stage -- "$name") || exit
                            case "$indexed" in
                                ''|*" $present "*) ;;
                                *) printf 'Copy the changes to %s aside before restoring it.\n' "$name" >&2; exit 1 ;;
                            esac
                        fi
                    done
                    changes=$(G status --porcelain --ignored --untracked-files=all -- "$@") || exit
                    if test -n "$changes"; then printf '%s\n' 'Copy changes to the selected files aside before restoring them.' >&2; exit 1; fi
                    G restore --ignore-skip-worktree-bits --source="$source" --staged --worktree -- "$@"
                )
                """;

    // Every record that a commit added since the one before the upgrade: also one that was deleted again, and one on another branch, in
    // the stash or in a commit that only a reflog names. The first commit that is found holds the record's bytes.
    private static string RecordsInCommits(string before, bool windows) =>
        " --full-history --root --no-follow --no-renames --diff-merges=separate --diff-filter=AM --name-only --relative "
            + ReturnQuote("--format=commit %H", windows) + " " + ReturnQuote("^" + before, windows) + (windows ? " '--' records" : " -- records");

    private static string RestoreSiblingRecords(string git, string before, bool windows) =>
        windows
            ? $$"""
                $ErrorActionPreference = 'Stop'
                {{GitCommand(git, windows)}}
                $point = Read-Host 'Restore point directory'
                {{RefuseSparseCheckout(git, windows)}}
                $id = Split-Path $point -Leaf
                $savedRef = "refs/heads/vericairn-after-upgrade-$id"
                $returnGit = {{ReturnQuote(git, windows)}}
                $mark = "Returned from restore point $id"
                $returned = G log --format='%H %s' --fixed-strings "--grep=$mark" HEAD |
                    Where-Object { ($_ -split ' ', 2)[1] -ceq $mark } | Select-Object -First 1
                if (!$returned) { throw 'Run the return before recovering records.' }
                $returned = ($returned -split ' ', 2)[0]
                $tip = Read-Host 'Sibling branch tip, or Enter to list the saved records'
                $eligible = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                if ($tip) {
                    $fork = Read-Host 'Commit where the sibling branch began'
                    if (!$fork) { throw 'Enter the sibling branch fork commit.' }
                    $tip = G rev-parse --verify --end-of-options "$tip^{commit}"
                    $fork = G rev-parse --verify --end-of-options "$fork^{commit}"
                    G merge-base --is-ancestor $fork $tip
                    foreach ($name in (G diff --relative --name-only --no-renames --diff-filter=A $fork $tip '--' records)) {
                        [void]$eligible.Add($name)
                    }
                }
                $estateRoot = Join-Path (G rev-parse --show-toplevel) "$(G rev-parse --show-prefix)."
                {{WindowsReturnPathGuard}}
                $savedRefs = @(G for-each-ref '--format=%(refname)' $savedRef "$savedRef-[0-9]*")
                if (!$savedRefs.Count) { throw 'The saved Git branch of this restore point is missing.' }
                $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                $restores = [Collections.Generic.List[object]]::new()
                foreach ($savedRef in $savedRefs) {
                    $savedBranch = $savedRef.Substring('refs/heads/'.Length)
                    $pages = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                    foreach ($line in (G grep -h -a -e '^[[:space:]]*.path.[[:space:]]*:' $savedRef '--' records/document-revision)) {
                        if ($line -cmatch '^\s*"path"\s*:\s*(?<page>".*"),?\s*$') { [void]$pages.Add((ConvertFrom-Json -InputObject "{`"path`":$($Matches.page)}").path) }
                    }
                    $selected = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                    foreach ($line in (G diff --relative --raw --no-abbrev --no-renames --diff-filter=AM $returned $savedRef)) {
                        $fields, $name = $line -split "`t", 2
                        $fields = $fields -split ' '
                        if ($name.StartsWith('records/', [StringComparison]::Ordinal)) {
                            if ($fields[4] -cne 'A' -or !$seen.Add($name)) { continue }
                            if ($eligible.Contains($name)) { [void]$selected.Add($name) }
                            else { Write-Output "Left on $savedBranch. To recover by name: $name" }
                        } elseif ($pages.Contains($name) -and $seen.Add($fields[3] + $name)) {
                            Write-Output "Left on $savedBranch. To bring back the page $name, copy aside any version of it that you want to keep, then run:"
                            Write-Output ("    $returnGit restore --source=$savedRef --staged --worktree '--' '" + ($name -replace "(['\u2018-\u201B])", '$1$1') + "'")
                        }
                    }
                    if (!$selected.Count) { continue }
                    $registers = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
                    foreach ($name in (G grep -l -a -E {{RegisterHeaderArguments(windows)}} $savedRef '--' docs/registers)) {
                        [void]$registers.Add($name)
                    }
                    $paths = [Collections.Generic.List[string]]::new()
                    $paths.AddRange($selected)
                    foreach ($line in (G grep -a -e '^Source: \[' $savedRef '--' docs/registers)) {
                        if ($line -cmatch '^(?<page>.*):Source: \[.*\]\(\.\./\.\./\.\./\.\./(?<record>records/[^)]+)\) at sha256:[0-9a-f]+\.$' -and
                            $registers.Contains($Matches.page) -and $selected.Contains($Matches.record)) {
                            $paths.Add($Matches.page.Substring($savedRef.Length + 1))
                        }
                    }
                    foreach ($name in $paths) {
                        if ($name -match '[:\\"\x00-\x1f\x7f]') { throw "Cannot recover path automatically: $name. Recover it manually from $savedBranch." }
                        foreach ($part in $name.Split('/')) {
                            if (!$part -or $part -ieq '.git' -or $part.TrimEnd([char[]]' .') -cne $part) { throw "Unsafe estate path: $name" }
                        }
                        GuardReturnPath $name
                        $entry = @(G ls-tree -r $savedRef '--' $name)
                        if ($entry.Count -ne 1 -or $entry[0] -cnotmatch '^100(644|755) blob [0-9a-f]+\t' -or
                            !$entry[0].EndsWith(([string][char]9 + $name), [StringComparison]::Ordinal)) {
                            throw "The saved path $name is not a regular file. Recover it manually from $savedBranch."
                        }
                        if (G status --porcelain --ignored --untracked-files=all '--' $name) { throw "Copy changes to $name aside before restoring it." }
                        if (G diff --name-only $returned HEAD '--' $name) { throw "The returned path $name has since changed. Recover it manually from $savedBranch." }
                    }
                    $restores.Add(@($savedRef, $paths))
                }
                foreach ($name in (G ls-files '--' records)) { [void]$seen.Add($name) }
                foreach ($from in 'HEAD', '--all', '--reflog') {
                    foreach ($line in (G log $from{{RecordsInCommits(before, windows)}})) {
                        if ($line.StartsWith('commit ', [StringComparison]::Ordinal)) { $commit = $line.Substring(7) }
                        elseif ($line -and $seen.Add($line)) { Write-Output "Left in commit $commit. To recover by name: $line" }
                    }
                }
                # Git names the checkout of a submodule or of a separate Git folder by its Git folder. This checkout is not another one.
                $common = G rev-parse --path-format=absolute --git-common-dir
                $worktrees = [Collections.Generic.List[string]]::new()
                foreach ($line in (G worktree list --porcelain)) {
                    if ($line.StartsWith('worktree ', [StringComparison]::Ordinal)) { $worktrees.Add($line.Substring(9)) }
                    elseif ($line -ceq 'bare') { $worktrees[$worktrees.Count - 1] = '' }
                }
                if ((G rev-parse --path-format=absolute --git-dir) -ceq $common) { $worktrees[0] = '' }
                $worktree = G rev-parse --show-toplevel
                foreach ($other in $worktrees) {
                    if (!$other -or $other -ieq $worktree) { continue }
                    $state = if ($other -ceq $common) { ', known by its Git folder alone' }
                        elseif (Test-Path -LiteralPath $other -PathType Container) { '' } else { ', which cannot be reached' }
                    Write-Output "Another worktree${state}: $other. A record that is not committed there stays there. Look for it there."
                }
                # Every selected path is checked before the first is restored.
                foreach ($restore in $restores) {
                    $list = Join-Path $point ("return-siblings." + [Guid]::NewGuid())
                    try {
                        [IO.File]::WriteAllLines($list, $restore[1], [Text.UTF8Encoding]::new($false))
                        G restore "--source=$($restore[0])" --staged --worktree "--pathspec-from-file=$list"
                    } finally {
                        Remove-Item -LiteralPath $list -ErrorAction SilentlyContinue
                    }
                }
                """
            : $$"""
                set -e
                (
                    export LC_ALL=C
                    {{GitCommand(git, windows)}}
                    printf '%s\n' 'Restore point directory:'
                    IFS= read -r point
                    {{RefuseSparseCheckout(git, windows)}}
                    point="${point%/}"
                    id="${point##*/}"
                    savedRef="refs/heads/vericairn-after-upgrade-$id"
                    returnGit={{ReturnQuote(git, windows)}}
                    mark="Returned from restore point $id"
                    commits=$(G log --format='%H %s' --fixed-strings --grep="$mark" HEAD)
                    returned=$(printf '%s\n' "$commits" | awk -v mark="$mark" 'substr($0,index($0," ")+1)==mark {print $1; exit}')
                    if test -z "$returned"; then printf '%s\n' 'Run the return before recovering records.' >&2; exit 1; fi
                    scratch=$(mktemp -d "$point/return-siblings.XXXXXXXX")
                    trap 'rm -r -- "$scratch"' EXIT
                    G for-each-ref --format='%(refname)' "$savedRef" "$savedRef-[0-9]*" > "$scratch/refs"
                    if ! test -s "$scratch/refs"; then printf '%s\n' 'The saved Git branch of this restore point is missing.' >&2; exit 1; fi
                    printf '%s\n' 'Sibling branch tip, or Enter to list the saved records:'
                    IFS= read -r tip
                    : > "$scratch/eligible"
                    if test -n "$tip"; then
                        printf '%s\n' 'Commit where the sibling branch began:'
                        IFS= read -r fork
                        if test -z "$fork"; then printf '%s\n' 'Enter the sibling branch fork commit.' >&2; exit 1; fi
                        tip=$(G rev-parse --verify --end-of-options "$tip^{commit}")
                        fork=$(G rev-parse --verify --end-of-options "$fork^{commit}")
                        G merge-base --is-ancestor "$fork" "$tip"
                        G diff --relative --name-only --no-renames --diff-filter=A "$fork" "$tip" -- records > "$scratch/eligible"
                    fi
                    repositoryRoot=$(G rev-parse --show-toplevel)
                    prefix=$(G rev-parse --show-prefix)
                    estateRoot="$repositoryRoot/$prefix."
                    {{ShellReturnPathGuard}}
                    tab=$(printf '\t')
                    : > "$scratch/seen"
                    while IFS= read -r savedRef; do
                        savedBranch="${savedRef#refs/heads/}"
                        G diff --relative --raw --no-abbrev --no-renames --diff-filter=AM "$returned" "$savedRef" > "$scratch/left"
                        G grep -h -a -e '^[[:space:]]*"path"[[:space:]]*:' "$savedRef" -- records/document-revision > "$scratch/revisions" || test "$?" -eq 1
                        sed -n 's/^[[:space:]]*"path"[[:space:]]*:[[:space:]]*"\([^"\\]*\)"[,]\{0,1\}[[:space:]]*$/\1/p' "$scratch/revisions" > "$scratch/pages"
                        : > "$scratch/selected"
                        RETURN_RECOVERY="$scratch" RETURN_GIT="$returnGit" awk -v ref="$savedRef" -v branch="$savedBranch" '
                            FILENAME==ARGV[1] {seen[$0]=1; next}
                            FILENAME==ARGV[2] {eligible[$0]=1; next}
                            FILENAME==ARGV[3] {pages[$0]=1; next}
                            {
                                tab=index($0,"\t")
                                path=substr($0,tab+1)
                                split(substr($0,1,tab-1),field," ")
                                record=path ~ /^records\//
                                if (record ? field[5]!="A" : !(path in pages)) next
                                key=record ? path : field[4] path
                                if (key in seen) next
                                print key >> (ENVIRON["RETURN_RECOVERY"] "/seen")
                                if (!record) {
                                    print "Left on " branch ". To bring back the page " path ", copy aside any version of it that you want to keep, then run:"
                                    quoted=path
                                    gsub("\047","\047\"\047\"\047",quoted)
                                    print "    " ENVIRON["RETURN_GIT"] " restore --source=" ref " --staged --worktree -- \047" quoted "\047"
                                } else if (path in eligible) print path >> (ENVIRON["RETURN_RECOVERY"] "/selected")
                                else print "Left on " branch ". To recover by name: " path
                            }
                        ' "$scratch/seen" "$scratch/eligible" "$scratch/pages" "$scratch/left"
                        paths="$scratch/$savedBranch"
                        cp "$scratch/selected" "$paths"
                        if ! test -s "$paths"; then continue; fi
                        G grep -l -a -E {{RegisterHeaderArguments(windows)}} "$savedRef" -- docs/registers > "$scratch/generated" || test "$?" -eq 1
                        G grep -a -e '^Source: \[' "$savedRef" -- docs/registers > "$scratch/sources" || test "$?" -eq 1
                        awk '
                            FILENAME==ARGV[1] {selected[$0]=1; next}
                            FILENAME==ARGV[2] {generated[$0]=1; next}
                            {
                                start=index($0, ":Source: [")
                                path=substr($0,1,start-1)
                                if (!(path in generated)) next
                                source=substr($0,start+1)
                                if (!sub(/^.*\]\(\.\.\/\.\.\/\.\.\/\.\.\//,"",source) ||
                                    !sub(/\) at sha256:[0-9a-f]+\.$/,"",source)) next
                                if (source in selected && !seen[path]++) print substr(path,index(path,":")+1)
                            }
                        ' "$scratch/selected" "$scratch/generated" "$scratch/sources" >> "$paths"
                        while IFS= read -r name; do
                            case "/$name/" in
                                *//*|*/./*|*/../*|*/.[gG][iI][tT]/*|*'\'*|*:*|*/\"*|*[.\ ]/*)
                                    printf 'Cannot recover path automatically: %s. Recover it manually from %s.\n' "$name" "$savedBranch" >&2; exit 1 ;;
                            esac
                            GuardReturnPath "$name"
                            entry=$(G ls-tree -r "$savedRef" -- "$name")
                            case "$entry" in
                                '100644 blob '*"$tab$name"|'100755 blob '*"$tab$name") ;;
                                *) printf 'The saved path %s is not a regular file. Recover it manually from %s.\n' "$name" "$savedBranch" >&2; exit 1 ;;
                            esac
                            changes=$(G status --porcelain --ignored --untracked-files=all -- "$name")
                            if test -n "$changes"; then printf 'Copy changes to %s aside before restoring it.\n' "$name" >&2; exit 1; fi
                            changed=$(G diff --name-only "$returned" HEAD -- "$name")
                            if test -n "$changed"; then printf 'The returned path %s has since changed. Recover it manually from %s.\n' "$name" "$savedBranch" >&2; exit 1; fi
                        done < "$paths"
                    done < "$scratch/refs"
                    G ls-files -- records >> "$scratch/seen"
                    for from in HEAD --all --reflog; do G log "$from"{{RecordsInCommits(before, windows)}}; done > "$scratch/commits"
                    awk '
                        FILENAME==ARGV[1] {seen[$0]=1; next}
                        /^commit / {commit=$2; next}
                        $0!="" && !seen[$0]++ {print "Left in commit " commit ". To recover by name: " $0}
                    ' "$scratch/seen" "$scratch/commits"
                    # Git names the checkout of a submodule or of a separate Git folder by its Git folder. This checkout is not another one.
                    common=$(G rev-parse --path-format=absolute --git-common-dir)
                    gitDir=$(G rev-parse --path-format=absolute --git-dir)
                    G worktree list --porcelain > "$scratch/worktrees"
                    awk '/^worktree / {path[++n]=substr($0,10)} /^bare$/ {path[n]=""} END {for (i=1; i<=n; i++) print path[i]}' \
                        "$scratch/worktrees" > "$scratch/others"
                    first=yes
                    while IFS= read -r other; do
                        if test "$first" = yes && test "$gitDir" = "$common"; then other=; fi
                        first=no
                        if test -z "$other" || test "$other" = "$repositoryRoot"; then continue; fi
                        state=
                        if test "$other" = "$common"; then state=', known by its Git folder alone'
                        elif ! test -d "$other"; then state=', which cannot be reached'
                        fi
                        printf 'Another worktree%s: %s. A record that is not committed there stays there. Look for it there.\n' "$state" "$other"
                    done < "$scratch/others"
                    # Every selected path is checked before the first is restored.
                    while IFS= read -r savedRef; do
                        paths="$scratch/${savedRef#refs/heads/}"
                        if test -s "$paths"; then G restore --source="$savedRef" --staged --worktree --pathspec-from-file="$paths"; fi
                    done < "$scratch/refs"
                )
                """;

    // Git restore can unlink an untracked link in the path to a selected file.
    private const string ShellReturnPathGuard = """
        GuardReturnPath() {
            part="$1"
            if test -d "$estateRoot/$part" && ! test -L "$estateRoot/$part"; then
                printf 'File and directory paths conflict: %s and the directory at %s. Move the directory aside before retrying.\n' "$1" "$part" >&2
                return 1
            fi
            while :; do
                full="$estateRoot/$part"
                if test -L "$full" || { test "$part" != "$1" && test -e "$full" && ! test -d "$full"; }; then
                    printf 'The estate path %s is blocked by %s. Move the blocking version aside before retrying.\n' "$1" "$part" >&2
                    return 1
                fi
                case "$part" in */*) part="${part%/*}" ;; *) break ;; esac
            done
        }
        """;

    private const string WindowsReturnPathGuard = """
        function GuardReturnPath($name) {
            $part = $name
            while ($part) {
                $item = Get-Item -LiteralPath (Join-Path $estateRoot $part) -Force -ErrorAction SilentlyContinue
                if ($item -and (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ($part -cne $name -and !$item.PSIsContainer))) {
                    throw "The estate path $name is blocked by $part. Move the blocking version aside before retrying."
                }
                if ($item -and $part -ceq $name -and $item.PSIsContainer) {
                    throw "File and directory paths conflict: $name and the directory at $part. Move the directory aside before retrying."
                }
                $slash = $part.LastIndexOf('/')
                if ($slash -lt 0) { break }
                $part = $part.Substring(0, $slash)
            }
        }
        """;
}
