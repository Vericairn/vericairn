# CODE-97: Checked changes for every declared repository

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.6, a product can declare a list of checked repositories. Use
> `--repository <key>` with push, open and merge when the product declares more
> than one. `changes push --worktree <path>` uses a verified checkout of the
> registered clone at the requested branch and head. The upgrade preview names
> any products sharing a checked repository. Remove the duplicate declarations
> while the estate still uses the older pin. See [Checked repository
> changes](changes.md) for the upgrade and operator conversion.

## docs/api-v1.md

### In "Checked repository changes (0.8.0)"

> From 0.9.6, push, open and merge accept an optional `repository` declaration
> key, required for products with multiple entries. Push also accepts an optional
> `worktree`, the absolute path on the runtime machine to a checkout of the
> registered clone. The .NET SDK exposes these fields on the same request types.
> A remote worktree checkout refusal uses one message for unreadable checkouts,
> different clones and mismatches at the requested branch or head.

## docs/api-compatibility-0.9.6.md

### Under the 0.9.6 changes

> CODE-97 adds the list form `product.changes.repositories` alongside the existing
> single form. New change operations carry `target.declaration` and
> `target.declarationHash`. The push, open and merge requests add optional
> `repository` (`Repository` in .NET), and push adds optional `worktree`
> (`Worktree` in .NET). Existing requests can omit the new fields when the product
> declares one repository. Readers that predate CODE-97 reject the list form and
> refuse changes once it is recorded. Move the pin before signing the conversion.
> The signed migration pins the product revisions it carries forward. Estate
> validation requires the operator's signed conversion to follow the request for
> the exact legacy revision. Existing single-form re-push identities
> remain usable for observation and retry reconciliation.
