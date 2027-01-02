// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    internal const string DirtyUpgradeWarning = "The working tree has uncommitted changes. The return keeps them on the saved branch. Commit or stash your own work before upgrading if you want to keep it apart from the upgrade.";

    internal const string UncheckedUpgradeWarning = "The working tree could not be checked for uncommitted changes. The return keeps any such changes on the saved branch.";

    // The command line gives this before an upgrade writes. It says nothing where no commit is found, because the upgrade then
    // names none, or refuses with its own reason.
    internal static string? EarlyUpgradeWarning(ISourceAdapter git, string root)
    {
        try
        {
            return git.Inspect(root).Clean ? null : DirtyUpgradeWarning;
        }
        catch (ProviderRefusedException)
        {
            return git is ISourceHeadFiles committed && committed.ReadFilesAtHead(root, [EstateLayout.ManifestPath])?.Commit is not null
                ? UncheckedUpgradeWarning : null;
        }
    }

    // The applied response adds the restore point's identity to the same instructions the check showed.
    internal UpgradeReturn ReturnOf(UpgradeReadability readability, string? repositoryCommit, bool? repositoryClean,
        IReadOnlyList<string> legacyEstateFiles, bool windows)
    {
        string previousPin = readability.PreviousPin;
        bool localOnly = session.Manifest.Profile != "repository-synced";
        string root = ReturnQuote(session.Root, windows);
        string clone = ReturnQuote(Path.GetDirectoryName(session.Live.Path)!, windows);
        string git = $"git -C {root} -c core.autocrlf=false --literal-pathspecs";
        var steps = new List<string>();
        void Step(string text, string? command = null) =>
            steps.Add(command is null ? text : text + "\n    " + command.Replace("\n", "\n    ", StringComparison.Ordinal));

        Step($"Applying records a restore point before it writes anything. {(repositoryCommit is null
            ? "The point names no repository commit."
            : $"The point names pre-upgrade commit {repositoryCommit}.")}"
            + (repositoryClean switch
            {
                false => " " + DirtyUpgradeWarning,
                null when repositoryCommit is not null => " " + UncheckedUpgradeWarning,
                _ => string.Empty,
            }));
        string setup = SelectReturnPoint(root, windows);
        if (repositoryCommit is not null)
            setup += "\n" + GitReturnSetup(git, repositoryCommit, windows);
        Step($"Stop the runtime with the estate's own bootstrap when it is present. Close other writers and let in-flight commands finish. From the estate folder {root}, run the return blocks together as one {(windows ? "PowerShell" : "shell")} script. Enter the restore point directory named in the applied output. Keep the point and its after-upgrade folder until you have checked the returned estate and retained records.",
            setup + "\n" + StopReturnRuntime(windows, localOnly));

        if (!localOnly && repositoryCommit is null)
            Step($"This repository-synced estate's restore point has no repository commit. Preserve the entire current working tree, including uncommitted work, in a separate copy before proceeding. Use your repository history or a complete pre-upgrade estate folder backup to return {EstateLayout.ManifestPath}, the records, and the files the upgrade rewrote to their exact pre-upgrade state. Stop here if you cannot identify and recover that state.");

        string legacyNames = string.Join(windows ? ", " : " ", legacyEstateFiles.Select(path => ReturnQuote(path, windows)));
        Step("Check that every listed copy is present before moving any live file." + (localOnly
            ? " If the point has no estate file inventory, enter the root of the complete pre-upgrade estate backup with the exact manifest."
            : ""), PreflightReturnCopies(clone, legacyNames, windows, localOnly));

        if (repositoryCommit is not null)
            Step("Save the current repository on one branch through a temporary index. It holds every file Git does not ignore. It also holds the records, the estate folder's files and the estate's pages that Git ignores and that are newer than the upgrade, and the output names them. Look at it before pushing it. If staging had its own version, it is in the saved commit's second parent. Run git show <branch>^2:./<estate-relative path> to see that version. After an interruption, the steps reuse that branch. If records or other estate files were committed since, the steps stop before they change anything, name them, and print the command that saves them on a second branch. Run it, then run the steps again.",
                PrepareGitReturn(git, windows));

        Step("Move the present local state, including the event journal and database companions, to after-upgrade before copying anything back." + (localOnly
            ? " The folder also holds the replaced estate files. This is where the records written since the upgrade are kept."
            : ""), MoveReturnFiles(windows, localOnly));
        Step("Put back the exported local state, except the event journal and its sidecars. The earlier runtime starts a fresh journal, and clients with old cursors must refresh their view."
            + (!localOnly ? " A repository-synced estate with no exported live store rebuilds it from its records." : " Put back the saved estate files in the same step.")
            + " A retry skips completed copies. If an unfinished copy finds a different file in place, move that version aside before retrying. Move live.db and its companions together.",
            CopyReturnFiles(windows, localOnly));

        if (repositoryCommit is not null)
            Step("Restore the records, estate folder, generated registers and pages named by document revisions from the pre-upgrade commit. Commit those paths alone, with a mark naming this restore point.",
                CommitGitReturn(windows));

        if (session.Manifest.Mode == "release")
        {
            Step($"Run the previous release. The bootstrap reads the restored manifest and starts {previousPin}.",
                windows
                    ? $"Set-Location -LiteralPath {root} -ErrorAction Stop\n& .\\bootstrap.ps1 runtime start"
                        + "\nif ($LASTEXITCODE -ne 0) { throw 'Could not start the previous release' }"
                    : $"cd {root} && ./bootstrap runtime start");
        }
        else
        {
            Step($"Run the previous build, {previousPin}, from the source commit in the restored manifest. Enter the full path to that build's executable.",
                windows
                    ? $"$previous = Read-Host 'Previous vericairn executable'\n& $previous --estate {root} runtime start"
                        + "\nif ($LASTEXITCODE -ne 0) { throw 'Could not start the previous build' }"
                    : $"printf '%s\\n' 'Previous vericairn executable:'\nIFS= read -r previous\n\"$previous\" --estate {root} runtime start");
        }

        string retained = localOnly ? "in the saved live.db and objects.db in after-upgrade"
            : repositoryCommit is null ? "in the separate copy of the repository's current working tree and history"
            : "on the saved Git branch, on the second branch if a repeat had you make one, or in the commit that the list below names";
        Step(readability.Readability switch
        {
            UpgradeReadability.Readable => $"The readability check covers the upgrade itself. Records written afterward stay {retained}. A record can be carried back only if {previousPin} reads its format and kind and all dependencies are available in the returned estate.",
            UpgradeReadability.OneWay => $"This upgrade is one-way ({string.Join("; ", readability.Reasons)}). Records written afterward stay {retained}. Leave newer formats and kinds that {previousPin} cannot read there.",
            _ => $"Whether {previousPin} reads the estate after the upgrade could not be confirmed ({string.Join("; ", readability.Reasons)}). Records written afterward stay {retained}. Check compatibility with that build before bringing anything back.",
        });

        if (repositoryCommit is not null)
        {
            Step($"Optional recovery. From the estate folder {root}, run this separately to bring back one wanted record with its generated page, if it has one. Enter the branch or the commit that the list below names, and paths relative to that folder. Run the earlier release's estate check before committing. Leave any record that it cannot read where it is.",
                RestoreWantedRecord(git, windows));
            Step($"Optional recovery. From the estate folder {root}, run this separately to bring back wanted records from sibling branches. Enter the sibling tip and the commit where it branched. Press Enter at the tip prompt to list what is available. The list covers every branch the return saved. It also names each record that only another commit of this repository has held since the upgrade, such as one that was deleted again, one on another branch or one in the stash. To recover a record from it, enter its branch or commit and its path in the one-record step. A page that stays on a saved branch is listed with the command that brings it back. The list names the repository's other worktrees and does not look into them. A record that is not committed there stays there, as in another clone. The list cannot find a commit that Git has cleaned away or that nothing names any more, such as a dropped stash. Run the earlier release's estate check before committing.",
                RestoreSiblingRecords(git, repositoryCommit, windows));
        }

        return new UpgradeReturn(previousPin, readability.Readability, readability.Reasons, steps);
    }

    // The warning is best-effort. A working-tree read cannot invalidate the independently verified pin.
    private UpgradeRepository RestoreRepository(string commit)
    {
        try
        {
            RepositoryObservation? observed = Providers.Source("git")?.Inspect(session.Root);
            return new UpgradeRepository(commit, observed is not null && observed.Commit == commit ? observed.Clean : null);
        }
        catch (ProviderRefusedException)
        {
            return new UpgradeRepository(commit, null);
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
