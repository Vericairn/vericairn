# Checked repository changes

The 0.8.0 `changes` command family records pushes, pull-request openings,
merges and observations. It uses the same runtime through the CLI, daemon API
and SDK. These operations require the operator or a principal with
`repository-write` authority currently in force, an admitted signing device
when the estate requires signatures, and record format 3 for the product's
`changes` declaration and the operation's check and scan evidence. They are not MCP tools.

Add a `changes` declaration to the product record, retaining the product's other
fields. The repository is an estate resource of kind `repository`; its `location.github`
names the GitHub destination. Register its local clone through `sources clone`.
The declaration and the repository's location decide where merges land, so only
the operator or a principal with the `administer` scope declares, changes or removes
the declaration or moves the location.

From 0.9.7 (CODE-97), a product can declare up to 16 repositories. Each has a unique
key of at most 24 characters and a role of `code`, `estate`, `profile`, `site`,
`tools`, `docs` or `other`. A repository has one declaration across current products.
This applies to the resource and to the same provider destination registered under
another resource. The role describes the repository. The declaration's key selects it.

```json
{
  "changes": {
    "repositories": [
      {
        "key": "estate",
        "role": "estate",
        "provider": "github-pull-requests",
        "repository": "<estate-repository-resource-id>",
        "target": "main",
        "requiredChecks": ["check", "vericairn/checked-push"]
      },
      {
        "key": "code",
        "role": "code",
        "provider": "github-pull-requests",
        "repository": "<product-repository-resource-id>",
        "target": "main",
        "requiredChecks": ["tests (linux)", "tests (macos)", "tests (windows)", "vericairn/checked-push"]
      }
    ]
  }
}
```

Use the exact check names the host reports, including each required platform's job.
An empty `requiredChecks` authorizes no merge. Push, open and merge require
`--repository <key>` when the product has more than one entry. The only entry
is selected automatically when the flag is omitted. The operation pins the exact
product and repository records, head, declaration key and declaration hash.
Changes to other entries leave that entry's effect identity and dispatch check
intact. Observations use the original pins.

The list also supports optional `mergeQueue`, `queueChecks`, `settings` and
`relaxations`. `queueChecks` requires `mergeQueue: required`. A checked merge
verifies the host rule for the declared route. See the
[checked-push host status](#checked-push-host-status-097) for direct and queued targets.

### Repository settings and relaxations

From 0.9.7 (CODE-99), each list entry can override the estate's commit-message
level and trailer. The push checks each carried commit. The merge checks the
message of the merge commit at the selected repository's blocked-term level.

| Setting | Default | Looser value |
| --- | --- | --- |
| `messages.blockedTerms` | The estate level, which defaults to `refuse` | `warn` when the estate refuses |
| `messages.trailer` | The estate's required trailers | `none` when the estate requires a trailer, or an exact line that on its own fails any estate trailer requirement |
| `guard.state` | `on` | `off` |
| `guard.exemptBranches` | No exempt branches | Up to eight patterns that exempt matching branches from the guard's fast-forward rule |
| `guard.tags` | `refused` | `allowed` |
| `workflows` | `{ "allowList": ".github/workflows/actions.allow" }` for repositories with workflows | `none` |
| `hostStatus` | `required` | `none` |

A repository can require an exact trailer line of its own. Set
`settings.requiresReader: true` when setting `messages.blockedTerms: refuse`,
supplying an exact trailer, or activating a repository relaxation. A marked
revision needs an admitted device's signature. The first list reader and other readers that lack the marker refuse the revision. Older
unmarked exact trailer or refuse settings remain readable and use the estate's
message rules. An exemption pattern can use `*` within a branch-name segment and
`**` across segments. A pattern that
matches the target is refused. The Git provider uses `settings.workflows` to select
its [workflow policy](#workflow-policy-097) before a push. The Software Domain Pack
supplies the default workflow allow-list path. CODE-99 applies the host-status setting
on the checked push, checked merge, observation, and presence-planning paths. See the
[checked-push host status](#checked-push-host-status-097) for the host status setting.

Record each looser setting once in the entry's `relaxations` array. Each item
names the setting, a nonblank reason of up to 2,000 characters and the id of the
decision the operator recorded before the product revision. The operator's
signature on the marked product revision binds the repository and the setting's
value. Validation checks who recorded the decision and when. Default and
tighter values take no relaxation on a marked entry.

An exact repository trailer replaces the estate's requirements. It needs a
`messages.trailer` relaxation if it differs from any line the estate requires
or appears in none of the lines in any one required alternatives group.
The write is refused without approval. A previously stored revision with an
unapproved replacement stays valid and uses the estate's current trailer
requirements until the operator records an approved revision. An exact line
needs no approval when it meets every estate requirement on its own.

Historical relaxations on unmarked entries remain inactive, including entries
carried forward by the single-to-list conversion. To activate one after the
upgrade, the operator signs a new product revision that restates the setting,
its reason and its earlier decision and sets `settings.requiresReader: true`
on the entry.

Before handing off an effect, the runtime records the judgment and the approvals
it used. Completion is recorded after verification. When the runtime confirms
the pinned landing after a merge retry, the pull-request observation records
the trailer approval used by the original dispatch. `status`, `progress` and
`operator list` show an exact trailer relaxation only while it has a valid
approval and is looser than the current estate rule. If an agent session can
read the repository declaration but cannot read the decision record, its
status and progress still show the declaration's reason, with credential-shaped
text redacted, and its decision ID. The views list relaxations by repository,
including inherited warnings on undeclared repository resources.
An existing version 1 warning remains effective and appears without a recorded
reason.

The `vericairn.estate/commit-messages` version 2 rule accepts a `warn` level with
its reason and the id of a decision the operator recorded before the policy,
and an array of alternative exact trailer lines. Each
commit must carry an exact line from every applicable requirement. An altered
form of a required token refuses the push. Record alternatives after the
operator has signed the list-form conversion. Put `requiresReader: true` on the
rule alongside `version` and `parameters` when the rule contains alternatives.
An older reader refuses the rule when it encounters that field. Declaring an
alternative that already contains a blocked term is refused.

The secret scan, commit range and message reads, checked push lease, target-push
refusal, disclosure hold, exact-head merge gate, nonempty required merge checks
and required authority remain mandatory.

### Revise the product that holds the settings (0.9.7)

`operator record` pushes and merges under the current product revision whose declaration
names the estate's own repository. From 0.9.7 (FIX-273) it refuses two kinds of record
before it signs, commits or pushes anything, and leaves the clone as it was:

- Any record, while no merge can pass under that declaration. A list entry requires the
  status `vericairn/checked-push` by default. The refusal comes when `requiredChecks` does
  not name it and `hostStatus` is not relaxed. It also comes when the entry has
  `mergeQueue: required` and `queueChecks` does not name `vericairn-checked-push`.
- A new revision of that product. The action works under the revision that it would replace.

The way out of both is a product revision that you write and land by hand. If the conversion
of another product still waits, sign that one first: no other product revision is accepted
before it.

1. If you revise the settings, run `vericairn records show <product-id>` and take the value of
   its field `body`, and nothing else of the record. Under `changes.repositories`, change the
   entry with the repository's key in one of these ways:
   - Add the commit status `vericairn/checked-push` to `requiredChecks`, beside the checks that
     are there. Once the host requires the status, it blocks every pull request that does not
     come from `operator record`.
   - Relax the status: set `hostStatus: none` and `requiresReader: true` in `settings`, and add
     an item to `relaxations` with the setting, a reason and the id of a decision that the
     operator recorded earlier. `vericairn records new decision` can write that decision on the
     same branch. Without `requiresReader: true` the relaxation has no effect. Changes that came
     without a checked push can then land.

     ```json
     "settings": { "hostStatus": "none", "requiresReader": true },
     "relaxations": [
       { "setting": "hostStatus", "reason": "Agents push with plain git.", "decision": "<decision-id>" }
     ]
     ```

   Either way, the entry has to match the target, or the next `operator record` stops at its
   merge:
   - For a target without a merge queue, leave both fields out: `mergeQueue` and `queueChecks`.
   - For a target with one, set `mergeQueue: required`. If you added the status, also name
     `vericairn-checked-push` in `queueChecks`. That is the workflow job that checks the status
     in the queue ([queue job contract](#queue-job-contract)). If you relaxed the status, keep
     that job out of `queueChecks`. On a pull request the job reports as skipped, and the merge
     accepts that from a relaxed entry only when the entry does not name the job.
2. Sign the revision:
   `vericairn records new product --supersedes <product-id> --by <operator-id> --body product.json`.
3. Carry it to the target branch. Which route works depends on the host's rules:
   - **The host does not require the status.** Commit every new record and every generated file on
     a new branch, also a conversion or a decision that you signed for it. Push the branch
     from the registered clone with `git push`. Merge its pull request on the host, through
     the host's merge queue if it has one. Then check out the target branch and update it.
     From the branch that you pushed, the next `operator record` is held where the host
     squashes, because the target does not have that commit. If the guard holds the push of a
     public repository [for a scan](#first-push-to-an-already-public-repository-097), run the
     command that it names, commit the scan's record on the same branch, and push again.
   - **The host requires the status, or the queue job that checks it.** The host blocks that pull
     request, since only `operator record` sets the status. Commit every new record and every
     generated file on a new branch and stay on it. Render the range from the target's head
     to that commit and write a passing review of it, as step 2 of
     [merge-range review](operator-guide.md#exposure-stops-and-merge-range-review) describes.
     Sign the review with `vericairn --embedded operator record review` in place of
     `records new review`. The action pushes and merges your commit together with the review.
     In a public repository without a completed scan of its history, the command stops before
     it signs and names the scan. Run it, then the same command: its commit takes the scan's
     record along.
     Then check out the target branch and update it. The review needs a device with verified
     presence, and the revision has to name the status. Without such a device, or to relax
     `hostStatus`, first take the status or its queue job out of the host's rules and use the
     first route.
4. If the revision added the status, require it in the host's rules for the target before the
   next `operator record`. Where the target has a merge queue, require the queue job instead, once
   a workflow reports it. You write that workflow for the repository. The
   [queue job contract](#queue-job-contract) has an example and says what the workflow policy
   asks for beside it. It can land with the revision. A
   required job that nothing reports keeps every change out of the queue. Without the rule, or
   without the job's report, the action stops at its merge. Once both are there, the same command
   with `--reconciliation` continues it. An answer that says that the request may have taken effect
   needs one step before that, as when GitHub did not take the pull request into its queue. So
   does the later answer that the queued merge remains unconfirmed. Check on the host that the
   pull request is open and not in the queue. Then run
   `vericairn changes observe --operation <merge-id> --by <operator-id> --cancel <why>` with the
   operation that the answer names, and after it the same command.

An action that began before such a revision, or before this refusal existed, goes on under the
settings that it began with. If it stops because its declaration names a merge queue that the
host does not have, require the queue on the host: a later revision does not help it.
`vericairn operator unfinished` shows it, and it can be
[ended](operator-actions.md#ending-a-stopped-action-097). A refused record finishes no earlier
action either. If one is merged and only waits for its target checks, finish it with
`vericairn operator unfinished --finish --by <operator-id>`.

### Upgrading an existing declaration

Run `estate upgrade --to <version> --check` with the destination release's command
line. The preview refuses before the pin moves if the upgrade would leave the estate
invalid. If current products share a checked repository, it names the products and
the repository. While the estate still uses the older pin, revise the other products
to remove their `changes` declarations and leave one owner, then repeat the preview.

Before moving the pin, stop product revisions on every machine and sync existing product
revisions to the machine applying the upgrade. The root operator runs the first upgrade
to a release that enables checked-change lists. Use the destination release's command line
to apply the upgrade with `--by <root-operator-id>`, then run that release on every machine.
Keep other product revisions paused until the operator has signed the conversions, resolved
any stray revisions, and every machine has updated. Upgrades between releases that both
support checked-change lists use the usual upgrade permissions.

The migration's signed inventory pins the product revisions that the estate carries
forward. An older pin move can also be authenticated by a root-operator recovery that
names its exact digest. The estate check flags other copies of the migration even if
they claim an earlier time.
The upgrade prepares a request for each legacy declaration that needs conversion.
Follow the request to sign the converted product revision with a chosen key and role.
Keep the provider, repository, target and required check names. The single form
remains readable as one entry named `default` while the conversion is pending.
Estate validation requires the operator's signed conversion to follow the request for
that exact product revision, including when revisions arrive through the estate
repository.

The conversion keeps the check names, so the converted entry can lack the status
`vericairn/checked-push`, which a list entry requires by default. Until a further revision
adds the status or relaxes it, no checked merge can pass under the entry, and
`operator record` is refused. Sign that revision in the same pull request, after every
conversion: [Revise the product that holds the settings](#revise-the-product-that-holds-the-settings-097).

If an older command line moved the pin without recording the product inventory,
earlier product revisions still validate. The estate stays frozen for product writes,
conversion requests and checked change operations, including `changes observe`, until
the root operator signs the inventory recovery with an admitted device.

Preview recovery with the installed release's command line. If the machine that moved
the pin is gone, use any machine holding the estate and an admitted device for the root
operator.

```sh
vericairn estate upgrade --to <installed-version> --check
```

The preview uses supersession in the held records to propose each product's head at the
pin move. It lists the product, the exact revision and its declaration. It also lists
each branch excluded as withdrawn, with the exact reconciliation, its author and its
claimed time. It flags differences against the pre-upgrade clean commit or live-store
export when available. An older migration records no inventory, so the root operator
must check the proposed heads and withdrawals. If a stray successor arrived after the
move and appears in the list, add `--exclude-checked-change-head <revision-id>` to leave
it out. The preview then shows
the preceding head. The preview marks a held head with a later claimed time as
`after-pin`. If you know the estate held that revision when the pin moved, add
`--include-checked-change-head <revision-id>`.

If legacy products declare the same repository, the preview names the products and the
repository. Choose one owner and pass `--remove-checked-change-declaration <revision-id>`
for each other product. Use the same choices to preview again and sign the resulting
inventory. The digest printed by the preview binds the migration, revisions, choices
and displayed withdrawals.

```sh
vericairn estate upgrade --to <installed-version> --by <root-operator-id> \
  --confirm-checked-change-inventory <preview-digest>
```

Repeat the options for product heads and declaration removals from the preview on the signing command.
The root operator signs any declaration removals as part of recovery. The recovery
records the inventory and prepares conversion requests for the remaining legacy
declarations.

If a machine still using 0.9.5 sends a stray successor of the legacy product revision
or forks an earlier revision in its line, the estate check flags the divergence. Finish
any pending inventory recovery, then sign the conversion using the request. The root
operator signs a reconciliation whose subject is the stray's immediate predecessor.
If the stray forks the pinned legacy head, keep the signed conversion or the signed
declaration removal. If the stray forks an earlier revision, keep the direct successor
that leads to the pinned head and its signed conversion or removal.

```sh
vericairn records new reconciliation --by <operator-id> --subject product:<legacy-id>:<legacy-hash> --body reconciliation.json
```

```json
{
  "kept": "<kept-successor-id>",
  "withdrawn": ["<stray-revision-id>"],
  "note": "Keep the signed conversion and withdraw the revision from the older runtime."
}
```

Withdrawn branches and their descendants count as historical product revisions and
stay out of the current heads. A new product revision or checked change cannot use
them as its basis. Existing operations still validate against the exact product
revision they pin. Run `vericairn estate check` before resuming product revisions.
Older runtimes reject the list form and refuse change operations on an estate that has
recorded the conversion.

`operator record` carries the operator's signed record through the entry whose
registered clone is the estate root. It writes and commits the record together with every member required
by the estate's declared generated registers, using the same generators as
`records new` and the estate check. A decision or release therefore includes its
declared register member in the head checked by the pull request. The commit
check requires exactly the record and its members, with their expected bytes;
extra files, missing members and changed members are refused. Resuming with the
same input reuses the stored signed record and members without signing or
committing again. Operation receipts are written after that commit; from 0.9.3
the next operator action in the same clone carries them into its own commit.
See [Operator actions](operator-actions.md) for prerequisites and recovery.

## Make a repository public (0.9.7)

Every repository resource needs a passing whole-history scan before a revision
records it as public or moves it to a different destination while keeping it
public. Changing only the spelling needs no new scan when both locations resolve
to the same provider and that provider recognizes the same destination. A runtime
without a pack that judges repository publication refuses the revision with
`change.public-unscanned`.

For a new public registration, the runtime asks the host for its current
visibility. The host must report public, and every current repository resource
that can name the same repository must already record public visibility. The
write compares each location field of one record with each location field of the
other. A private resource therefore refuses the registration when only its other
field names that repository, as after a rename, and also when its declared
provider is not installed or cannot resolve it. The refusal names the private
resource and what to do:

| What the two records have in common | What to do |
| --- | --- |
| The repository that both locations identify | Correct any other field of the private resource that names another repository. Then scan the resource and revise it to public. |
| One field, and their locations identify different repositories | Check which record is wrong and correct its location. Only if both are the same repository, write the registration's location into the private resource, then scan it and revise it to public. |
| A root commit, and the private resource holds nothing else | Write that resource's own HTTPS address or GitHub name into its location, then register the repository again. |

A fork has the root commit of its source, so two resources that each have a name
or an address are never matched by their root commit alone. A service, storage
or account recorded at the address does not refuse a registration. A shared
field never allows a move: a public record still needs the destination check
above. If the runtime cannot read the host, register the repository as private.
For a host without a visibility provider, scan the registered repository and
revise it to public after reviewing the result. An accepted public registration
is still subject to the
[first-push scan](#first-push-to-an-already-public-repository-097).

Record an operator request of kind `publication` with the current repository
resource as its exact `resource:<id>:<hash>` subject. Set `destination` to the
host destination from that resource, such as `owner/name` for GitHub. The
[operator request guide](operator-requests.md#record-and-revise-a-request)
describes the other required request fields. A repository publication request
requires an installed provider that can read the host's visibility. If none can,
scan and revise the resource directly.

1. On the runtime's machine, scan the selected repository and review the result.
   The scan uses the registered clone and reads every advertised ref, including
   branches, tags, pull-request refs for branches that were deleted, and other
   refs the host advertises. The checked push scanner's rules apply to reachable
   Git content, the file and folder names throughout history, each commit's
   message and entire header, tag messages and every advertised ref name. The
   scan checks each distinct file or folder name once and attributes a finding
   to the first object that holds it in scan order.
   Commit headers include the author and committer lines, extra headers and
   embedded merged tag messages. The scan also reads the name, the address and the
   address around each at sign on lines of their own, so that a credential that
   someone pasted as an address is found. It does this for authors, committers and
   taggers, and in message trailers such as `Co-authored-by` and `Signed-off-by`.
   The scanner reads message bytes even when the text is not UTF-8. The estate's
   blocked terms and active disclosure hold keys are checked in commit messages,
   branch and tag names, and tag messages. That
   includes names stored in tag objects and tag messages embedded in merge commits.
   The signed `change-scan` operation records the tool, version, verdict, finding
   count when available, and a digest of the advertised refs. A passing scan of a
   nonpublic repository also pins the exact resource revision. If the refs move
   during the scan, run it again.

   ```sh
   vericairn changes scan --history --product <product-id> --repository code --by <principal-id>
   ```

   Omit `--repository` when the product declares one repository. To scan using
   the repository resource record ID, omit `--product`. This also works for
   a repository with no product declaration.

   ```sh
   vericairn changes scan --history --repository <resource-id> --by <principal-id>
   ```

   The scan uses the provider and destination from a matching declaration.
   Several declarations of the same destination through the same provider count
   as one. Otherwise the scan uses the one installed provider that identifies
   the destination from the resource location. If the record has only a root
   commit, add the repository's HTTPS address or GitHub name and register its
   clone before scanning. If a product declares a GitHub repository recorded by
   its address, add the GitHub `owner/name` to the private resource and point
   the declaration at that revision before scanning. The refusals of the scan and
   of the guard name the field that the declared provider reads. The scan fetches
   the advertised history directly when the registered clone is shallow or partial.
   If the host's repository is shallow, make its history complete before trying again.

   Each finding shows its object ID, kind of place and rule. Use Git privately in
   a clone with the affected advertised history to inspect it.

   | Kind of place | Git command for inspection |
   | --- | --- |
   | Message, author, header or tag name | `git cat-file -p <object-id>` displays the commit or tag object. A merged tag's name and message are in the merge commit's header. |
   | File or folder name | `git ls-tree -rt <object-id>` lists the names in the commit or tree |
   | Ref name | `git for-each-ref --points-at=<object-id> --format='%(refname)'` lists local refs pointing to the object. Compare with the remote's advertised refs. |
   | Content | For a commit, use `git show --no-ext-diff --no-textconv --diff-merges=separate <object-id>`. Use `git cat-file -t <object-id>` to identify other object types, `git ls-tree -r <object-id>` for a tree, and `git cat-file -p <object-id>` for a blob or tag. |

   Review the displayed material locally. The signed record keeps only the
   finding count alongside the aggregate evidence. A finding blocks publication
   in 0.9.7, including when local review determines it contains harmless text. It
   does not hold the pushes of a repository that is recorded as public,
   [with one exception](#first-push-to-an-already-public-repository-097).

   Review objects beyond the advertised refs, pull-request, issue and discussion
   text, release assets, Actions logs and artifacts, and the wiki on the host.
   Also review the repositories that submodules point to, the contents of
   compressed archives, and files kept in large-file storage. The scan result
   lists these gaps. The scan does not fetch submodule repositories or large-file
   payloads, and it does not unpack archives.

2. Once the scan passes and the host review is complete, write a resource
   revision with `visibility` set to `public`. The runtime returns
   `change.public-unscanned` unless a passing signed scan matches a fresh read
   of the advertised refs. If a ref changed since the scan, scan again before
   retrying the resource write. To point a public resource at a different
   destination, scan that destination first using a resource and registered
   clone for it. When the provider supports reading visibility, the runtime asks
   the host about the resolved destination before saving the revision. After
   the revision, the next push needs one completed scan of that resource.

3. Once the resource records public visibility, change the host's visibility
   to public. If you scan again before that and the scan finds something, keep
   the host private until a scan passes. If you recorded an operator request, close it with
   `operator done <request-id> --by <operator-id> --expected <request-hash>`.
   The addressed operator closes the request without a link. Completion pins
   the public resource revision and requires a live provider observation that
   confirms public visibility at the requested destination. `operator act`
   lists the request separately with the `operator done` command.

| Refusal code | What to check |
| --- | --- |
| `change.public-unscanned` | At a resource write, a passing scan of the refs that the remote advertises now. At a push, [one completed scan](#first-push-to-an-already-public-repository-097), whatever it found. |
| `change.visibility-mismatch` | The host and the record differ. A record that says private becomes public only after a passing scan. |
| `change.history-scan` | The runtime needs a complete scan and an admitted signer on its machine. Use `changes scan --history` and follow the refusal's reason if the observation could not be recorded. |
| `operation.history-scan` | The record must be a settled observation bound to the selected repository and advertised refs, with aggregate scanner evidence. Record it through the scan command. |
| `operator-request.repository-publication` | Pin the current nonpublic repository revision at a destination whose provider can read visibility. For a host without a reader, scan and revise the resource directly. The addressed operator closes a supported request with `operator done`. |

## Push and open

```sh
vericairn changes push --product <product-id> --repository code --branch work/change --head <commit> --by <principal-id>
vericairn changes open --product <product-id> --repository code --branch work/change --head <commit> --title "Checked change" --body "Review this change." --by <principal-id>
```

From 0.9.7 (CODE-177), `changes push` does not push, with or without `--worktree`.
It needs the Software Domain Pack's hold policy, and while that policy is missing or
conflicts with another registration the command is refused before it prepares
anything. With the policy, it records the push intent as a held operation and, where
the runtime can verify them, renders the exact outgoing commits and payload for the
operator to review. It sends no commits to the remote and runs neither the secret
scan nor a pre-push guard check. A standalone push cannot be approved or resumed in
0.9.7, so it stays held. In 0.9.7 the only route that makes an exact, recorded
checked push is `operator record`, for the record it commits, from the estate root,
which is the registered clone of its repository. Before 0.9.7, `changes push` made
that checked push itself.

`changes push --worktree <path>` names a linked worktree as the push's checkout. The
path must be the root of a worktree that the registered clone lists, with the same
Git common directory and the requested branch checked out at the pinned head. The
runtime reads the registered clone's refs and objects and computes the range from
them. A hold is pinned to a linked checkout when the push that prepared it named, with
`--worktree`, an existing directory other than the registered clone, even one that
failed these checks, or when it replaced a hold so pinned. When `changes push` runs
without `--recover` and prepares a new hold, or replaces a hold that is not pinned to
a linked checkout, the registered clone is the checkout if the option is absent. If
the path is missing, is not a checkout's root, uses a different Git common directory
or has another branch or head checked out, the runtime then still records the held
intent, with its material unavailable. The reason says that the worktree is not a
checkout of the registered clone at the branch and head, and asks for the registered
worktree at the intended branch and head before the hold is prepared again. Local and
remote callers get the same reason, and neither the answer nor the record names the
path.

Two runs check the checkout before they prepare anything: running the same push again
as its original author to replace a hold pinned to a linked checkout, and
`changes push --recover` recovering an interrupted replacement. When the check fails,
the run is refused, records nothing new and leaves the earlier hold with its pins.
For a hold pinned to a linked checkout, either run needs a registered linked checkout
at the recorded branch and head: the one `--worktree` names or, without the option,
the only such checkout the registered clone lists. A `--worktree` path that is not
one, the registered clone's own included, is refused with the reason "Select a
registered linked checkout at the recorded branch and head, then recover the held
push with --worktree.", and so is a run without the option that finds none or more
than one. Recovering an interrupted replacement of a hold that is not pinned to a
linked checkout uses the registered clone, whose recorded branch and checked-out head
must both be at the recorded head, unless `--worktree` names a registered linked
checkout at that branch and head. In that recovery, a `--worktree` path other than the
registered clone that is not such a checkout is refused with the same reason or, when
the path does not exist, with "The harness workspace could not be canonicalized."
Neither reason names the path.

From 0.9.7 (CODE-98), a checked push from a linked worktree also requires the
worktree to share the registered clone's executable pre-push guard of the current
contract, bound to the same estate and repository and able to run the current
installed command. The runtime verifies the registered checkout and effective hook
before the scan and again inside the prepared transport handoff before recording
dispatch. A different Git common directory, an unreadable checkout, a branch or head
mismatch, or a guard that fails either check refuses that push. No 0.9.7 command
makes such a push: `operator record` pushes from the registered clone itself, and
`changes push --worktree` holds.

A checked push records its intent first. The git adapter reads the remote branch's
actual head without fetching. For an existing branch, that head must be a known
ancestor of the requested head. The scan covers every commit the push carries
that the target does not hold, as [Coverage](#coverage-094) describes. From 0.9.7
it reads each commit's
[message, author and committer](#commit-messages-and-authors-in-the-scan-097) as well
as the lines the commit adds. Missing local objects refuse the operation; update the
clone separately before retrying. Shallow clones are refused because they cannot
establish the complete commit range.
From 0.9.4 (FIX-154) a push to the declared target branch itself is refused before
anything is recorded, with the code `change.target-push`, and nothing relaxes it:
a target takes commits only through a checked merge.

From 0.9.7 (CODE-100), a checked push reads current repository visibility from
its provider before dispatch. GitHub supplies the repository identity and
visibility through `gh repo view`. If the host reports public while the resource
records a different visibility, the push refuses with
`change.visibility-mismatch`. A failed or incomplete host read refuses with
`change.visibility-unavailable`. A resource recorded as public remains subject
to the public disclosure hold while the host transition is pending.

### Workflow policy (0.9.7)

When the covered commit range changes a file under `.github/workflows/` or
`.github/actions/`, or changes the selected allow list, the checked push and
pre-push guard check the proposed head's committed tree before transport. A head
with workflows needs a committed allow list. The default is
`.github/workflows/actions.allow`. A repository entry can select another path, for
example with `"settings": {"workflows": {"allowList": "ci/actions.allow"}}`. The
path is relative to the repository root. To opt out, set `"workflows": "none"`
and `"requiresReader": true` in that entry's `settings`. Have the operator sign
the product revision with the `workflows` relaxation, its reason and the
recorded decision.

Each external action or reusable workflow uses a full commit pin listed exactly in
the allow list. Container actions use listed SHA-256 digests. A container entry
contains only its `docker://image@sha256:digest` reference. The check reads local
composite actions and reusable workflows from the same tree. It requires top-level
workflow `permissions` and refuses `write-all`, `pull_request_target` and
`workflow_run`. A missing required allow list or unreadable policy evidence
refuses the push. The checked send in `operator record` reports
`change.workflow-policy`. The guard reports `guard.workflow`. Standalone
`changes push` records a held intent for review.

The Vericairn product's CI and the push check apply the same offline rules on the
same committed tree. For the product, each repository pin must record
`owner=<id> repository=<id>`, and entries for the same owner or repository must
agree on its ID. Both checks read the allow list as UTF-8, ignore an initial
byte order mark and trim whitespace at the edges of entries. Use spaces or tabs
between the pin and ID fields. Pull-request CI judges the branch merged with its
target. The push check covers only the proposed branch head. CI also verifies
repository identities and commits with GitHub.

### First push to an already-public repository (0.9.7)

A repository that was public before the estate registered it, or before the
estate was upgraded, needs one completed scan of its whole history on record
before its first guarded or checked push. Until then a push is refused with
`change.public-unscanned`, which names the one command to run. This also applies
to a repository that no product declares.

`operator record` looks for that scan before it signs anything, and first at the
[workflow policy](#workflow-policy-097) for the workflows that the checked-out branch
would bring to the target. When it refuses there, it leaves no signature, no commit, no
branch and no unfinished action. Run the scan that the answer names, then the same
`operator record` command again. The scan leaves a signed record in the clone. It needs
no commit of its own: the commit of your record takes it along. The push asks for both
again. An action that was signed before, as by an earlier version, meets the refusal
at its push. Run the scan, leave its record where it is, and repeat the command with
`--reconciliation`. The action goes on beside that record, and the next `operator record`
takes it along. Before a push of your own commits, commit the scan's record yourself.

One completed scan is enough, whatever it finds. It has read everything that the
remote advertised then. A scan that is incomplete, was stopped, or belongs to
another repository admits nothing. The scan belongs to the resource at its
recorded location, so a changed location needs a scan of its own.

The answer names each finding, and the record keeps their number. Read them with
the [commands for each kind of place](#make-a-repository-public-097). If a finding
is a real credential, revoke it first. Once it has been public, taking it out of the
history does not make it secret again. If the host does not show the repository to the
public yet, keep it private there until a scan passes. If the estate has blocked terms,
each old commit message that holds one is a finding too, also one from before the policy.

Findings of that scan do not hold a push, with one exception. The scan of a push
covers every commit that the target does not hold, also those that the host already
shows. If a branch has a finding in what this scan reads, and the target does not have
it, the branch takes no push, not even one that takes the content out. Start a new
branch from the target.

What this protects, and what it does not:

- What a push adds to files, and the
  [message, author and committer](#commit-messages-and-authors-in-the-scan-097) of
  each of its commits, is scanned each time. The names of files, folders, branches and
  tags are not. A finding refuses the push. The commit-message rules, the blocked terms
  and the disclosure holds are checked too.
- Only a scan of the whole history reads the names of files, folders, branches and
  tags. A credential in such a name goes out with a push and holds no later one, and a
  scan of the history looks for it. It does not always find one in a file name with an
  ending, such as `.txt`. No release is set for reading these names at a push.
- Branches, tags and pull requests that appear on the host later ask for no new
  scan, and nobody has looked at them until you run one. A new scan is worth
  running now and then, above all where other people open pull requests.
- The scan does not remove anything and does not make an old credential safe.

To find the ref that holds a finding, use a private clone. The first command also
fetches the pull requests of a GitHub repository:

```sh
git fetch <address> '+refs/pull/*/head:refs/pull/*/head'
git for-each-ref --contains <commit-id>
```

GitHub keeps a pull request's ref after its branch is deleted, and you cannot
delete that ref yourself. Ask GitHub's support if it has to go.

The guard treats a repository as public when any current repository resource
that can name it says so, also when it cannot read the host. It uses the same
comparison as a [public registration](#make-a-repository-public-097), and asks
for that resource's own scan. When the scan would read another repository,
because one of the two records names two repositories, the push is refused with
`guard.remote` until that record's location is corrected. A public resource with
only the same root commit needs its own name or address first. Moving a public
resource to a new location needs a passing scan through a resource registered
there, such as the private resource of the clone.

A repository that is public on its host while its record says private is refused
with `change.visibility-mismatch`, and only a passing scan makes that record
public. If only one branch other than the target, or only a tag, holds a finding,
delete it at the host, then scan again. If the target holds one, do not delete the
target: keep the repository private at its host, or make it private there again. Until
the host and the record agree, the guard refuses a deletion too. Register a public
repository as public from the start: `sources adopt` records private unless you add
`--visibility public`.

### Coverage (0.9.4)

From 0.9.4 (FIX-154), a checked push covers every commit its target does not hold,
whatever route brought it to the branch: a plain `git push`, an agent's shell, a
clone without the guard or an edit on the host. The scan, the commit-message check
and the disclosure hold read the range from the push's base:

- the head of the newest complete recorded push of the same repository and branch
  against the target the declaration names now, when the remote branch, as the
  adapter observes it at the remote now, still holds that head and the new head
  descends from it;
- otherwise the merge base of the new head with the target branch's observed head,
  also when a recorded head is missing from the clone or its ancestry cannot be read.

A recorded push is complete when its own base was the merge base with the target,
or the head of an earlier complete push of the branch. The runtime derives this from
the records, those written before 0.9.4 included: an older push to a new branch,
whose recorded remote head is empty, began at the merge base, as every release did;
an older push to an existing branch began at the remote branch's head, and counts
only where an earlier complete push of the branch left that head. A push counts
only against the target it was scanned against: once the operator moves the
declaration to another target, the branch's earlier pushes count for nothing, its
next push scans from the merge base with the new target, and a head pushed before
the move is pushed again before it merges.

From its dispatch on, each new push records where its scan began as the target fact
`basis`: `merge-base`, or the operation id of the complete push it continued, whose
head is its base. A push refused before its dispatch, by its scan, its messages or
the disclosure hold, records none, so its retry records the basis it finds. A retry
of a push refused after its dispatch keeps the basis it recorded, as it keeps every
target fact other than `base`, `remoteHead` and `targetHead`: it offers the adapter
only that basis, and is refused, pushing nothing, when the remote branch no longer
holds the push it continued. Push a new head of the branch in that case. The scan
keeps its eligible recorded basis independently of the host status handoff check.
A runtime before 0.9.4 reads `basis` as one more target fact, which no revision changes or drops, and
ignores it; its merge gate still takes any observed push of the head.

Before 0.9.4 the scan of an existing branch began at the remote branch's head, so
commits that reached the branch some other way were never scanned, message-checked
or held by a later checked push built on them, and pushing again a head the remote
already held scanned an empty range. A push could also fast-forward the target
itself, which skipped the merge gate. The adapter takes the heads of the branch's
complete pushes, newest first, at most sixteen, and checks each against the remote
branch by the real objects, never by the clone's remote-tracking refs.

A checked merge takes only a complete push of its exact head. A head whose recorded
push was not complete, such as one a release before 0.9.4 pushed from a remote head
that a plain push left, is refused by `changes merge`. Before 0.9.7 the remedy was to
push it again with `changes push`, which recorded it under an identity of its own
beside the earlier push and scanned it from the merge base, then merge. From 0.9.7
(CODE-177), `changes push` holds such a head and sends no commits, so the head can
merge only after a checked push that `operator record` makes, or once the standalone
dispatch routes ship (CODE-205 and CODE-185, placed in 0.9.8). A branch pushed before
0.9.4 whose remote head came from a complete checked push of it needs nothing new.

Gitleaks 8.25.0 or later must be installed by the user; an older one leaves the
scanner unavailable. It scans exactly `base..head` with redaction, Vericairn's own
configuration, an empty ignore file, and inline allow comments disabled. From 0.9.7
it scans the [message, author and committer](#commit-messages-and-authors-in-the-scan-097)
of each commit in the same way.

The configuration holds gitleaks 8.30.1's default rules, each unchanged, with every
built-in allowlist removed. None of its path exemptions apply, so a secret in a lock
file, a vendored or generated tree, an image or a document is found, and no sample
credential is admitted, such as an AWS key id ending in `EXAMPLE`. Its only
allowances are its own, each for a value that is not the credential its rule finds:

- for every rule, a placeholder, template reference, run of one repeated character,
  format specifier or file path, and one of the words `true`, `false` and `null`, each
  only when it is the whole value;
- for generic keys, a value without a digit, gitleaks' list of key, token and secret
  phrases that name no credential (such as `public_key` or `key_id`) with its list of
  common words, and build secret mounts and module imports;
- for basic authorization in curl, placeholders and variable references. A variable
  passes only as the whole password, and a reference in double braces only as the whole
  user and the whole password;
- for Kubernetes secrets, template or empty values, and kind and data in separate
  documents;
- for NuGet configuration passwords, environment variable references;
- for Vault service tokens, a token of the older form without a digit, and none of the
  newer form, which begins with `hvs.`;
- from 0.9.4, for every rule, a line of a history checkpoint's inventory in the
  estate's objects, as the next paragraph describes;
- from 0.9.5, for the access-token rule described below, a git revision that a release basis
  the push carries records, in the objects that hold that basis, as the paragraph
  after next describes.

Before 0.9.7 the allowance for `true`, `false` and `null` passed more than these words
(FIX-277). A credential that had one of them in it by chance passed the scan too, and a
private key is long enough for that to happen. The allowance for Vault service tokens
passed about one in 50 of the newer tokens in the same way, and two of those for basic
authorization in curl passed a password that held what they name. The rules of 0.8.2 to
0.9.6 have these faults, and so do gitleaks' own, which the scan used before. From 0.9.7
the scan finds these credentials, in a push and in a repository's history. A push does
not read again what an earlier push or the target already holds. If you used the scan
before 0.9.7, run [`changes scan --history`](#make-a-repository-public-097) once for
each repository. If it finds a real credential, revoke it first.

From 0.9.4 (FIX-150, decision 01M7N48B8CGR54YTJZMAMJTYGH), the scan passes a
history checkpoint's inventory whatever its record ids contain. An inventory
lists each record by its path under `records/` beside its hash, and a random
record id can spell a key word such as `KEY` just before the hash, which
gitleaks' generic key rule reads as a key's name and value; before 0.9.4 about
one checkpoint push in five was refused for it. The allowance passes a line
only when it has exactly an inventory line's shape, with nothing before or after
it: one of the record types the estate format defines, which `vericairn records
describe` lists, such as `decision` or `work-order`; a month such as `2026-11`; a
record id of 26 digits and upper-case letters, the first 0 to 7, and `.json`;
one space; then `sha256:` and 64 lower-case hexadecimal digits. Only the hash
position passes a value: the type, month, id and `.json` positions take only
those fixed names, digits and a record id's characters, in which no rule finds a
credential, so a credential in any of them breaks the line's shape and is found,
and a line naming a record type this release does not define is scanned as
before. The allowance holds only in a file named by 64 lower-case hexadecimal
digits directly in the `objects/` folder at the repository's root. The scanner
cannot tell from the commits which objects a checkpoint names, so it applies the
allowance only when every such file that the pushed commits add or change, and
that holds a line of that shape, holds nothing but such lines. If one mixes inventory lines with any other line, or
the scanner cannot read those files, the whole range is scanned without the
allowance, as before 0.9.4. Every other line and every other path is scanned
exactly as before, and no repository exception, allow comment or ignore file is
honored. A value in an inventory line's hash position passes, whatever it is:
the allowance trusts the shape, not the checkpoint's signature, which the
estate's checks verify. The recorded scan's version names the configuration the
scan applied, the configuration with this allowance or the same configuration
without it, each by its own SHA-256.

From 0.9.5 (FIX-168, decision 01M85A6F7T3MVC1EXHAAXH1ZDV), the scan passes the
git revisions a release basis records. A basis names the candidate's commit and
each repository it read at an exact commit by that commit's id, 40 hexadecimal
digits. One of Gitleaks' access-token rules can flag a standalone value of that
form when the scanned text contains one of the rule's keywords, including in a
filename. The scan refused 0.9.4's candidate records with 33 findings in six
evidence objects, each a commit id. Before
gitleaks runs, the scanner finds the release bases the pushed commits add or
change in the `objects/` folder at the repository's root: a file named by 64
lower-case hexadecimal digits whose bytes hash to its name and are a release
basis the product writes, or a split object's root there whose parts, joined
and checked as the product's basis reader checks them, are one (FIX-163). It
reads their bytes, and keeps only their revisions: the submission's commit, each
repository's revision and the two commits of each of its tree comparisons, in
the basis itself, in the basis its policy view holds and in its repositories,
wherever each is 40 lower-case hexadecimal digits. The scan then applies one more
allowance for that access-token rule alone: a value that is exactly one of those
revisions, in exactly the objects that hold those bases' bytes, a basis's one
object or the parts of a split one. Every other value, rule and path is scanned
exactly as before: a secret of any other kind in a basis, any other 40-digit
hexadecimal value in it, a revision written there in upper case, the same
revision in any other object, a file that is no such basis, cannot be read whole
or is not named by its hash, and the parts of a split basis pushed without its
root; no repository exception, allow comment or ignore file is honored. The
allowance trusts the basis's form, not its signature, which the estate's checks
verify: a value written in a basis's revision position passes, as a commit id
does. When a split basis's part begins or ends inside one of the hashes the
basis records and leaves exactly 40 of its digits alone at its edge, those
digits are no revision and are found. The recorded scan's version names the
configuration the scan applied by its SHA-256; with a basis's allowance that
configuration follows from the bases the pushed commits carry, so it is derived
again from them.

The two allowances hold for the files that they name and never for a commit's
message, author or committer: an inventory line or a basis's revision that stands
there is scanned like any other text.

The recorded scan's version names gitleaks' version and the configuration's SHA-256,
for example `8.30.1; rules sha256:…`, so each scan identifies the rules it applied.
A release with other rules has another SHA-256. Pushes and scans on record keep their
result, and only a new scan reads old commits with the new rules.
Each merge commit of the range is read as its patch against its first parent,
which holds every line the merge adds: its own, written by hand or in resolving a
conflict, and those it brings in from its other parents, even from one outside
the range, such as the target branch merged into the pushed branch. Each commit
of another parent that the range holds is read with its own patch. From 0.9.4
(FIX-150), every git process of the scan reads merges that way whatever the
clone's `log.diffMerges` setting. Before 0.9.4 that setting chose the form: by
default a merge was read against each of its parents, `off` and `none` hid its
lines from the scan, gitleaks found nothing in the `combined` and
`dense-combined` forms, which it cannot parse, and `remerge` skips a merge of
more than two parents. External diff commands and text conversion are disabled.
Text diffs are requested even for paths marked as binary by repository attributes.
The range's readability is checked independently before
and after the scan. From 0.9.4 (FIX-150), the scanner also reads, before
gitleaks runs, every commit, tree and blob the push carries, checking each
against its id, and the range's patches exactly as gitleaks reads them, the
parents' sides included. If either read fails or stops early, at a missing,
corrupt or truncated object, or gitleaks reports that its own read of the history
failed, which it does without changing its exit status, the scan is incomplete
and the push refuses. Before 0.9.4 such an object stopped gitleaks' read with no
finding, and the scan passed even when an older commit of the range held a
secret. Every git process of the scan ignores the clone's color, root commit,
signature, merge and submodule display settings and git's trace variables, each of
which changes what gitleaks reads, and, as every git process on a repository
Vericairn did not create does (FIX-147), runs without the system configuration, with
an empty global configuration and a hooks path of its own, and with the clone's
fsmonitor, pager and other program settings overridden. It also drops every git
variable that the push's own git processes drop, taken from the same list: those
naming another repository, work tree, index, object store, shallow file, grafts file
or replacement references, those limiting where git looks for a repository, and on
Windows those redirecting git's standard streams; and every configuration variable,
keeping only the settings the scan forces. Before 0.9.4 a shallow file or another
repository named in the pushing process's environment could show git a shorter
history than the push carries, so that a commit of the push went unscanned. From
0.9.4 (FIX-160), every process of the scan, gitleaks and git alike, runs in an empty
folder the scan creates for itself in the temporary directory, and that folder is
gitleaks' source. Git names the clone's git directory from the clone once; every
later process reads that directory through `GIT_DIR` alone, with the empty folder as
its work tree. From 0.9.7 the processes that scan the commits' messages, authors and
committers name a repository in the scan's own folder instead. Gitleaks applies only
the rules and the empty ignore file the scan writes: no `.gitleaksignore` or `.gitleaks.toml` in the clone's working tree,
committed or not, or in its git directory, and no `GITLEAKS_CONFIG` or
`GITLEAKS_CONFIG_TOML` in the runtime's environment, changes what it reports. The
scan's processes also drop every `GITLEAKS_` variable and every inherited git
variable besides the settings the scan forces. Before 0.9.4 gitleaks scanned the
clone's working tree and applied a `.gitleaksignore` found there, so a file naming a
finding's fingerprint, committed or not, let a checked push that carried the secret
pass with no finding. A clone used with `changes push` or `operator record` before
0.9.4 can be checked for a `.gitleaksignore` at its root, now or in the history it
pushed, and each range pushed from it scanned again. The report on the files
contains only a finding count. The one on the commits' messages and authors also
holds the line, the columns and the rule of each finding, and is deleted with the
scan's folder. The recorded scan contains the tool, version, range, verdict and
count, never matched text, findings or process output. Findings, an unavailable
scanner, a timeout, an unreadable range or an incomplete report refuse the push.

Before pushing, the adapter rechecks the local head, remote head and range. It
pushes only the pinned commit to the named branch, with an explicit remote-head
lease, without following tags or pushing submodules. It then records an
observation of the remote branch. A successful process exit alone does not
establish that the intended head is there. An opening requires a recorded
successful scanned push of the same repository, branch and head; the GitHub
provider also checks the pushed head before opening. From 0.9.7 (CODE-177),
`changes push` holds instead of pushing, so `changes open` opens only a head whose
push `operator record` made or a runtime before 0.9.7 recorded.

Before 0.8.3, a checked push ran git with the clone's own configuration and
the user's system and global configuration, including files they include; a
clone used with `changes push` under 0.8.0 through 0.8.2 can be checked for
`url.` rewrites, hooks and proxy settings at each of those levels, and each
pushed branch compared with the head Vericairn recorded. From 0.8.3, a checked
push's git processes load no system or global configuration, and its remote
access runs from a private repository that reads the clone's objects but none
of the clone's configuration, so the clone's address rewrites, transport
settings and hooks never apply. Only the remote's own protocol is allowed:
https for GitHub, or a repository on this machine. From the user's system and
global configuration, git takes only the credential helpers and the TLS trust
settings (`http.sslBackend`, `http.sslCAInfo`, `http.sslCAPath` and the
Schannel options), for the remote access alone; a proxy comes from the
environment, such as `HTTPS_PROXY`. From 0.9.4 (FIX-147), the adapter's reads
of the clone start as every git process on a repository Vericairn did not
create does: with an empty global configuration and a hooks path of their own,
the clone's fsmonitor, pager and other program settings overridden, and no
missing object fetched. gh uses the user's own configuration and login. The
runtime has no token parameter, does not request a token, and does not retain
authentication output.

From 0.9.4 (CODE-81), every git process of a checked push, the adapter's reads
and pushes and the secret scan's reads, gitleaks' own git included, reads
grafts from a file that never exists, so a clone's `info/grafts` cannot
misreport a commit's parents. The scan's reads also ignore replace objects, the
commit-graph, reachability bitmaps and the multi-pack-index, as the adapter's
reads already did. Before 0.9.4 a graft in the clone could make the
fast-forward check accept a remote head that was not an ancestor, so the leased
push overwrote the remote branch, and could hide a commit of the range from the
scan, the message check and the disclosure hold while the push, which reads the
real objects, delivered it. A clone used with `changes push` before 0.9.4 can be
checked for an `info/grafts` file, and each pushed branch compared with the head
Vericairn recorded.

### Commit messages and authors in the scan (0.9.7)

From 0.9.7 (FIX-250), the scan reads the message, the author and the committer of
every commit the push carries that its target does not hold, by the same rules as the
lines the commits add. It reads the author and the committer with their names and
addresses, and any other line of the commit's header, such as a merged signed tag. It
leaves out only the ids that git writes there: those of the tree and the parents, and
that of the object a merged tag names. Before 0.9.7 it read the added lines alone, so a
credential in one of these texts was pushed after a scan that passed.
`changes scan --history` finds those that a repository already holds.

Most rules accept a credential only before a space, a quote or the end of its line, and
git closes an address with a bracket. The scan therefore also reads each person's name,
the address and the parts around its at signs on lines of their own, for the author, the
committer, a merged tag's tagger and trailers such as `Co-authored-by`. The scan of a
[whole history](#make-a-repository-public-097) reads them in the same way.

A finding there refuses the push as one in a file does. The answer and the record hold
the count of findings and name neither the text nor its place. If the files of the
range hold no secret, read its messages and authors with
`git log --format=raw <base>..<head>`. Change the message or the author of that commit
before it is pushed.

If the remote branch already holds the commit, the credential has left. Revoke it first.
Then push the corrected commits on a new branch. The old branch stays refused, because
the commit stays in its range, and a pushed branch is never rewritten.

A passed scan is no proof that a message or an author holds no credential. Keep credentials
out of them, and revoke one that was written there. The scan of a push has these limits here:

- In running text most rules accept a credential only before a space, a quote, a semicolon
  or the end of its line. One that a comma, a full stop or a bracket follows is missed for
  about half of the kinds that were tried, in a message as in a file.
- A line such as `From:` or `Author:` in a message, and a co-author whose address stands on
  the next line, are read as running text, so most rules miss a credential between brackets
  there. In an address, most rules also miss one that a plus sign or a point follows.
- It reads a message by its bytes. A message in an encoding that is not based on ASCII,
  such as IBM037, can hide a credential from the scan while `git log` shows it. The scan
  of a whole history has this limit too.
- It does not read the names of files, folders, branches and tags. The scan of a whole
  history does.

If a message or an author cannot be read whole, such as a message that holds a zero
byte, the scan is incomplete and the push refuses.

The scan only reads the clone. It puts these texts into its own folder,
`vericairn-scan-` and an id in the temporary folder, which only the account that runs it
can open. It deletes the folder when it ends, fails or is canceled. On macOS and Linux
it also does so when a termination signal or a hang-up ends its process, such as when the
terminal window is closed. A process that was started with the termination signal ignored
goes on after that signal, but its scan ends incomplete and the push is refused. The
folder stays, with every message and author of the range, when the process is killed
outright, as `kill -9` does, or the machine stops. On Windows it also stays when the
console window is closed or the process is ended from outside. Delete such a folder
yourself.

### Disclosure holds (0.9.0)

A work order can carry `"disclosure": "held"`, for example a security fix whose nature must not be public before its release.
While it is held, a checked push to a repository whose resource records `"visibility": "public"` is refused before anything is
pushed if the push's commit messages or added lines contain the work order's key as a whole word, or a distinctive phrase of
its title, intent or scope. Case, Unicode compatibility forms (full-width letters, ligatures such as `ﬁ`, circled and
mathematical letters), whitespace and a sentence's closing punctuation are normalized for matching: line breaks fold to one space,
so a phrase wrapped across consecutive added lines matches. Two wrappings escape it (FIX-137's residual): a phrase split between an
added line and an unchanged one, since added lines are read without their context, and a phrase wrapped across lines that each
begin with a marker, such as `>`, `//` or `#` in quoted text, comments and headings, since the marker stays between its words. From
0.9.2 the text is compared after Unicode NFKC normalization and full case folding computed by Vericairn itself from pinned Unicode 16.0.0 tables, the same
on every platform and build. A phrase shorter than 24 characters, or one another current work order also uses, such as a standard closing step,
is not matched on its own. The check applies whoever authored the commits.

From 0.9.4 (FIX-137, decision 01M7PNCMA3V2ZQG2ZK9V7NBEJK), the git adapter reads every message and every added line of every
commit the push carries that its target branch does not already hold, whatever the clone's settings and attributes, or reads
nothing and the push is refused. Each commit's own diff against its parent is read, so text one commit adds and a later one
removes, which the push still publishes in its history, is read. The diffs are read by git's plumbing, which no log or diff
display setting of the clone changes: a root commit, such as one an unrelated history brings in by a merge, is read against
the empty tree whatever `log.showRoot` says, and a commit other than a merge whose tree differs from its parent's, or a root
whose tree is not empty, must show at least one file, judged from the trees, or the read refuses. The patches have a bound of
their own, 64 MiB for them all together, several times a release's documentation set; a push beyond it is refused while a
hold is in force. A merge commit's own lines are read from its dense combined diff: a line added against every one of its
parents is the merge's own text, read even when a later commit removes it, while a line one parent already holds was added by
a commit of that parent, read on its own or already in the repository. Messages are read in UTF-8 whatever the clone's
`i18n.logOutputEncoding`, without notes or mailmap. Every file is read as text: neither a NUL byte, a `-diff` or binary
attribute, committed or the clone's own, nor a `core.bigFileThreshold` below the file's size turns its added lines into
"Binary files differ"; renames and copies are not detected, so a moved file's lines read as added. A diff line is a file
header only before the first hunk of its file, so an added line whose own text begins with `++` is read. An added line
holding NUL characters, as each line of a UTF-16 or UTF-32 file does when read as UTF-8, is read again with them removed, so
held text stored in such a file is matched by its letters; text without NUL characters reads only as itself, so this second
reading adds nothing for an ordinary file. Before 0.9.4 each of those let held text through: text a later commit of the push
removed, the added lines of a file git called binary, an added line beginning with `++`, held text in a UTF-16 or UTF-32
file, and every message under a clone that set its log output encoding to UTF-16.

The hold ends when the release that carries the work order (its placement) is recorded as published; what that release
discloses stays the operator's choice. A push to a private repository is not held. If a hold is in force and the push adapter
cannot read the push's text, the push is refused.

From 0.9.7 (CODE-100), the hold treats the repository as public when the resource records public visibility or the host
reports it. The guard also applies the public hold if it cannot read host visibility. Both the guard and checked dispatch
refuse with `change.visibility-mismatch` when the host reports public and the resource records a different visibility.

From 0.9.4 (FIX-137), one push may carry the held text before then: the carrying release's documentation set, with the held
fixes it carries, once the operator has approved that release's Security section for the held work order, as the release
procedure merges the set just before the candidate's submission. Every other push that would add the held text stays refused
until the release is published, including one made after that approval and one that carries the set beside other changes.
Before 0.9.4 the hold ended only at publication, so a checked push refused the release's own documentation set when it carried
a held fix's guide text.

- **The set, unmerged.** The push must be a checked push of the product the release belongs to. Its head holds
  `docs/releases/<version>/manifest.json`, a `vericairn.docs/1` manifest of the carrying release's version, and its target
  branch's head holds none, as while the set's pull request is open.
- **Nothing but the set and its held fixes.** Every commit the push carries that its target branch does not already hold is
  either a held fix of that release, whose subject line begins with the key of a work order held and placed in that release and
  a colon, exactly as the estate's commits are titled (`FIX-90: ...`), or changes documentation only. A held fix may change any
  path; a mention of the key elsewhere, in another case or joined to more characters (`fix-90:`, `FIX-90_followup:`) is not a
  held fix. Documentation is a Markdown, JSON or plain-text file under `docs/` outside any hidden directory, other than a
  `global.json`, and the root's `README.md` and `llms.txt`, none of which can bring code into the build; and the root's
  `Directory.Build.props`, which the release flow changes to set the new version, only when the head's file differs from the
  target branch's file in nothing but the value of its one `<VersionPrefix>` line. A merge commit counts only for the paths
  that differ from every one of its parents, so taking in the target adds nothing. A push that carries the manifest beside any
  other change is not the set, whatever its branch; a version change with other build settings rides in a held fix or a
  separate push.
- **The approval.** The operator approves the Security section for each held work order in the forms the release practice
  writes. The ask's subject is the release's carrier work order and its question begins exactly with
  `Approve the Security section of <version>`, the version ending there (what follows cannot continue a version, so a question
  about `9.9.90` or `9.9.9-rc.1` does not ask about `9.9.9`), for example
  `Approve the Security section of 9.9.9 as drafted, covering FIX-90?`. The operator's decision answering it records, among
  its effects, exactly `The Security section of <version> is approved for <key>.` for each held work order it covers, such
  as `The Security section of 9.9.9 is approved for FIX-90.`, and names those work orders among the work orders it affects.
  The decision must be decided and recorded after the held work order's current revision, and no ask about the carrier may
  still wait, open or notified. An answer to any other question about the carrier, such as one that mentions the Security
  section in passing, approves nothing; neither does a decision without that effect for the work order, such as one that
  declines the section, nor one that does not name it, nor one made before the work order was last revised, such as before
  it was placed in the release or marked held: ask the operator again. The forms are read, not the section's bytes, which
  `insert --expected-hash` checks when the set is prepared.
- **The reads.** The push adapter reads the manifest and `Directory.Build.props` at the head and the target head only,
  without the clone's filters, and the carried commits' messages and paths separately, each within its own bound
  (`IPushAdapter.FileText`, `CommitMessages` and `ChangedPaths`); paths are read only while an approval could let a set pass,
  and exactly as git names them. An adapter that reads any of them not at all never lets a set pass, and a read that fails
  refuses the push. A refusal of a push while such an approval stands says that only the push carrying the set, with nothing
  but documentation and the release's held fixes, may carry the held text, and why this push is not it: no set or a merged
  one, an unreadable read, a commit by its id that is not a held fix and changes more than documentation, or a build file
  that changes more than the version.

### Commit messages (0.9.4)

From 0.9.4 (CODE-81), a checked push reads the message of every commit it carries that its target branch does not already
hold, merge commits and trailers included, before anything is pushed, and matches it against the estate's [blocked
terms](policies.md#blocked-terms-090), the same list and the same whole-term matching that records and generated documents
meet. A match refuses the push, to any repository, public or not. Where an estate policy sets the level to `warn` ([commit
messages](policies.md#commit-messages-094)), the push goes ahead, and its response and recorded evidence say which commits
carried a term. A term only in a file's content is not this check's concern; the secret scan and the disclosure hold read the
pushed lines. From 0.9.7 the [secret scan](#commit-messages-and-authors-in-the-scan-097) also looks for credentials in the
messages, by its own rules. A commit the target branch already holds, as the remote reported its head when the push was
prepared, is in the repository already: a branch that takes in a newer target, with its merge commits that carry no required
trailer, is checked only for its own commits.

A version 1 estate policy may also require an exact trailer line, such as a `Signed-off-by:` line, on every pushed commit. A commit
whose closing paragraph lacks that exact line is refused, as is one whose closing paragraph carries the line's token with other
text, an altered form of it; trailing whitespace and carriage returns do not count. The trailer is required whatever the level.
The exact required line is exempt from the blocked terms, since the estate requires its text.

The refusal names the commit and the estate policy whose list or trailer it concerns, by the policy's identity, and never the
matched text or the trailer, so the operation that records the refusal never repeats a term. The push's operation records, as
evidence, how many of its commits were checked and, at the `warn` level, the commits that carried a term and the policies
that set the level. From 0.9.7, the push adapter must read every carried message
through `IPushAdapter.CommitMessages` even when no message filter is active. An
incomplete or unavailable read refuses the checked push.

`changes merge` matches the message of the merge commit it would create against the same terms at the same level, before
anything is merged: `Merge pull request #<number> from <owner>/<branch>`, then the pull request's title as the host reports
it. While the estate declares a blocked term, the merge creates its merge commit with exactly that message, so the
repository's default message, which may add the pull request's description, never replaces the message checked. A merge
through a required merge queue cannot set the message, and the queue's merge commit may carry the pull request's description
where the repository's setting adds it: the check then reads that message with the description, as the host reports both when
the merge observes the pull request, and a pull request whose title or description cannot be observed is refused. A title or
description edited after that observation, before the queue builds its merge commit, is not checked. The required trailer
applies to the carried commits. Before dispatching a direct merge or enqueue, the runtime rechecks the effective message
policy, including any addition or removal of a blocked-term list. When a list is active, it also rechecks the exact trailer
lines exempt from blocked-term matching. A change limited to the estate's trailer policy lets the merge continue
when neither check has an active list and the selected repository declaration remains current.
From 0.9.7, `operator record` uses the selected
repository's effective trailer requirements. It chooses exact lines that pass
the current message judgment before storing the record or creating its commit.
Before dispatching a new push, it checks the retained commit's actual message against
the current policy. A refusal on that path asks the operator to reconcile the action.
On recovery, it observes an earlier dispatched push or reuses its recorded success
and continues the original action.

## The pre-push guard (0.9.7)

`sources clone` installs the guard when it registers the checkout. To add a further
clone, run `vericairn --estate <root> changes guard --install <path>`. Supply
`--repository <resource-id>` if more than one resource matches. An existing hook
requires `--keep-existing`. On Windows, Git checks `pre-push` first and falls back
to `pre-push.exe`. The installer can retain an executable regular hook when
`pre-push.before-vericairn` is free. After the guard passes, it runs the verified
saved copy of the script or native hook with the arguments received by the
shim and supplies its standard input through a pipe. On Windows, Git starts
the shim through its bundled shell, whose argument parsing takes place before
the guard can capture the arguments. A native kept hook receives the shim's
arguments. Compared with Git's direct native launch, the shell can cut off a
quoted argument after about 8,186 bytes with `MSYS=glob` or with `MSYS` unset,
expand a bracket pattern matching a file with `MSYS=glob` or with `MSYS`
unset, or change embedded double quotes with doubled trailing backslashes
with `MSYS=noglob`. These five cases pass the argument check. With `MSYS=glob`
or `MSYS` unset, a bracket pattern matching two or more files expands into
extra arguments. The guard refuses the push without running the kept hook.
Rename the remote or set `MSYS=noglob` and retry.

On Unix the guard first looks for a protected executable snapshot location
under the temporary directory, then tries the hooks directory. Each resolved
ancestor must belong to root or the invoking account, with write access
limited to those accounts. A sticky world-writable directory is permitted
when the invoking account owns the next component. The guard creates an
owner-only directory and verifies the snapshot inside it before execution.
If neither location qualifies, the push stops and doctor reports the same
snapshot condition. The guard attempts cleanup when the hook finishes. If
cleanup fails, the hook's exit status stands and the guard reports the cleanup
failure. Guard runs and doctor sweep verified leftovers in the clone's hooks
directory and the current temporary root. They find leftovers in another
temporary root when that root is used again. [CERT secure directory rule](https://cmu-sei.github.io/secure-coding-standards/sei-cert-c-coding-standard/recommendations/input-output-fio/fio15-c/)

The hook sees the saved copy's path as its own name. Adapt hooks that depend
on their own name or location. Removing the guard restores the original hook
name and bytes.

The kept hook receives the exported environment from the shim's first
command. The snapshot stays in an anonymous pipe and process memory for
the hook invocation. On Unix, the guard passes the captured entries byte for
byte at process start. On Windows the guard supplies the captured entries as
a Unicode environment block, retaining case-distinct names and their values.
The kept hook receives the original presence and value
of the Windows argument conversion setting, including an empty value.
The override applies only to the guard launcher. Launcher and transport
variables are excluded from the kept hook's environment.

Shell startup can set `PWD` and `SHLVL` on macOS, and `PWD` on Linux with
`SHLVL` also set when `/bin/sh` is Bash. In Git for Windows, shell startup
can set `PWD`, `SHLVL`, and `TERM`, and the shell runtime can supply
`MSYSTEM`, `SYSTEMROOT`, and `WINDIR`. MSYS can convert path values in
`PATH`, `ORIGINAL_PATH`, `HOME`, `SHELL`, `LD_LIBRARY_PATH`, `TMPDIR`,
`TMP`, and `TEMP`. At startup it can normalize the spelling of
`COMMONPROGRAMFILES`, `COMSPEC`, `MSYSTEM`, `PATH`, `PROGRAMFILES`,
`SYSTEMDRIVE`, `SYSTEMROOT`, `TEMP`, `TMP`, and `WINDIR` to uppercase.
It can represent a native drive directory entry named `=X:` as `!X:`.
The interpreter used to start a kept Windows script can make the same
startup changes. Its `-c` dispatch also initializes `BASH_EXECUTION_STRING`.

Dash omits exported names that are invalid shell identifiers. When Git already
exports shell-owned entries, dash also initializes `IFS`, `OPTIND` and
`PPID`. The Bash versions used for `sh` can initialize or clear
`BASH`, `BASHOPTS`, `BASH_VERSION`, `BASH_VERSINFO`, `BASH_SUBSHELL`,
`BASH_COMMAND`, `BASH_EXECUTION_STRING`, `COMP_WORDBREAKS`, `HISTCMD`, `IFS`, `LINENO`, `OLDPWD`,
`OPTERR`, `OPTIND`, `POSIXLY_CORRECT`, `PPID`, `PS1`, `PS2`, `RANDOM`
and `SHELLOPTS`.

On Unix the guard supports single-account checkouts. Installation and doctor
require the invoking account to own the Git administration and hooks
directories. They refuse configured group or wider Git sharing, shared
directory write permissions, and Git administration or hooks directories
that another account can reach and access. The access check includes Linux
POSIX ACLs and macOS extended ACLs. On macOS, a grant is treated as possible
sharing when access depends on unverified group membership or overlapping
principals. A shared checkout root with private administration qualifies
only when other accounts cannot replace the administration entry. Restrict
write and search access at the checkout root or use a private checkout.
The clone's own hooks
directory must be effective. Remove an overriding
`core.hooksPath` before installing. From Git 2.98, an effective
`hook.pre-push.enabled=false` also disables the traditional hook. Install
and doctor report disabled coverage, checked pushes refuse it, and
workspace preparation and settlement check the event. Git versions before
2.98 continue to run traditional hooks under that setting. A verified linked
worktree shares its registered clone's guard when the event and the clone's
hooks directory are effective for the worktree. If doctor reports a registration without a verified checkout
identity, rerun `sources clone <recorded-path> --resource <resource-id>`. If
another clone has replaced the original registration, use
`changes guard --install <recorded-path> --repository <resource-id>` as
directed by doctor. Both routes can migrate an older path inside a checkout
to its containing root. They verify the working tree, its Git administration,
and the original resource revision before updating the hook or inventory.

The hook reads the estate and the push's remote and ref updates. It protects the
declared target or, for an undeclared repository, the remote's default branch.
By default it refuses tags and non-fast-forward branch updates. A push that names
the target is refused for that before anything else is judged. Deleting another
branch is allowed. The guard uses the checked push's coverage, commit-message
checks, secret scanner and disclosure hold. From 0.9.7 the scanner reads each
commit's [message, author and committer](#commit-messages-and-authors-in-the-scan-097)
too, and the refusal of a finding says what to do about one there. An approved
branch exemption can permit a confirmed non-fast-forward update. An approved tag
setting allows lightweight tags pointing directly to commits and tag deletions.
The disclosure hold checks the full published tag ref as well as its exact
commit range, including a tag on a commit the target already holds. The scanner
covers commit ranges, so publishing an annotated tag or a tag that
points to another object is refused. Ref updates outside branches and tags are
always refused. The guard applies the [workflow policy](#workflow-policy-097) when
the covered range changes workflow files, action files or the selected allow list.
A workflow refusal reports `guard.workflow`.

A public repository needs
[one completed scan of its history](#first-push-to-an-already-public-repository-097)
on record before its first push, also before one that only deletes a branch. What
that scan found does not hold a later push, unless the pushed branch has a finding
that the target does not have.

A repository on a host that no installed provider serves needs no declaration,
and no declared provider can resolve one. Remove its entry from the product's
`changes.repositories`, or `changes` itself if it is the only entry. The guard then
uses the estate's defaults and protects the remote's default branch.

When the guard is declared off, its fast-forward and message policy judgments
are off. The required remote, target, range, complete message read, secret scan,
disclosure, and workflow policy checks still apply. A push is also still refused
when the host shows the repository to the public and its record does not say so, and
when a public repository has no
[completed scan of its history](#first-push-to-an-already-public-repository-097) on
record. The guard prints the setting, reason and decision for relaxations it applies.
Missing inputs, failed reads and timeouts stop the push. The guard writes no
operation record.

The guard checks visibility for the bound destination, including repositories
with no product declaration. If the provider's visibility read is unavailable,
the guard reports that it applied the public disclosure hold. Sign in to the
provider and retry where a visibility reader is available. Otherwise, verify
visibility on the host and scan and revise the resource if the repository is
public. The outside-record check for the estate repository applies when the
record or host says public. The guard treats the repository as recorded public
if any current resource for the bound destination records public visibility. This
includes resources the hook and product declarations do not name. It asks for
[one completed scan](#first-push-to-an-already-public-repository-097) of that resource.

From 0.9.7 (CODE-177), `changes push` records a held push and
sends no commits, so it no longer makes an exact, recorded checked push. In 0.9.7
only `operator record` makes one, for the record it commits ([Push and open](#push-and-open)).

`vericairn doctor` and `doctor --json` report the hook status of every known clone,
including registrations that a newer checkout replaced. A first enrollment
stays pending until the shim is published and verified. Doctor can finish an
interrupted replacement of a verified managed hook. If enrollment was
interrupted, rerun the enrollment at the recorded checkout with the original
options. If a source resource was superseded, doctor gives the command for
the current revision after checking that the checkout and both resource
revisions agree on provenance. If that check fails, restore the verified
checkout or reconcile the resource declaration before resuming. If the
interruption happened before the staging file's identity was saved, enrollment
retries at a fresh staging name and leaves the unverified entry for manual recovery.
If the installed command moved during enrollment, retrying settles the journal
and refreshes the shim for the current command before reporting success.
`doctor --repair-guard` updates a verified shim with a stale launcher or a
recognized prior contract. It preserves foreign hooks. An unrecognized older
shim format requires manual recovery.

Use the recorded clone root with `changes guard --remove <path>`. The command
accepts verified system path aliases, refuses ambiguous paths containing a
parent component (`..`), and checks the recorded checkout and its Git
administration before restoring a retained hook. An unknown path is refused.
A redirected or unreadable recorded path stays tracked and is reported as stale
or unreadable. If the managed shim is missing and the saved hook remains, the
entry stays tracked for recovery. Doctor reports an absent additional clone
as absent. Its inventory entry stays tracked. The clone must be present at
the recorded root for removal to verify its checkout and Git administration.
If removal stopped after restoring the hook, retry the same removal command
to finish the inventory update. A registered clone stays visible to doctor
after removal.

Managed agent workspaces refuse every push through a separate guard and emit
`workspace.guard-changed` at settlement if the hook, setting, or effective Git
administration changed or could not be verified.
Git can skip hooks and an untracked clone can push without this hook. The guard
acts on Git invocations that run it. A checked push still covers unrecorded
commits that reach the branch by another route.

## Merge and observe

```sh
vericairn changes merge --product <product-id> --repository code --pull-request <number> --head <commit> --by <principal-id>
vericairn changes observe --operation <operation-id> --by <principal-id>
```

A merge first records its intent and a separate observation of the pull request.
Every required check must be present and every reported check must have completed
successfully at the expected head. Missing, pending, failed, skipped, unknown or
stale-head checks refuse the merge, as do incomplete pagination, a changed head,
a different target, a closed pull request and an absent requirement declaration.
The merge also needs a recorded, successful scanned push of that exact head to the
pull request's branch. Before 0.9.7, a pull request opened elsewhere was pushed with
`changes push` first. From 0.9.7 (CODE-177), `changes push` holds the push instead,
so that push is one `operator record` made or one a runtime before 0.9.7 recorded.
From 0.9.4 (FIX-154) that push must be complete, as
[Coverage](#coverage-094) describes.
Fork pull requests are not supported by this provider.

The successful check inventory is recorded before the merge request. GitHub's
request uses the synchronous merge API through `gh`, with its atomic `sha`
condition (the head pin corresponding to `--match-head-commit`). It cannot enable
auto-merge. From 0.9.3 a target branch that requires a merge queue is entered
through its queue instead, as [Required merge queues](#required-merge-queues-093)
describes; before 0.9.3 such a repository refused the merge.
A response that does not identify a confirmed merge commit remains uncertain.
When the provider later confirms the exact pull request, head, target branch
and merge commit, `changes observe` can use the head checks recorded before
dispatch even if the provider can no longer read those checks.
After a confirmed merge, another operation observes
the target branch's push runs and jobs at that exact merge commit. It never
substitutes the target branch's newest run. A known failure records an ask to
the operator. Pending or incomplete target checks remain pending or uncertain;
`changes observe` can record their later result without repeating the merge.

Each command observes once. Inspect its operation id and call `changes observe`
again when checks are still running. A merge command can report a confirmed
merge with `ok: false` while its target checks remain incomplete or failed.
The response's `status` describes the effect; `checkStatus` describes the target
checks, or is `queued` while a change waits in a merge queue. The CLI's exit code
is zero only when `ok` is true. `--json` retains both states and the record
references, including refusals.

### Checked-push host status (0.9.7)

The operator-record workflow records a complete checked push's exact remote
head before the provider sets `vericairn/checked-push` to success on that commit. The
request has a fixed description and carries no estate record ID. If its result
is held by outbound policy or unconfirmed, the push remains `observed-success`.
Run `changes observe` with the push's operation ID to confirm the branch head
and request the status again under the current actor's outbound policy. This
can write a commit status on the host. When the clone has no local handoff
receipt, the retry requires a signed operation chain that proves the completed
push and a fresh observation of its exact head at the remote branch. It checks
the branch again after signing the status intent. The response names missing
proof in text and JSON. A held status intent records
its exposure facts and the applicable review guidance.

Standalone push intents stay held under the Software Domain Pack policy.

List-form declarations default to `settings.hostStatus: required` and include
`vericairn/checked-push` in `requiredChecks`. An ordinary target's host rules
require the same context. With CODE-99's reader support, the operator can
sign a product revision carrying `settings.requiresReader: true` and
`hostStatus: none`. The matching relaxation names the reason and the operator's
earlier decision. Historical declarations with `hostStatus: none` and no
activation marker keep the default. Existing single-form declarations opt in
by naming the status in `requiredChecks`. An embedded runtime can obtain the
Software Domain Pack's checked-change policy from its configured checked-push
provider.

#### Queue job contract

Queue repositories keep the status in the declaration's pull-request
`requiredChecks`. Add the check `vericairn-checked-push` to `queueChecks` and
require that check in the host's target rules. The workflow lives at
`.github/workflows/vericairn-checked-push.yml`. The queue job reports on
`merge_group` at the group's exact commit and needs only read access to
repository and pull-request metadata and commit statuses. It verifies a
successful `vericairn/checked-push` commit status on the exact head of every
pull request in that group. Missing members, missing or unsuccessful statuses,
incomplete reads, and stale group or head information fail the job. A rebuilt
group needs its own result. The checked merge verifies the raw status at the
pull request's head and the job's result at the group that lands. Qualify the
host's pull-request report and queue-group report together before making the
job required, as in CI-11. Operator recovery needs a fresh exact host
observation when the saved queue receipt predates source qualification. A
complete signed receipt with the passing qualification can settle recovery
from its recorded checks.

This is an example of such a workflow for GitHub, for a queue that makes merge
commits:

```yaml
name: Vericairn checked push
on:
  pull_request:
  merge_group:
permissions:
  contents: read
  statuses: read
jobs:
  members:
    name: vericairn-checked-push
    if: github.event_name == 'merge_group'
    runs-on: ubuntu-latest
    steps:
      - name: Require the status on every pull request in the group
        shell: bash
        env:
          GH_TOKEN: ${{ github.token }}
          REPO: ${{ github.repository }}
          TARGET: ${{ github.event.merge_group.base_ref }}
          GROUP: ${{ github.event.merge_group.head_sha }}
        run: |
          set -euo pipefail
          fail() { echo "$1"; exit 1; }
          commit="$GROUP"
          target="$(gh api "repos/$REPO/commits/${TARGET#refs/}" --jq .sha)"
          [ "$commit" != "$target" ] || fail "The group holds no pull request."
          while [ "$commit" != "$target" ]; do
            parents="$(gh api "repos/$REPO/commits/$commit" --jq '[.parents[].sha] | join(" ")')"
            read -r before head more <<< "$parents"
            [ -n "$head" ] && [ -z "$more" ] || fail "$commit does not merge one pull request."
            state="$(gh api "repos/$REPO/commits/$head/status?per_page=100" \
              --jq '.statuses[] | select(.context == "vericairn/checked-push") | .state')"
            [ "$state" = success ] || fail "$head has no successful vericairn/checked-push status."
            commit="$before"
          done
```

The job walks from the group's commit back to the target. The second parent of
each merge commit on the way is a pull request's exact head, and that head has
to carry the status. On a pull request itself the job reports as skipped, so
that the change can enter the queue.

When you push this workflow, the [workflow policy](#workflow-policy-097) judges
it and every other workflow of the repository. It asks for an action allow list
at the commit that you push: `.github/workflows/actions.allow`, or the path that
the repository's entry selects. This workflow uses no action, so a list that is
there needs no change. If there is none, add it in the same push. It can stay
empty if the repository has no other workflow. Otherwise the policy's rules hold
for the others too: list the full pin of each action that they use.

Try the workflow on your own host before you require its job.

The host accepts status writes from principals and workflows with status-write
access. The group uses the workflow as it exists at the group commit.
For a repository that requires the checked-push status, the checked merge
records when the pinned pull request changes that workflow. The target audit
also raises landed changes to the queue job's workflow.

### Audit a declared target (0.9.7)

```sh
vericairn changes audit --product <product-id> --repository code --by <principal-id>
vericairn changes audit --product <product-id> --repository code --by <operator-id> --from <commit>
```

The audit compares the target's first-parent history with recorded checked
merges, including queue landings. It reads from proven coverage, the first
recorded checked merge's target basis, or the exact starting commit the
operator supplies. The starting commit is excluded. Every checked merge
attempts the audit for its declared target after the landing is confirmed.
When the provider cannot establish history or another required observation,
the audit identifies the target and the gap, and the confirmed merge stands.
An incomplete receipt advances no coverage, and neither does an audit on
demand. A complete audit of a merge that found something advances it once its
ask is recorded.

The signed `change-observe` operation of kind `target-history` records the
range, counts, and findings. It names the unmatched commits it can place,
including direct pushes and outside queue landings. A checked merge gets
credit only for commits its own branch brought in. The audit also records
landed changes to the queue job, the resource revision used to compare
recorded and host visibility, and relevant host-rule drift, with each declared
requirement that the host does not meet. Visibility raises a finding when the
host reports public and the resource records another visibility. Other
visibility differences stay in the observation as evidence. An audit with
findings raises one ask, pinned to that exact audit, about all that it found.

The GitHub provider reads the range from the host's comparison and retries a
failed history request once unless the read is stopped. When the host does not
answer the comparison, or a part of its answer is unreadable, the provider
reads the branch's own list of commits instead. It also reads the starting
commit's own list, which shows where a rewritten branch left it. The two lists
together are read up to 10,000 commits. If the commit history read still cannot
finish, the audit names the landings it read and the side commits it can place
with certainty. A branch that left the starting commit so far back that the
lists end before they meet can then have landings named that were there before,
and so can one whose starting commit's own list could not be read. The finding
gives the host's total commit count for the audited range when available and
says when the count is unknown.

Each new audit asks again about what it finds, also when nothing changed and an
earlier ask names the same. An answer to an earlier ask does not change that.

- `changes audit` reads the target each time and asks about all that it finds.
  Without `--from` it starts at the first recorded checked merge's target basis.
- A checked merge is audited when its landing is confirmed. Its audit names what
  is after its start.
- `changes observe` of a merge audits it again while its newest audit is
  incomplete, when an audit of it was interrupted, or when a target run has
  shown since then which queue group brought it in. Otherwise it gives the
  newest audit and its ask.
- An operator action audits its merge after the landing and once more when its
  wait ends. When the target run had passed at the landing, one audit is enough.
  Each audit raises its own ask.

A part of the history that could not be read, a rewritten branch, and a host
setting that does not meet the declaration are asked about at every audit until
they are put right. A queue workflow or a host setting that could not be read
keeps the audit incomplete and raises no ask by itself. While a merge's audit is
incomplete, coverage stays where it was. The next merge's audit then starts at
the same commit and names the same commits again.

A checked merge's audit says nothing about a commit that a complete audit of an
earlier merge named, also when the branch lost that commit and has it again. So
run `changes audit` after a branch was put back: it names every commit without a
checked merge that the branch has after its start.

An older merge can still have an incomplete audit when a later merge is audited
past it. `changes observe` of the older merge then starts after the later one.
When the branch was put back to the older merge, the answer says that the target
may have been rewritten. When it was not put back, the answer says that the
older merge was not found, although the branch has it.

Audits of one target are recorded in the order in which they read it. An audit
that another process overtook while it read reads the target again, up to three
times, and is then reported as pending.

The ask's question says first what is wrong: the gap, with a possible rewrite,
and each unmet host requirement. Then come the counts, and then the commits. If
the question reaches its length limit, it states how many unmatched commits and
queue workflow changes it leaves out. The operator's ask view shows all that the
pinned observation found. If the audit receipt was stored and the ask write was
interrupted, run
`changes observe --operation <audit-id> --by <principal-id>` to finish that
audit's ask from the retained observation. The next audit of the same target,
on demand or at a checked merge, also records the missing ask before it adds
newer findings.

While `operator record` or `operator unfinished --finish` waits for a target
run, each poll carries the existing audit and ask. The command audits the
target once when the wait ends. The action completes only when the command that
completes it has itself looked at the target after the target run that passed
was on record. An audit that another process recorded does not take the place
of that look. If the look is interrupted, or the command's own deadline passes
while it reads, it records nothing. The answer then shows the earlier audit and
ask, says which audit is pending, and leaves the action unfinished. Run
`operator unfinished --finish` again to make it.

An ask that an earlier audit lost can be recovered while an operator action is
open. When the action's operator runs the command that recovers it, the ask
travels with the action's
[trail](operator-actions.md#the-push-and-merge-trail-reaches-the-estate-093).
This holds for every command, in any process on the same clone, and for one that
looks at the action's merge later. An ask that an agent recovers is the agent's
own record, and the open action does not carry it. Commit it first, then finish
the action.

The audit detects discrepancies after landing. It names what the branch has at
the time of the read, so no audit names a commit that is on the branch only
between two audits. A rewrite or a push from an older copy can leave the
starting commit off the target's first-parent line. The audit reports the
continuity gap and names the newly reachable commits it can place. Its findings
about the queue job's workflow cover those commits only. A rewrite can also put
a commit that the earlier history already held on the first-parent line, with a
workflow change that an earlier merge had left out. The audit does not name
that change. After a rewrite, read
`.github/workflows/vericairn-checked-push.yml` at the target's tip and compare
it with the same file at the last commit that was audited. When the two
histories share no commit, every commit on the branch is new. The audit names
them all within two limits: the 10,000 commits of the lists, and about 4,200
commits in one signed record. It says when it did not read or keep everything.
When the list cannot be read either, it names the branch's tip and says that
the rest is unread. After a rewrite that dropped the last audited commit, the
audit of each checked merge reports the rewrite and asks again, and coverage
stays open in 0.9.7. Closing that gap, and asking once about a finding that did
not change, is planned for 0.9.8.

### Required merge queues (0.9.3)

From 0.9.3, `changes merge` merges into a target branch that requires a merge
queue by enqueueing the change, where it refused the repository before. The
observation of the pull request before the merge also records whether its target
branch requires a merge queue and the pull request's place in it, as target
facts: `mergeQueue`, `queue` (`absent`, `queued`, `unmergeable`, `failed` or
`removed`), `queueHead`, the pull request's own head read with that place, and,
when the host gives them, `queueGroup`, the commit of the merge group the queue
built, `queueReason` and `queueRemovedAt` for its latest removal. The same
authority, the same required checks at the exact head and the same scanned push
admit the change. A requirement that cannot be observed completely, or a pull
request already in the queue, refuses the merge before anything is requested.

The merge then records the queue as its route, with the target fact
`mergeQueue` set to `required`, and its dispatch is the enqueue request at the
pinned head: GitHub's `enqueuePullRequest` with `expectedHeadOid`, through `gh`,
so a head that moved is never enqueued and nothing merges at once. An
observation confirms the change's place: the pull request has an entry in the
queue, and its own head, read with the entry and again from the pull request,
is the pinned head. The entry's group commit is recorded beside it and never
taken for the head, and the host may name none before it builds a group. The
command then answers with `status` `dispatched`, `checkStatus` `queued` and
`ok` false. A lost or unconfirmed receipt leaves the merge `uncertain`.

`changes observe --operation <merge-id> --by <principal-id>` records the queue's outcome against the
same merge, each time in a new observation that reads the change's place in the
queue first and its pull request after it, so a merge between the two reads
shows as merged, never as an open change out of the queue:

- merged: the merge is `observed-success` at its merge commit, and its target
  run is observed as below;
- still queued at the pinned head: the merge stays `dispatched`, with
  `checkStatus` `queued`; observe it again later;
- not merged, on the host's positive evidence about this attempt: the entry
  still listed as unable to merge at the pinned head, a removal from the queue
  that the host dates after this attempt's dispatch (`failed` for a failure such
  as of checks or a conflict, `removed` otherwise), the pull request closed, or
  its head moved from the pinned head. The merge is a `known-failure` whose
  summary says which, with the host's reason token. A retry needs
  `--reconciliation`, fresh checks and a scanned push, and enqueues the same
  pinned head again; if the pull request reads merged at the pinned head by
  then, the retry sends nothing. It can record the merge if fresh head checks
  pass. If those checks are unavailable, use
  `changes observe --operation <merge-id> --by <principal-id>` to confirm the
  landing with the original dispatch's recorded checks.
- anything else, such as a change out of the queue with no removal dated after
  its dispatch while its pull request does not yet read merged, or with only an
  earlier removal: the merge is `uncertain`. It is never retried until a later
  observation settles it or the operator's `--cancel` reconciles it, as for any
  uncertain effect.

From 0.9.5 (FIX-173), the GitHub provider reads a removal's reason as GitHub
sends it. Its pull request timeline records reasons such as `failed_checks`,
`merge_conflict` and `merged`; the upper-case reasons GitHub documents for its
`dequeued` webhook, such as `CI_FAILURE`, read alike. A removal for failed
checks is `failed`, so the merge's summary says the queue took the change out
for a failure (`FAILED_CHECKS`), where 0.9.3 and 0.9.4 read it as `removed`.
The removal GitHub records beside each merge its queue makes (`merged`) takes
nothing out unmerged: the place reads `absent`, with that reason, and the merge
stays `uncertain` until its pull request reads merged, where before, a pull
request that did not read merged yet at that moment settled it as a
`known-failure`.

A retry keeps its route. A merge recorded through the queue is refused if the
branch no longer requires one; push a new head to merge it directly.

For a merge the queue made, the target observation reads the queue's runs of
exactly the merge commit (event `merge_group`, on the queue's read-only branch
for the target) as well as the branch's push runs of that commit, and never a
newer commit's run. A queue that merges changes in groups runs only a group's
head: a merge commit inside a group has no run of its own. Its target
observation then reads the runs of the group that landed it, by that group's
exact head commit, recorded as `queueGroup`: GitHub's provider finds the merge
queue's push to the branch whose range holds the merge commit, among the latest
twenty, and takes the commit after it. When that group cannot be established,
the commit's own empty inventory stands and the target checks stay pending;
observe again, or settle the target run on the host. A check the push run
skipped counts when a check of the same name passed at the same commit, as when
Vericairn's own push run skips a commit its queue run passed. Every other check
must pass, and every required check must be present.

`operator record` waits for the queue within `--wait-seconds` as it waits for
checks, observing a change whose outcome is still unconfirmed again in the same
way. Its unfinished action shows the stage `merge-queued` once the change's
place in the queue is confirmed, and `merge-uncertain` before then. When a
queued merge stops unmerged or unconfirmed, its next step names `changes
observe --operation <merge-id>`, and a rerun with `--reconciliation` observes
the queued merge again before any retry.

## Interruption and retry

An intent without a receipt, or an interrupted request that may have reached the
host, holds that operation's identity. A new head cannot bypass an unresolved
effect for the same branch or pull request. Observe the original operation
before retrying. Absence and failed observations never prove that an earlier
request had no effect. There is no automatic cancellation of an uncertain effect.
An operator who has established that the original intent had no effect can record
that reconciliation with `changes observe --operation <id> --by <operator>
--cancel <explanation>`. This cancels only the recorded intent; it sends no remote
cancellation. A confirmed successful effect cannot be canceled. A later retry
still needs `--reconciliation` and fresh checks or a fresh scan.

A known failure before any effect can be retried with `--reconciliation`,
describing how the earlier attempt was settled. The retry records a new durable
claim and reruns the scan or check observation. The old evidence remains in the
revision chain. A re-push recorded under the single form in 0.9.5 keeps its
recorded identity for deduplication and retry reconciliation. A failed prerequisite
observation has an uncertain observation record and a refused effect. The record
shows that the operation stopped at the prerequisite observation.

Route writes through one runtime. As with release submission, the service gate
coordinates one service instance, not independently running writers or repository
synchronization. Observations and provider processes run outside that gate.

## Contracts

`IPullRequestProvider` implements `vericairn.provider.pull-request/1` for opening,
observing, merging with a head pin and observing the target run. From 0.9.3 it
adds `ObserveQueue`, `Enqueue` and `ObserveQueuedTarget` for required merge
queues, with default implementations that report no queue required, refuse an
enqueue before any request and read the push runs alone, so a provider written
before them keeps working. The GitHub
implementation uses bounded gh processes; `MemoryPullRequestProvider` is an
independent in-memory implementation for controlled use. `IPushAdapter` implements
`vericairn.adapter.push/1`; `ISecretScanner` implements `vericairn.scanner.secrets/1`.
From 0.9.4 (FIX-154) the runtime prepares and pushes through the `Prepare` and
`Push` overloads that take the heads of the branch's complete recorded pushes; their
default implementations refuse, so an adapter written before them takes no checked
push rather than choosing a base of its own. `GitPushAdapter`'s overloads without
those heads scan from the merge base with the target.
The host registers implementations explicitly. An unavailable declared provider
is refused; the runtime never chooses a replacement destination.

The API routes are `POST /v1/changes/push`, `/open`, `/merge`, `/observe`, and
`/audit`, and `/scan`. Their SDK methods are `ChangesPush`, `ChangesOpen`, `ChangesMerge`,
`ChangesObserve`, `ChangesAudit`, and `ChangesScan`, with matching request types and a shared
`ChangeResponse`. Each has a cancellable `Async` counterpart. The push, open,
merge, audit, and scan requests accept the optional `repository` key. Push also
accepts `worktree`, an absolute path to the checkout on the runtime machine.
Audit accepts `from`, an exact starting commit chosen by the operator. Use
`Repository`, `Worktree`, and `From` on the SDK request objects. The on-demand
audit returns its `observation` and any `ask`. Merge and merge recovery responses
can carry `audit` and `auditAsk` alongside separate target-run results. An
interrupted observation leaves the original effect to reconcile before a retry.
The generated API description and CLI reference include this additive surface.
