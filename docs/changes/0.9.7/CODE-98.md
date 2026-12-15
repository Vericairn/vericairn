# CODE-98: A pre-push guard for registered and managed clones

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, `sources clone` installs the pre-push guard. Install it in a further
> matching checkout with `changes guard --install <path>`. If the existing hook
> is an executable regular file and the backup name is free, `--keep-existing`
> preserves it and runs it after the guard passes. Retained hooks on macOS and
> Linux require a native executable. `doctor` reports coverage for
> registered and additional clones. `doctor --repair-guard` updates the launcher
> path in a verified shim with the current contract. Older formats require manual
> recovery. Use `changes guard --remove <path>` with the recorded clone root or
> a verified system alias. Removal verifies the checkout and its Git
> administration before restoring a saved hook. It can also clear a missing
> additional clone's inventory entry. Redirected or unreadable entries and
> entries with a stranded backup stay tracked for recovery. A checked push from
> a linked worktree requires the registered clone's
> executable guard to be effective there and bound to the estate and repository.
> See [The pre-push guard](changes.md#the-pre-push-guard-097).

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-98 adds `workspace.guard-changed` to the run signals in API version 1.
> The warning records that the worker could not verify the workspace guard,
> effective hooks path, and Git administration at settlement. A record containing this signal requires
> a 0.9.7 or later reader.
