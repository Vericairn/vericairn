# CODE-98: A pre-push guard for registered and managed clones

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, `sources clone` installs the pre-push guard. Install it in a further
> matching checkout with `changes guard --install <path>`. Use `--keep-existing`
> to retain an existing hook and run it after the guard passes. `doctor` reports
> guard coverage for registered and additional guarded clones. Use
> `doctor --repair-guard` after moving or upgrading the command line if the
> shim is stale. Use `changes guard --remove <path>` with the tracked clone path
> to remove a guard entry for a deleted or unreadable additional clone.
> A checked push from a worktree requires the executable guard
> of the current contract, bound to the same estate and repository. A linked
> worktree shares the guard installed in the selected repository's registered clone.
> See [The pre-push guard](changes.md#the-pre-push-guard-097).

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-98 adds `workspace.guard-changed` to the run signals in API version 1.
> The warning records that the worker could not verify the original workspace
> guard and hooks path at settlement. A record containing this signal requires
> a 0.9.7 or later reader.
