# CODE-98: A pre-push guard for registered and managed clones

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, `sources clone` installs the pre-push guard. Install it in a
> further matching checkout with `changes guard --install <path>`. An existing
> hook requires `--keep-existing`. On Windows, Git checks `pre-push` first and
> falls back to `pre-push.exe`. The installer can retain an executable regular
> hook when the backup name is free. After the guard passes, it runs the
> verified saved copy with Git's arguments and replays the exact bytes of
> Git's standard input through a pipe. The hook sees the saved copy's path as
> its own name. Removing the guard restores the original hook name and bytes.
>
> The kept hook receives the exported environment from the shim's first command,
> carried in an anonymous pipe and process memory for that invocation. It keeps
> the original presence and value of the Windows argument conversion setting,
> including an empty value. The override applies only to the guard launcher.
> Launcher and transport variables are excluded from the kept hook's environment.
>
> Shell startup can set `PWD` and `SHLVL` on macOS, and `PWD` on Linux with
> `SHLVL` also set when `/bin/sh` is Bash. In Git for Windows, shell startup
> can set `PWD`, `SHLVL`, and `TERM`, and the shell runtime can supply
> `MSYSTEM`, `SYSTEMROOT`, and `WINDIR`. It can normalize `PATH`, `HOME`,
> `LD_LIBRARY_PATH`, `TMPDIR`, `TMP`, and `TEMP`. The interpreter used to
> start a kept Windows script can make the same startup changes.
>
> For already exported shell-owned entries, dash also initializes `IFS`,
> `OPTIND` and `PPID`. Bash can initialize or clear `BASH`, `BASHOPTS`,
> `BASH_VERSION`, `BASH_VERSINFO`, `BASH_SUBSHELL`, `BASH_COMMAND`,
> `COMP_WORDBREAKS`, `HISTCMD`, `IFS`, `LINENO`, `OLDPWD`, `OPTERR`,
> `OPTIND`, `POSIXLY_CORRECT`, `PPID`, `PS1`, `PS2`, `RANDOM` and
> `SHELLOPTS`.
>
> `doctor` reports coverage for registered and additional clones. A first
> enrollment stays pending until the shim is published and verified. For a
> path-only registration, rerun `sources clone <recorded-path> --resource
> <resource-id>` at the recorded root to verify and enroll it. Rerun an interrupted
> enrollment with the same checkout, resource, and options. If a staging file's
> identity was never saved, the retry uses a fresh name and leaves the unverified
> entry for manual recovery. `doctor --repair-guard` updates a verified shim with
> a stale launcher or a recognized prior contract. Unrecognized older formats
> require manual recovery.
>
> Use `changes guard --remove <path>` with the recorded clone root or a verified
> system alias. Removal refuses ambiguous parent components and verifies the
> checkout and its Git administration before restoring a saved hook. Doctor
> reports an absent clone and its inventory entry stays tracked. The clone must
> be present at the recorded root for removal. Redirected or unreadable entries
> and entries with a stranded backup stay tracked for recovery. Retrying after
> restoration finishes the inventory update.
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
