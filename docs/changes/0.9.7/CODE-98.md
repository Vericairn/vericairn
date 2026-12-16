# CODE-98: A pre-push guard for registered and managed clones

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, `sources clone` installs the pre-push guard. Install it in a
> further matching checkout with `changes guard --install <path>`. An existing
> hook requires `--keep-existing`. On Windows, Git checks `pre-push` first and
> falls back to `pre-push.exe`. The installer can retain an executable regular
> hook when the backup name is free. After the guard passes, it runs the
> verified saved copy with the arguments received by the shim and supplies
> its standard input through a pipe. Git for Windows' shell parses those
> arguments before the guard captures them.
>
> On Unix the guard stages the verified snapshot in the temporary directory
> when it allows writing and execution, or in the hooks directory when the
> temporary location is unusable. The push stops and doctor reports the
> condition if neither location can hold an executable snapshot. The guard
> creates and verifies an owner-only snapshot directory. Replacing the
> snapshot after verification requires the same account, outside the guard's
> protection just like editing the shim or launcher. Cleanup failure leaves
> a diagnostic and preserves the hook's exit status. A later guard run or
> doctor removes leftover directories it verifies as its own. Unix
> installation refuses checkouts with group or wider Git sharing or
> group-writable or world-writable Git administration or hooks directories.
> Doctor reports that condition for known clones.
>
> The hook sees the saved copy's path as its own name. Adapt hooks that depend
> on their own name or location. Removing the guard restores the original
> hook name and bytes.
>
> The kept hook receives the exported environment captured at the shim's first
> command. The snapshot stays in an anonymous pipe and process memory for that
> invocation. On Unix, the guard passes the captured entries byte for byte at
> process start.
> On Windows the guard supplies the captured entries as a Unicode environment
> block, retaining case-distinct names and their values. The hook
> receives the original presence and value of the Windows argument conversion
> setting, including an empty value. The override applies only to the guard
> launcher. Launcher and transport variables are excluded.
>
> Shell startup can set `PWD` and `SHLVL` on macOS, and `PWD` on Linux with
> `SHLVL` also set when `/bin/sh` is Bash. In Git for Windows, shell startup
> can set `PWD`, `SHLVL`, and `TERM`, and the shell runtime can supply
> `MSYSTEM`, `SYSTEMROOT`, and `WINDIR`. MSYS can convert path values in
> `PATH`, `ORIGINAL_PATH`, `HOME`, `SHELL`, `LD_LIBRARY_PATH`, `TMPDIR`,
> `TMP`, and `TEMP`. It can normalize the spelling of `COMMONPROGRAMFILES`,
> `COMSPEC`, `MSYSTEM`, `PATH`, `PROGRAMFILES`, `SYSTEMDRIVE`,
> `SYSTEMROOT`, `TEMP`, `TMP`, and `WINDIR` to uppercase. It can represent
> a native drive directory entry named `=X:` as `!X:`. The interpreter
> used to start a kept Windows script can make the same startup changes.
> Its `-c` dispatch also initializes `BASH_EXECUTION_STRING`.
>
> Dash omits exported names that are invalid shell identifiers. For already
> exported shell-owned entries, dash also initializes `IFS`, `OPTIND` and
> `PPID`. Bash can initialize or clear `BASH`, `BASHOPTS`,
> `BASH_VERSION`, `BASH_VERSINFO`, `BASH_SUBSHELL`, `BASH_COMMAND`, `BASH_EXECUTION_STRING`,
> `COMP_WORDBREAKS`, `HISTCMD`, `IFS`, `LINENO`, `OLDPWD`, `OPTERR`,
> `OPTIND`, `POSIXLY_CORRECT`, `PPID`, `PS1`, `PS2`, `RANDOM` and
> `SHELLOPTS`.
>
> `doctor` reports coverage for registered and additional clones. A first
> enrollment stays pending until the shim is published and verified. For a
> path-only registration, rerun `sources clone <recorded-path> --resource
> <resource-id>` using the recorded path. To recover a displaced previous
> registration, use `changes guard --install <recorded-path> --repository
> <resource-id>` as directed by doctor. Both routes can migrate an older path
> inside a checkout to its containing root after verifying the working tree,
> its Git administration, and its original resource revision. Rerun an
> interrupted enrollment with the original options. After a
> source-resource revision, doctor gives the current-resource retry once it
> verifies the checkout and the original and current provenance. Resolve any
> verification failures before retrying. If a staging file's identity was never
> saved, the retry uses a fresh name and leaves the unverified entry for manual
> recovery. A retry also refreshes the verified shim if the launcher moved.
> `doctor --repair-guard` updates a verified shim with a stale launcher or a
> recognized prior contract. Unrecognized older formats require manual recovery.
>
> Use `changes guard --remove <path>` with the recorded clone root or a verified
> system alias. Removal refuses ambiguous parent components and verifies the
> checkout and its Git administration before restoring a saved hook. Doctor
> reports an absent clone and its inventory entry stays tracked. The clone must
> be present at the recorded root for removal. Redirected or unreadable entries
> and entries with a stranded backup stay tracked for recovery. After
> restoration, removal verifies the checkout and Git administration again
> before clearing the inventory. Return a moved checkout to its recorded root
> to retry.
>
> Reusing an older worker workspace refuses a foreign active hook, including
> `pre-push.exe` on Windows. Retrying an interrupted preparation recovers the
> worker's own configuration lock and preserves the workspace files.
>
> A checked push from a linked worktree requires the registered clone's
> executable guard of the current contract, with a runnable installed command.
> The runtime checks the registration and effective hook before the scan and
> again in the prepared transport handoff before recording dispatch.
> See [The pre-push guard](changes.md#the-pre-push-guard-097).

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-98 adds `workspace.guard-changed` to the run signals in API version 1.
> The warning records that the worker could not verify the workspace guard,
> effective hooks path, and Git administration at settlement. A record containing this signal requires
> a 0.9.7 or later reader.
