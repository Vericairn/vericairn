# CODE-98: A pre-push guard for registered and managed clones

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, `sources clone` installs the pre-push guard. Install it in a further
> matching checkout with `changes guard --install <path>`. If the existing hook
> is an executable regular file and the backup name is free, `--keep-existing`
> runs the verified saved copy of the script or native hook after the guard
> passes, with Git's arguments and the exact bytes of Git's standard input
> replayed through a pipe. It receives the launcher environment, with the
> shim's incoming Windows argument conversion setting restored. Shell
> initialization can change inherited entries before the shim runs. The hook
> sees the saved copy's path as its own name. Adapt hooks that depend on their
> own name or location. `doctor` reports coverage for registered and additional
> clones. For a path-only registration, rerun
> `sources clone <recorded-path> --resource <resource-id>` at the recorded root
> to verify and enroll it. Rerun an interrupted enrollment with the same
> checkout, resource, and options to finish registration. If a staging file's
> identity was never saved, the retry uses a fresh name and leaves the unverified
> entry for manual recovery. `doctor --repair-guard`
> updates a verified shim with a stale launcher or a recognized prior contract.
> Unrecognized older formats require manual recovery. Use
> `changes guard --remove <path>` with the recorded clone root or a verified
> system alias. Removal refuses ambiguous parent components and verifies the
> checkout and its Git administration before restoring a saved hook. An absent
> additional clone stays tracked. Use `--remove <path> --inventory-only` to
> forget an absent additional clone with no pending removal. This verifies
> nothing about the former checkout or hook. Redirected or unreadable entries
> and entries with a stranded backup stay tracked for
> recovery. Retrying after restoration finishes the inventory update. A
> checked push from a linked worktree requires the registered clone's executable
> guard to be effective there and bound to the estate and repository.
> See [The pre-push guard](changes.md#the-pre-push-guard-097).

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-98 adds `workspace.guard-changed` to the run signals in API version 1.
> The warning records that the worker could not verify the workspace guard,
> effective hooks path, and Git administration at settlement. A record containing this signal requires
> a 0.9.7 or later reader.
