# CODE-97: Checked changes for every declared repository

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, a product can declare a list of checked repositories. Use
> `--repository <key>` with push, open and merge when the product declares more
> than one. `changes push --worktree <path>` uses a verified checkout of the
> registered clone at the requested branch and head. The upgrade preview names
> any products sharing a checked repository. Run the preview with the destination
> command line and remove the duplicate declarations while the estate still uses
> the older pin. The preview refuses an upgrade that would leave the estate invalid.
> Stop product revisions on every machine before moving the pin. The root operator
> runs the first upgrade that enables the list form with `--by <root-operator-id>`.
> Upgrades between releases that both support the list form use the usual upgrade permissions.
> If an older command line moved the pin without recording the product inventory,
> product writes, conversion requests and checked change operations including
> `changes observe` wait for recovery. Run `estate upgrade --to <installed-version> --check`
> with the installed release to review the candidate inventory from the held records.
> The preview names each branch excluded as withdrawn and gives the reconciliation,
> its author and its claimed time.
> The root operator confirms the preview digest with
> `--confirm-checked-change-inventory` and signs on any machine holding the estate
> and their admitted device. When legacy products share a repository, the root
> operator signs any removals of extra declarations as part of recovery.
> A root operator reconciliation can keep the converted line and withdraw a stray
> that forks the pinned head or an earlier revision. Withdrawn product revisions
> count as history, so changes already recorded against them still validate. They
> cannot support a new product revision or checked change.
> See [Checked repository changes](changes.md#upgrading-an-existing-declaration).

## docs/api-v1.md

### In "Checked repository changes (0.8.0)"

> From 0.9.7, push, open and merge accept an optional `repository` declaration
> key, required for products with multiple entries. Push also accepts an optional
> `worktree`, the absolute path on the runtime machine to a checkout of the
> registered clone. The .NET SDK exposes these fields on the same request types.
> A remote worktree checkout refusal uses one message for unreadable checkouts,
> different clones and mismatches at the requested branch or head.

### In the estate upgrade API, after the paragraph beginning "From 0.9.4 (FIX-145), `UpgradeRequest` adds `oneWay`"

> From 0.9.7, `POST /v1/estate/upgrade` can recover a missing checked-change
> inventory for the installed release. Preview with `check: true`. Use the
> optional revision ID lists `excludeCheckedChangeHeads` for late successors,
> `includeCheckedChangeHeads` for heads held at the pin move with a later claimed
> time, and `removeCheckedChangeDeclarations` for products relinquishing a shared
> repository. The optional response `checkedChangeRecovery` gives the proposed
> products and their revisions, hashes, declarations and dispositions, plus
> `withdrawals`, `basisDifferences`, `conflicts` and a `confirmation` digest.
> Each withdrawal includes the branch root, reconciliation, author and claimed time.
> To apply, carry the same choices and set `confirmCheckedChangeInventory` to that digest.
> The root operator signs with an admitted device.

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-97 adds the list form `product.changes.repositories` alongside the existing
> single form. New change operations carry `target.declaration` and
> `target.declarationHash`. The push, open and merge requests add optional
> `repository` (`Repository` in .NET), and push adds optional `worktree`
> (`Worktree` in .NET). Existing requests can omit the new fields when the product
> declares one repository. Readers that predate CODE-97 reject the list form and
> refuse changes once it is recorded. Move the pin before signing the conversion.
> The root operator's signed migration pins the product revisions it carries forward.
> When a migration from an earlier command line lacks that inventory, earlier product
> revisions still validate. Product writes, conversion requests and all checked
> change operations wait for the root operator's signed recovery of that exact
> migration digest. `UpgradeResponse` adds the optional `checkedChangeRecovery`
> proposal, including the withdrawals bound by its confirmation digest.
> `UpgradeRequest` adds the optional `excludeCheckedChangeHeads`, `includeCheckedChangeHeads`,
> `removeCheckedChangeDeclarations` and `confirmCheckedChangeInventory` fields.
> The recovery pins exact revisions from the held records. Estate
> validation requires the operator's signed conversion to follow the request for
> the exact legacy revision. A root operator reconciliation can keep the
> converted line and withdraw a stray that forks that revision or its ancestor. Historical
> operations against the withdrawn revision still validate. Existing single-form
> re-push identities remain usable for observation and retry reconciliation.
