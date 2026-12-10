# Command-line reference

## Stored records awaiting companion recovery

When a record was stored but its companion publication was interrupted&#44; the daemon answers HTTP &#96;200&#96; with both &#96;written&#96; &#40;path&#44; id&#44; hash&#41; and a &#96;reconcile&#45;required&#96; problem&#46; The SDK preserves the receipt and recovery problem&#46; &#96;WriteOutcome&#46;Ok&#96; is false because companion publication remains incomplete&#59; the record is already stored&#46;

The CLI reports the same outcome through the embedded runtime and the daemon&#58; the receipt on standard output&#44; the recovery diagnostic on standard error&#44; and exit code &#96;2&#96;&#46; With &#96;&#45;&#45;json&#96;&#44; standard output remains the existing object with &#96;path&#96;&#44; &#96;id&#96; and &#96;hash&#96;&#59; the diagnostic is not added to that object&#46; Workbench shows the written identity and the recovery action&#46; MCP retains both &#96;written&#96; and &#96;problem&#96; in its JSON text&#44; with &#96;isError&#58; true&#96; to signal incomplete recovery&#44; never a refusal of the stored record&#46;

The batch journal retains the pending companion outputs&#46; Reopen the estate or run &#96;docs regenerate&#96; to recover them under the original identity&#59; never resubmit the stored record&#46; A genuine refusal still has no written receipt and keeps its existing status and diagnostic&#46; See [API outcomes](api-v1.md#outcomes-and-problems).

## Interrupted client requests

An interrupted client request writes its diagnostic to standard error&#46; It does not emit a replacement JSON result on standard output&#46; Existing command names&#44; options&#44; help and successful JSON responses are unchanged&#46;

| Outcome | Exit code | Diagnostic |
|---|---|---|
| `timed-out` | `124` | `error: The request timed out.` |
| `cancelled` | `130` | `error: The request was cancelled.` |
| `unavailable` | `2` | `error: The runtime is unavailable.` |

When an effect may have happened, the diagnostic also says: `The outcome is unknown; reconcile the original operation before retrying.`

A definite refusal keeps its diagnostic and exit code &#96;2&#96;&#59; it is never called unavailable or of unknown outcome&#46; Existing structured refusal responses keep their representation&#46;

Caller cancellation &#40;including Ctrl&#43;C for ordinary requests&#41; and a per&#45;operation deadline are separate outcomes&#46; Cancellation does not undo an effect&#44; and these clients do not retry it&#46; Foreground worker following still interprets Ctrl&#43;C as a request to stop the original run&#59; runtime serving still interprets it as a request to stop the service&#46; Their requests remain subject to deadlines&#46;

## Root options

- `-?, -h, /?, /h, --help`: Show help and usage information&#46; Applies to subcommands&#46;
- `--version`: Show version information
- `-e, --estate <estate>`: Path to the estate repository root&#46; Applies to subcommands&#46; Default&#58; the current directory&#46;
- `--embedded`: Run the operation in this command&#44; for interactive review and signing on the runtime&#39;s Mac&#46; Applies to subcommands&#46;
- `--json`: Machine&#45;readable output&#46; Applies to subcommands&#46;
- `--as <as>`: Principal id for mcp serve&#59; its admitted device on this machine signs the writes&#46; Without it only the read&#45;only tools are listed&#46;
- `--recipient <recipient>`: The person addressed by human presentation &#40;ULID&#41;&#59; omitted means estate defaults&#44; never an inferred person&#46; Applies to subcommands&#46;
- `--for-assignment <for-assignment>`: Exact assignment for the recipient&#39;s communication override&#46; Applies to subcommands&#46;
- `--depth <depth>`: One&#45;view depth&#58; short&#44; standard or comprehensive&#46; Canonical &#45;&#45;json is independent of depth&#46; Applies to subcommands&#46;

## `vericairn ask`

Show what waits on a principal&#44; or on every principal&#58; the asks still open or notified&#44; at most three in one delivery with the recommendation first and the consequence of leaving each unanswered&#44; the rest waiting in order&#46; Reading them answers nothing&#59; an ask is answered by a decision of the principal it is put to that names it in its answers&#46;

Usage: `vericairn ask [options]`

Options:

- `--to <to>`: The principal asked &#40;ULID&#41;&#59; every principal when omitted&#46;

## `vericairn changes`

Record checked pushes&#44; pull requests&#44; pinned merges and their observations&#46;

Usage: `vericairn changes [command] [options]`

Verbs: `push`, `open`, `merge`, `observe`

### `vericairn changes merge`

Observe every declared check at the exact head&#44; merge pinned to that head&#44; or enqueue it where the target branch requires a merge queue&#44; then observe the target run&#46;

Usage: `vericairn changes merge [options]`

Options:

- `--product <product>`: Product record id declaring the repository&#44; provider&#44; target branch and required checks&#46; Required&#46;
- `--pull-request <pull-request>`: Pull request number at the declared destination&#46; Required&#46;
- `--head <head>`: Exact commit expected at the branch or pull request head&#46; Required&#46;
- `--by <by>`: Principal id with repository&#45;write authority in force&#46; Required&#46;
- `--reconciliation <reconciliation>`: How the previous known failure under this identity was settled&#59; required for a retry&#46;

### `vericairn changes observe`

Observe the original change&#44; or cancel or resume its stopped intent&#46;

Usage: `vericairn changes observe [options]`

Options:

- `--operation <operation>`: Recorded push&#44; opening or merge operation id to observe under its original pins&#46; Required&#46;
- `--by <by>`: Principal id with repository&#45;write authority in force&#46; Required&#46;
- `--cancel <cancel>`: Operator&#39;s explicit reconciliation that the original intent had no effect&#59; cancels only the recorded intent&#46;
- `--resume`: Dispatch the exact stopped intent after the operator closes its request with rendered&#44; presence&#45;signed approval&#46;

### `vericairn changes open`

Open a pull request from an exact head with a recorded successful scanned push&#46;

Usage: `vericairn changes open [options]`

Options:

- `--product <product>`: Product record id declaring the repository&#44; provider&#44; target branch and required checks&#46; Required&#46;
- `--branch <branch>`: The branch to push or open&#44; in the declared repository&#46; Required&#46;
- `--head <head>`: Exact commit expected at the branch or pull request head&#46; Required&#46;
- `--title <title>`: Title of the pull request&#46; Required&#46;
- `--body <body>`: Body of the pull request&#46; Required&#46;
- `--by <by>`: Principal id with repository&#45;write authority in force&#46; Required&#46;
- `--reconciliation <reconciliation>`: How the previous known failure under this identity was settled&#59; required for a retry&#46;

### `vericairn changes push`

Record intent&#44; scan exactly the commits&#44; then push the pinned head and record its observed outcome&#46;

Usage: `vericairn changes push [options]`

Options:

- `--product <product>`: Product record id declaring the repository&#44; provider&#44; target branch and required checks&#46; Required&#46;
- `--branch <branch>`: The branch to push or open&#44; in the declared repository&#46; Required&#46;
- `--head <head>`: Exact commit expected at the branch or pull request head&#46; Required&#46;
- `--by <by>`: Principal id with repository&#45;write authority in force&#46; Required&#46;
- `--reconciliation <reconciliation>`: How the previous known failure under this identity was settled&#59; required for a retry&#46;

## `vericairn check`

Run a check and record its evidence as a verification of the exact commit&#44; or observe a workflow run&#46;

Usage: `vericairn check [command] [options]`

Verbs: `run`, `observe`

### `vericairn check observe`

Observe a workflow run at its host and record it as automation&#39;s verification of the commit it built&#46;

Usage: `vericairn check observe [options]`

Options:

- `--resource <resource>`: Resource record id of the repository checked&#46; Required&#46;
- `--repository <repository>`: Where the run is &#40;for GitHub&#44; owner&#47;name&#41;&#59; the resource&#39;s recorded location when omitted&#46;
- `--provider <provider>`: The provider that observes the run&#59; the one serving the resource&#39;s recorded location when omitted&#46;
- `--run <run>`: Workflow run id&#46; Required&#46;
- `--workflow <workflow>`: Workflow file the run belongs to&#46; Default&#58; ci&#46;yml&#46;
- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;

### `vericairn check run`

Run a command in a repository and record a verification&#58; commit&#44; command&#44; environment&#44; exit code&#44; duration and output as evidence&#46;

Usage: `vericairn check run <command>... [options]`

Arguments:

- `<command>...`: The command and its arguments&#59; put &#45;&#45; before it&#46;

Options:

- `--resource <resource>`: Resource record id of the repository checked&#46; Required&#46;
- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--in <in>`: Working tree the command runs in&#46; Default&#58; the current directory&#46;
- `--role <role>`: self&#44; independent&#45;agent&#44; operator or automation&#46; Default&#58; self&#46;
- `--summary <summary>`: What the check establishes&#44; in your words&#59; the observed exit and duration are recorded regardless&#46;
- `--timeout <timeout>`: Seconds after which the command is stopped and its result recorded as unknown&#46; Default&#58; 3600&#46;

## `vericairn communication`

Inspect or change attributable personal communication settings&#46; Remote does not show them yet&#46;

Usage: `vericairn communication [command] [options]`

Verbs: `show`, `set`, `reset`, `delegate`

### `vericairn communication delegate`

Explicitly grant or revoke changes to one&#39;s own communication setting&#59; grants no other permission&#46;

Usage: `vericairn communication delegate [options]`

Options:

- `--as <as>`: The recipient granting consent&#46; Required&#46;
- `--to <to>`: The delegated principal&#46; Required&#46;
- `--revoke`: Revoke the current delegation&#46;
- `--expected <expected>`: Expected prior delegation hash&#59; required when revising a grant&#46;
- `--expires <expires>`: Expiry as a UTC record timestamp&#46;

### `vericairn communication reset`

Reset this complete scope to inheritance as a new record&#46;

Usage: `vericairn communication reset [options]`

Options:

- `--as <as>`: Actual author&#59; defaults to their own setting unless &#45;&#45;recipient names another person&#46; Required&#46;
- `--scope <scope>`: person&#44; estate&#44; or assignment &#40;also selected by &#45;&#45;for&#45;assignment&#41;&#46; Default&#58; person&#46;
- `--expected <expected>`: Expected prior revision hash&#44; or absent to require no existing profile&#46; Without it the command reads the current revision before applying the named fields&#46;
- `--authority <authority>`: Explicit communication&#45;delegation record for a delegated change&#46;
- `--basis <basis>`: Exact decision being explicitly adopted&#59; does not grant delegated authority&#46;
- `--progress <progress>`: none&#44; completion&#45;and&#45;need&#44; milestones&#44; verbose&#44; or inherit&#46;
- `--status <status>`: short&#44; standard&#44; comprehensive&#44; or inherit&#46;
- `--decisions <decisions>`: Decision lead depth&#44; or inherit&#46;
- `--results <results>`: Result explanation depth&#44; or inherit&#46;
- `--handoffs <handoffs>`: Handoff introduction depth&#44; or inherit&#46;

### `vericairn communication set`

Change the named fields&#44; preserving the others&#59; inherit resets a field&#46;

Usage: `vericairn communication set [options]`

Options:

- `--as <as>`: Actual author&#59; defaults to their own setting unless &#45;&#45;recipient names another person&#46; Required&#46;
- `--scope <scope>`: person&#44; estate&#44; or assignment &#40;also selected by &#45;&#45;for&#45;assignment&#41;&#46; Default&#58; person&#46;
- `--expected <expected>`: Expected prior revision hash&#44; or absent to require no existing profile&#46; Without it the command reads the current revision before applying the named fields&#46;
- `--authority <authority>`: Explicit communication&#45;delegation record for a delegated change&#46;
- `--basis <basis>`: Exact decision being explicitly adopted&#59; does not grant delegated authority&#46;
- `--progress <progress>`: none&#44; completion&#45;and&#45;need&#44; milestones&#44; verbose&#44; or inherit&#46;
- `--status <status>`: short&#44; standard&#44; comprehensive&#44; or inherit&#46;
- `--decisions <decisions>`: Decision lead depth&#44; or inherit&#46;
- `--results <results>`: Result explanation depth&#44; or inherit&#46;
- `--handoffs <handoffs>`: Handoff introduction depth&#44; or inherit&#46;
- `--availability <availability>`: From 0&#46;9&#46;4&#44; a person&#39;s own scope at record format 3&#58; available&#44; away &#40;with &#45;&#45;away&#45;until&#41;&#44; or inherit&#46;
- `--away-until <away-until>`: From 0&#46;9&#46;4&#58; when an away person is back&#44; a UTC time such as 2026&#45;12&#45;02T09&#58;00&#58;00Z&#46;
- `--away-from <away-from>`: From 0&#46;9&#46;4&#58; when an absence begins&#59; at once when omitted&#46;
- `--quiet-hours <quiet-hours>`: From 0&#46;9&#46;4&#58; a JSON file of quiet hours &#40;zone&#44; windows of days&#44; start and end&#44; and optional breakthrough categories&#41;&#44; &#45; for standard input&#44; or inherit&#46;

### `vericairn communication show`

Show effective values&#44; contributing revisions&#44; conflicts and freshness&#46;

Usage: `vericairn communication show [options]`

Options:

- `--preview`: Show the shared status&#44; decision&#44; result and handoff examples&#46;

## `vericairn connections`

The runtimes this machine reaches over the local network&#58; add one by pairing with a code&#44; list them with their state&#44; and remove one&#46; Kept for this user on this machine&#44; never in a repository&#46;

Usage: `vericairn connections [command] [options]`

Verbs: `add`, `list`, `remove`

### `vericairn connections add`

Pair this machine with the runtime at an address using a code an administrator issued&#58; the runtime proves it knows the code and who it is&#44; this machine makes its device key and presents it&#44; and the runtime records and admits the device&#46; The connection pins the runtime&#39;s identity&#46;

Usage: `vericairn connections add <address> [options]`

Arguments:

- `<address>`: Where the runtime listens&#58; its address and port&#44; as the pairing code&#39;s administrator gave them&#44; for example 192&#46;168&#46;1&#46;20&#58;7443&#46;

Options:

- `--code <code>`: The pairing code&#44; as shown&#58; four groups of four characters &#40;16 in all&#41;&#46; Required&#46;
- `--name <name>`: This device&#39;s descriptive name&#44; never a machine path&#46; Required&#46;
- `--custody <custody>`: Key custody&#58; default&#44; the strongest this machine offers&#44; or file&#44; cng&#44; secure&#45;enclave or secret&#45;service&#46;
- `--presence <presence>`: Every signature needs its owner&#39;s presence &#40;Secure Enclave custody only&#44; never for an agent&#41;&#46; Default&#58; a person&#39;s device needs it wherever its custody enforces it&#59; &#39;&#45;&#45;presence false&#39; declines&#46;

### `vericairn connections list`

Check every connection now and show its state&#58; current&#44; partial&#44; denied&#44; cached &#40;with when it was last current&#41; or unavailable&#46;

Usage: `vericairn connections list [options]`

### `vericairn connections remove`

Forget a connection on this machine&#46; The device stays admitted until an administrator revokes it&#44; since disconnection is never revocation&#44; and its key stays in this machine&#39;s custody&#46;

Usage: `vericairn connections remove <id> [options]`

Arguments:

- `<id>`: The connection&#39;s id&#44; as listed&#46;

## `vericairn context`

Prepare measured context and retrieve pinned originals under current permission&#46;

Usage: `vericairn context [command] [options]`

Verbs: `catalogue`, `prepare`, `read`

### `vericairn context catalogue`

List the current document revision catalogue without selecting or reading its bodies&#46;

Usage: `vericairn context catalogue [options]`

### `vericairn context prepare`

Compute the context package for a work order without writing&#46;

Usage: `vericairn context prepare <work-order> [options]`

Arguments:

- `<work-order>`:

Options:

- `--max-bytes <max-bytes>`: Remaining context input allocation in bytes&#44; separate from the run spending cap&#46; Mandatory overflow is refused&#46;
- `--search <search>`: A search query&#44; after the explicit selection&#58; its top three new candidates become optional sources pinned by exact hash&#44; and the manifest records the search&#46; Repeatable&#44; at most five&#59; candidates grant no authority&#46;

### `vericairn context read`

Read and verify a pinned original&#44; never silently its latest revision&#46;

Usage: `vericairn context read <pin> [options]`

Arguments:

- `<pin>`: Self&#45;contained pinned identity from the package&#46;

Options:

- `--source <source>`: Legacy manifest handles are unavailable&#59; prepare context again for a pin&#46;
- `--original`: Return only the pinned original&#46; Required&#46;
- `--out <out>`: Write exact bytes to a new file&#59; never overwrite&#46;

## `vericairn decisions`

List or show decisions&#44; or record an operator answer with its design document pins&#46;

Usage: `vericairn decisions [<id>] [command] [options]`

Arguments:

- `<id>`: Decision record id &#40;any revision&#41;&#59; omit to list&#46;

Verbs: `new`

### `vericairn decisions new`

Record an operator&#39;s supplied answer with its exact words&#44; answer time and complete changed design document pins&#46;

Usage: `vericairn decisions new [options]`

Options:

- `--by <by>`: Recording principal id&#46; Required&#46;
- `--ask <ask>`: Ask record id&#59; its recipient is the deciding operator&#46; Required&#46;
- `--statement <statement>`: The operator&#39;s exact words&#44; preserved verbatim&#46; Required&#46;
- `--answered-at <answered-at>`: When the operator answered&#44; as a UTC timestamp with second precision&#46; Required&#46;
- `--base <base>`: Full local commit before the design changes&#59; includes changes through the current working tree&#46; Required&#46;
- `--title <title>`: Short decision title&#46; Required&#46;
- `--summary <summary>`: What was decided&#46; Required&#46;
- `--synthesis <synthesis>`: Context&#44; decision&#44; consequences and limits&#46; Required&#46;
- `--effect <effect>`: Concrete effect&#59; repeat for each&#46; At least one is required&#46;
- `--document <document>`: Changed design file path&#59; repeat for each&#46; Must exactly match the change from &#45;&#45;base&#46;
- `--affects <affects>`: Affected work&#45;order id&#59; repeat for each&#46;
- `--not-authorized <not-authorized>`: What the answer does not authorize&#59; repeat for each&#46;
- `--stake <stake>`: low&#44; medium&#44; high or critical&#46; Default&#58; low&#46;
- `--decided-at <decided-at>`: Defaults to the answer time&#59; a later time is refused&#46;
- `--expected-ask <expected-ask>`: Expected hash of the current ask revision&#46;

## `vericairn devices`

Device keys&#58; create a device for a principal on this machine&#44; pair one on another machine&#44; list&#44; admit&#44; revoke&#44; rename and rotate&#44; and the operator&#39;s recovery device&#59; from 0&#46;9&#46;4 a device owner&#39;s presence setting and the presence session ledger&#46;

Usage: `vericairn devices [command] [options]`

Verbs: `create`, `list`, `admit`, `revoke`, `reach`, `recovery`, `pair`, `writes`, `presence`, `sessions`, `rename`, `rotate`

### `vericairn devices admit`

Admit a device to author records in this estate &#40;operator or &#39;administer&#39; scope&#41;&#46;

Usage: `vericairn devices admit <device> [options]`

Arguments:

- `<device>`: Device record id&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--note <note>`: Why the device is admitted&#46; Required&#46;
- `--recovery <recovery>`: Sign with the operator&#39;s recovery key in this file&#44; when no admitted device of the operator is left&#59; asks for its passphrase&#46; Every use stays in &#39;status&#39; until the operator reviews it&#46;
- `--passphrase-stdin`: Read the recovery key&#39;s passphrase from the first line of standard input instead of the terminal&#46;

### `vericairn devices create`

Generate a key on this machine and record the device&#44; signed by its own key&#46;

Usage: `vericairn devices create [options]`

Options:

- `--principal <principal>`: The principal this device acts for&#46; Required&#46;
- `--name <name>`: Descriptive device name&#44; never a machine path&#46; Required&#46;
- `--custody <custody>`: Key custody&#58; default&#44; the strongest this machine offers &#40;CNG on Windows&#59; the Secure Enclave on a Mac that has one&#59; the secret service on Linux where one runs&#59; else an owner&#45;only file&#41;&#44; or file&#44; cng&#44; secure&#45;enclave or secret&#45;service&#46;
- `--presence <presence>`: Every signature needs its owner&#39;s presence &#40;Touch ID or the login password&#59; Secure Enclave custody only&#44; never for an agent&#41;&#46; Default&#58; a person&#39;s device needs it wherever its custody enforces it&#59; &#39;&#45;&#45;presence false&#39; declines&#46;
- `--profile <profile>`: Permitted connectivity profile&#59; repeatable &#40;default&#58; embedded&#41;&#46;
- `--purpose <purpose>`: signing &#40;default&#41; or run &#40;an agent device for bound worker MCP servers&#44; from record format 3&#41;&#46;

### `vericairn devices list`

List device records with their admission state and whether their key is held here&#46;

Usage: `vericairn devices list [options]`

### `vericairn devices pair`

Issue a pairing code for a new device on another machine&#58; 16 characters&#44; valid ten minutes&#44; for one device and five attempts&#46; Entered there with &#39;vericairn connections add&#39;&#44; it records the device with the key it presents and admits it under your authority &#40;needs the runtime serving the local&#45;network profile&#41;&#46;

Usage: `vericairn devices pair [options]`

Options:

- `--principal <principal>`: The principal the new device will act for&#46; Required&#46;
- `--by <by>`: The administrator&#58; the operator&#44; or a principal holding the &#39;administer&#39; scope&#44; whose admitted device on this machine signs the admission&#46; Required&#46;
- `--profile <profile>`: A connectivity profile the device will be permitted&#59; repeatable &#40;default&#58; local&#45;network&#41;&#46;

### `vericairn devices presence`

From 0&#46;9&#46;4&#58; choose&#44; on the machine holding a person&#39;s device key&#44; whether its signatures ask one presence check per signature or one per operator action&#39;s announced list &#40;a presence session&#41;&#44; and the session&#39;s limit&#59; kept owner&#45;only in this user&#39;s machine state&#44; never in a record&#46; Without a choice it shows the device&#39;s setting&#46; The estate&#39;s charter &#40;policies&#46;presence&#41; may ask per&#45;signature for every device&#44; and the stricter of the two wins&#46;

Usage: `vericairn devices presence <device> [options]`

Arguments:

- `<device>`: Device record id&#58; a device whose key this machine holds&#46;

Options:

- `--per-signature`: Every signature asks its own presence check&#44; as before 0&#46;9&#46;4&#46;
- `--per-action`: An operator action may ask one presence check for the list it announces &#40;the default&#41;&#46;
- `--limit <limit>`: With &#45;&#45;per&#45;action&#44; the longest a presence session lasts after its check&#44; in seconds&#58; 60 to 300 &#40;default 300&#41;&#46;

### `vericairn devices reach`

List a device&#39;s available signatures with cutoff evidence&#44; its presence session lists and observed revocations&#46;

Usage: `vericairn devices reach <device> [options]`

Arguments:

- `<device>`: Device id&#44; or one of its revision ids&#46;

Options:

- `--since <since>`: Inclusive timestamp&#44; for example 2026&#45;11&#45;16T10&#58;00&#58;00Z&#46; Required&#46;

### `vericairn devices recovery`

Make the operator&#39;s recovery device for emergency access&#58; its key is written once to a file&#44; encrypted with a passphrase you type&#44; and never held by this machine&#59; an admitted device of the operator held here admits it &#40;record format 2&#41;&#46;

Usage: `vericairn devices recovery [options]`

Options:

- `--principal <principal>`: The operator the recovery device acts for&#46; Required&#46;
- `--name <name>`: Descriptive name&#44; for example where the key is kept&#59; never a machine path&#46; Required&#46;
- `--output <output>`: New file to write the encrypted key to&#44; outside the estate&#39;s repository&#59; move it off this machine at once&#46; Required&#46;
- `--passphrase-stdin`: Read the recovery key&#39;s passphrase from the first line of standard input instead of the terminal&#46;

### `vericairn devices rename`

Rename a device whose key is held here&#59; it keeps its identity&#44; key and admission &#40;record format 2&#41;&#46;

Usage: `vericairn devices rename <device> [options]`

Arguments:

- `<device>`: Device record id&#46;

Options:

- `--name <name>`: The device&#39;s new descriptive name&#44; never a machine path&#46; Required&#46;

### `vericairn devices revoke`

Revoke a device&#39;s admission from now on&#59; its earlier records stay attributable&#46;

Usage: `vericairn devices revoke <device> [options]`

Arguments:

- `<device>`: Device record id&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--reason <reason>`: Why the admission ends&#46; Required&#46;
- `--recovery <recovery>`: Sign with the operator&#39;s recovery key in this file&#44; when no admitted device of the operator is left&#59; asks for its passphrase&#46; Every use stays in &#39;status&#39; until the operator reviews it&#46;
- `--passphrase-stdin`: Read the recovery key&#39;s passphrase from the first line of standard input instead of the terminal&#46;

### `vericairn devices rotate`

Replace a device&#39;s key with a new one&#44; signed by both keys&#59; the device keeps its identity and admission&#44; and its earlier records stay valid &#40;record format 2&#41;&#46;

Usage: `vericairn devices rotate <device> [options]`

Arguments:

- `<device>`: Device record id&#46;

Options:

- `--custody <custody>`: Custody of the new key&#58; file&#44; cng&#44; secure&#45;enclave&#44; secret&#45;service&#44; or default for the strongest this machine offers &#40;when omitted&#58; the custody the device has&#41;&#46;
- `--presence <presence>`: Every signature with the new key needs its owner&#39;s presence &#40;Secure Enclave custody only&#44; never for an agent&#41;&#59; &#39;&#45;&#45;presence false&#39; removes it&#46; Default&#58; the device&#39;s presence&#44; where the new custody enforces it&#46;

### `vericairn devices sessions`

From 0&#46;9&#46;4&#58; list the presence sessions this machine&#39;s runtime opened or tried to open for the estate&#44; from its owner&#45;only ledger&#58; each session&#39;s action&#44; device&#44; fingerprint&#44; when and why it opened and ended&#44; the records signed under it by id and hash&#44; and each refusal&#46; The ledger is a diagnostic in this user&#39;s machine state&#44; never a record&#44; an export or a support bundle&#59; no daemon is needed&#46;

Usage: `vericairn devices sessions [<device>] [options]`

Arguments:

- `<device>`: A device&#39;s id&#44; to list its sessions only&#46;

### `vericairn devices writes`

List what paired devices wrote over the local network through this machine&#39;s runtime&#58; when&#44; which device&#44; for which principal&#44; the operation and the record it produced&#46; A record a paired device asks for is signed by a device of the same principal held here&#44; so this is where the paired device behind it is kept&#46; From 0&#46;9&#46;2 it also lists network MCP writes on loopback&#44; which their own device signed&#46;

Usage: `vericairn devices writes [<device>] [options]`

Arguments:

- `<device>`: A paired device&#39;s id&#44; to list its writes only&#46;

## `vericairn docs`

Documentation&#58; a release&#39;s set &#40;its notes from the estate&#39;s records&#44; and the check that a set holds every document its manifest lists&#59; the references are generated by the product&#39;s own build tooling&#41;&#44; and the living documents that stay true as the estate changes&#46;

Usage: `vericairn docs [command] [options]`

Verbs: `notes`, `check`, `living`, `new`, `adopt`, `sections`, `brief`, `pass`, `pin`, `review`, `declare`, `regenerate`, `companions`, `render`

### `vericairn docs adopt`

Attach a pinned template to existing authored bytes&#44; preserving revision history and existing checks&#46;

Usage: `vericairn docs adopt <template> <path> [options]`

Arguments:

- `<template>`:
- `<path>`:

Options:

- `--version <version>`: Exact immutable template version&#46; Required&#46;
- `--by <by>`: Author and instance owner&#46; Required&#46;
- `--expected-content <expected-content>`: SHA&#45;256 of the existing file&#39;s exact bytes&#46; Required&#46;
- `--expected-declaration <expected-declaration>`: Required exact current declaration hash when the document is already living&#46;
- `--title <title>`: Keep the current title by default&#59; an undeclared document uses its file name&#46;
- `--configuration <configuration>`: JSON file containing options&#44; scope and reasoned overrides&#59; rename sections to match existing headings&#46;
- `--level <level>`: Due level for a new declaration only&#59; existing triggers and levels are retained&#46; Default&#58; warn&#46;
- `--preview`: Return the exact proposal and any required migration evidence without signing or writing&#46;
- `--with-regions`: Include template generators in declared regions&#59; existing ownership changes still require their independent migration review&#46;

### `vericairn docs brief`

Export a section&#39;s complete measured context and review criteria&#46;

Usage: `vericairn docs brief <path> [options]`

Arguments:

- `<path>`:

Options:

- `--section <section>`: The section or field identifier&#46; Required&#46;
- `--max-bytes <max-bytes>`: Positive allocation for the complete context&#59; overflow refuses without truncation&#46;
- `--commit <commit>`: Exact commit for a document in another repository&#46;

### `vericairn docs check`

Refuse a documentation set that lacks a document&#44; or a heading for a command&#44; an API operation or a record type its manifest lists&#59; every gap is listed at once&#46;

Usage: `vericairn docs check <directory> [options]`

Arguments:

- `<directory>`: The documentation set to check&#46;

Options:

- `--documents <documents>`: The product&#39;s declaration of the documents every set holds &#40;a JSON array of file names&#41;&#59; the set&#39;s manifest is checked against it&#46;

### `vericairn docs companions`

List installed readable coverage&#44; generator contracts&#44; declared destinations and the exact collection snapshot&#46;

Usage: `vericairn docs companions [options]`

### `vericairn docs declare`

Record or revise the declaration of a living document&#58; its triggers and levels&#44; generated regions&#44; checks and who may clear it&#46;

Usage: `vericairn docs declare [options]`

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--body <body>`: Path to a JSON file holding the living&#45;document declaration&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--supersedes <supersedes>`: The declaration this one revises&#46;

### `vericairn docs living`

List the declared living documents&#58; each one current&#44; due with every trigger newer than its latest clearance&#44; or unavailable&#46;

Usage: `vericairn docs living [options]`

### `vericairn docs new`

Create a living document from an exact template version and lay out its sections&#46;

Usage: `vericairn docs new <template> <path> [options]`

Arguments:

- `<template>`:
- `<path>`:

Options:

- `--version <version>`: Exact template version&#59; instances never follow latest&#46; Required&#46;
- `--by <by>`: Author and instance owner&#46; Required&#46;
- `--title <title>`: Document title&#46; Required&#46;
- `--configuration <configuration>`: JSON file with optional options&#44; scope and overrides&#46;
- `--level <level>`: remind&#44; warn or refuse&#46; Default&#58; warn&#46;

### `vericairn docs notes`

Write release notes from the estate&#39;s records since the previous release&#39;s notes ended&#44; and record their window in the set&#39;s manifest&#46;

Usage: `vericairn docs notes [options]`

Options:

- `--from <from>`: The earlier published release&#39;s version&#59; the notes begin where the notes of its documentation set&#44; the directory it names beside &#45;&#45;out&#44; ended &#40;at its publication when there is no such set&#41;&#46; Required&#46;
- `--to <to>`: The release&#39;s version&#59; its publication ends the notes once it is recorded&#44; the second before they are generated until then&#46; Required&#46;
- `--out <out>`: Directory of the documentation set the notes belong to&#46; Required&#46;
- `--since <since>`: The time the notes begin&#44; for example 2026&#45;10&#45;16T04&#58;29&#58;43Z&#44; no later than the previous set&#39;s end&#59; widens the window to include records the previous set missed and records the chosen start in the manifest&#46;
- `--line <line>`: Select a release line and show backports both into and out of it&#46;

### `vericairn docs pass`

List the documents still due for a publication with covered paths and changes&#44; prepare front&#45;document patches&#44; and optionally assign a selection for review&#46; Never applies or commits patches&#46; With &#45;&#45;before&#44; check the version&#45;tracking guides before a set is frozen&#46;

Usage: `vericairn docs pass <version> [options]`

Arguments:

- `<version>`: Published release version&#59; with &#45;&#45;before&#44; the version being prepared&#46;

Options:

- `--product <product>`: Product id or slug&#44; required when several products published this version&#46;
- `--assign-to <assign-to>`: Reviewer principal id&#58; a person&#44; builder or agent&#46; Requires &#45;&#45;by and a new &#45;&#45;key&#46;
- `--by <by>`: Principal assigning the documents&#44; needing operator or local&#45;engineering authority&#59; with &#45;&#45;before &#45;&#45;record&#44; the principal whose device signs the checks&#46;
- `--key <key>`: New work&#45;order key for this review assignment&#46;
- `--document <document>`: Due declaration id or unambiguous path&#59; repeat to select a group&#46; Omitted selects every due document&#46;
- `--output <output>`: Directory for proposed &#46;patch files&#44; one per selected front document&#46; Existing files are never overwritten&#46;
- `--before`: Check the version&#45;tracking guides before the set is frozen&#58; no earlier release named as the current one&#44; and no preparation wording&#46; Reads files and changes none&#59; records only with &#45;&#45;record&#46;
- `--documents <documents>`: With &#45;&#45;before&#58; the product&#39;s declaration of the documents every set holds&#44; such as docs&#47;releases&#47;documents&#46;json&#46;
- `--guides <guides>`: With &#45;&#45;before&#58; the directory holding the maintained guides&#59; the declaration&#39;s directory&#39;s parent by default&#46;
- `--previous <previous>`: With &#45;&#45;before&#58; an earlier version the guides must not name as current&#59; repeatable&#46; Without it&#44; the estate&#39;s two newest published releases of the product before this version&#44; and any candidate withdrawn since&#46;
- `--record`: With &#45;&#45;before&#58; record each check&#39;s outcome as a verification of the product at the guides&#39; commit&#44; signed by &#45;&#45;by&#39;s device&#44; for the earlier releases the estate records&#46; The guides&#39; clone must be clean&#59; not with &#45;&#45;previous&#46;

### `vericairn docs pin`

Record a document&#39;s next revision&#46; Converted documents regenerate their revision history and hash authored content&#59; existing whole&#45;file pins keep their mode&#46; &#45;&#45;convert&#45;revisions converts the opening history&#46; &#45;&#45;render&#45;template needs an estate template instance or a converted revision history&#44; and refreshes it&#44; also with unchanged authored bytes&#59; a plain whole&#45;file document has neither&#44; and its summary is corrected with records new document&#45;revision&#44; as the living&#45;documents guide shows&#46;

Usage: `vericairn docs pin <path> [options]`

Arguments:

- `<path>`: Normalized repository&#45;relative file path under design&#47; or docs&#47;&#59; &#45;&#45;render&#45;template also admits a root README&#46;md instance&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--summary <summary>`: What this revision is or changes&#46; Required&#46;
- `--title <title>`: Document title&#46; Defaults to the current pin&#39;s title&#44; or the file name without its extension for a first pin&#46;
- `--expected <expected>`: Expected current pin record id &#40;ULID&#41;&#46; A stale or forked pin is refused without recording&#46;
- `--render-template`: Refresh existing template regions or a converted revision history&#44; including when authored bytes are unchanged&#44; in one recoverable batch&#46;
- `--convert-revisions`: Convert the opening hand&#45;written revision history to a generated region&#44; requiring a record for every existing line&#46;
- `--decision <decision>`: Exact decision record carried by this revision&#46;

### `vericairn docs regenerate`

Rewrite an estate document&#39;s generated regions&#44; or a generated document&#44; from their generators&#59; nothing outside the markers changes&#46;

Usage: `vericairn docs regenerate <path> [options]`

Arguments:

- `<path>`: The document&#39;s repository&#45;relative path&#46;

Options:

- `--compare`: Compare fresh bytes and complete membership without writing output&#44; pins or review&#46;
- `--commit <commit>`: Exact external source commit for &#45;&#45;compare&#59; repair remains local&#46;

### `vericairn docs render`

Read a registered item or collection at an explicit revision or snapshot&#59; no output files or records are written&#46;

Usage: `vericairn docs render <generator> [options]`

Arguments:

- `<generator>`: The installed generator identity from docs companions&#46;

Options:

- `--selection <selection>`: item or nested list at &#45;&#45;revision&#59; current or all&#45;revisions at &#45;&#45;snapshot&#46; Required&#46;
- `--revision <revision>`: The exact immutable source record id&#59; never resolved to its successor&#46;
- `--snapshot <snapshot>`: The exact authorized snapshot from docs companions&#46;
- `--page <page>`: One&#45;based page of the same exact selection&#46; Default&#58; 1&#46;
- `--field <field>`: body or a registered nested collection field&#46; Default&#58; body&#46;
- `--index <index>`: all&#44; or the one&#45;based nested member index&#46; Default&#58; all&#46;
- `--audience <audience>`: Requested audience&#59; grants no source access&#46; Default&#58; Internal&#46;
- `--contract <contract>`: Exact output contract version&#46; Default&#58; 1&#46;
- `--declaration <declaration>`: Exact current declaration of a retained source item&#46;
- `--commit <commit>`: Exact repository commit for that declared source&#59; clone head is never substituted&#46;
- `--sources`: Inspect the selected source basis without invoking the generator&#46;

### `vericairn docs review`

Record a review of a living document&#58; the runtime reads its content&#44; records the covered paths&#39; identity and the triggers it answers&#44; and runs its declared checks&#59; a failed check refuses the clearance&#46; A reviewer who did not revise the content records current&#44; whoever revised it&#58; after a builder pins a revision&#44; a separate reviewer clears those exact bytes with &#45;&#45;outcome current&#46;

Usage: `vericairn docs review <path> [options]`

Arguments:

- `<path>`: The document&#39;s repository&#45;relative path&#46;

Options:

- `--by <by>`: The reviewing principal &#40;ULID&#41;&#46; Required&#46;
- `--outcome <outcome>`: current &#40;the reviewer judges that the current exact bytes hold&#44; whoever revised them&#41;&#44; revised &#40;the reviewer declares that it revised the content itself&#44; which counts as self review&#41; or needs&#45;change &#40;it is stale and stays due&#41;&#46; Required&#46;
- `--summary <summary>`: What was checked&#46; Required&#46;
- `--finding <finding>`: A finding&#44; severity&#58;summary with severity error&#44; warning or info&#59; repeatable&#46;
- `--commit <commit>`: For a document of another repository&#44; the commit reviewed&#46;
- `--section <section>`: Review only this template section or field&#46;
- `--fidelity <fidelity>`: For a section review&#58; sketch&#44; draft or final&#46;
- `--judgments <judgments>`: JSON file containing the section&#39;s evaluator judgments array&#44; with exact evidence hashes&#46;
- `--independence <independence>`: For a document of another repository&#44; whose author the estate&#39;s records do not show&#44; the reviewer&#39;s independence of its content&#58; self &#40;the reviewer wrote or revised it&#41;&#44; independent&#45;agent or operator&#46; Default&#58; self for a principal that holds the builder role&#44; else judged from the estate&#39;s records&#46; An estate file&#39;s revisions decide its reviewer&#39;s independence&#44; and a statement that differs is refused&#46;

### `vericairn docs sections`

Show each section&#39;s derived state&#44; required fidelity and evidence&#46;

Usage: `vericairn docs sections <path> [options]`

Arguments:

- `<path>`:

Options:

- `--commit <commit>`: Exact commit for a document in another repository&#46;

## `vericairn doctor`

Check this machine&#39;s prerequisites&#46; With &#45;&#45;json&#44; writes one JSON object with the report&#39;s facts under stable names&#58; version&#44; runtime&#44; git&#44; dotnet&#44; estate&#44; custody&#44; enclave&#44; helper&#44; presence&#44; records&#44; search&#44; daemon and claudeCode&#44; each an object of state &#40;present&#44; missing&#44; unavailable or not&#45;applicable&#41;&#44; value and detail&#44; and stateWarnings&#44; the per&#45;user state whose permissions cannot be restricted&#46; For a configured Claude Code worker&#44; reports installed versus qualified version&#46; Discloses and checks GitHub for a newer published release at most once per 24 hours&#44; shared with Workbench&#59; no identifiers or usage telemetry&#46; Disclosure and upgrade notices go to stderr&#44; leaving stdout and JSON unchanged&#46; Disable with vericairn updates configure &#45;&#45;enabled false&#46; Offline failures keep the cached answer and never fail this command&#46;

Usage: `vericairn doctor [options]`

Options:

- `--setting <setting>`: Claude Code launcher setting command&#61;&lt;executable or JSON array&gt; for its local version probe&#46;

## `vericairn estate`

Create and check estates&#46;

Usage: `vericairn estate [command] [options]`

Verbs: `init`, `bootstrap`, `writing-exceptions`, `check`, `checkpoint`, `first-authority`, `export`, `restore`, `upgrade`, `verify`, `reconcile`, `cache`

### `vericairn estate bootstrap`

Write or refresh this estate&#39;s first&#45;party bootstrap scripts from the installed command line&#46;

Usage: `vericairn estate bootstrap [options]`

Options:

- `--force`: Replace bootstrap files that differ from the shipped first&#45;party copies&#46;

### `vericairn estate cache`

Recover this machine&#39;s derived cache of a repository&#45;synced estate&#46;

Usage: `vericairn estate cache [command] [options]`

Verbs: `rebuild`

#### `vericairn estate cache rebuild`

Rebuild this clone&#39;s derived cache of a repository&#45;synced estate from the repository&#39;s canonical record files&#44; keeping the failed live&#46;db and its &#45;wal and &#45;shm files for diagnosis&#46; Refused for a local&#45;only estate&#44; whose database is canonical&#44; and while a daemon or another command has the estate open&#46;

Usage: `vericairn estate cache rebuild [options]`

### `vericairn estate check`

Validate records&#44; run repository checks and display policy&#44; duty and writing&#45;exception findings with their recorded&#45;time basis&#46; Policy holds are warnings here&#46; Warn when the manifest pins a release below a newer published release known from this estate&#39;s release records or the machine&#45;local cache&#59; use vericairn estate upgrade to review and apply an upgrade&#46; This command makes no release&#45;check request&#44; and a newer&#45;release warning never changes its exit code to an error&#46;

Usage: `vericairn estate check [options]`

Options:

- `--expect <expect>`: A history checkpoint known elsewhere&#44; by id or full content hash &#40;at least sixteen hexadecimal digits of it are accepted&#41;&#44; such as the head another clone shows&#58; refuse this copy&#44; with an error&#44; unless it holds that checkpoint&#44; signed and counting&#46;

### `vericairn estate checkpoint`

Write a history checkpoint now &#40;trigger manual&#41;&#44; signed by your admitted device on this machine&#44; in an estate that has adopted history checkpoints&#59; witnessing grants nothing&#46; With &#45;&#45;adopt&#44; adopt them&#58; the estate&#39;s first checkpoint witnesses every record present and anchors the unsigned records that count today&#44; and only the root operator or a person holding administer signs it&#44; never an agent&#46; &#45;&#45;check shows what would be witnessed and anchored&#44; writing nothing&#46; The runtime also writes checkpoints by itself at upgrades&#44; release submissions&#44; charter revisions and once the unwitnessed tail is due&#46;

Usage: `vericairn estate checkpoint [options]`

Options:

- `--by <by>`: Principal id whose admitted device on this machine signs &#40;required unless &#45;&#45;check&#41;&#59; for &#45;&#45;adopt&#44; the root operator or a person holding administer&#46;
- `--adopt`: Adopt history checkpoints&#58; once&#44; after the upgrade to a release that writes them&#44; as the root operator&#39;s step&#46; Lists each unsigned record it would anchor with its type&#44; date and adding commit&#44; records signed by revoked devices and record files deleted in history&#46;
- `--check`: Show what the checkpoint would witness and&#44; with &#45;&#45;adopt&#44; anchor&#44; signing and writing nothing&#59; with &#45;&#45;adopt it prints the plan hash &#45;&#45;expect&#45;plan names&#46;
- `--expect-plan <expect-plan>`: With &#45;&#45;adopt&#44; the plan hash &#45;&#45;adopt &#45;&#45;check printed&#58; the adoption is refused unless it anchors exactly the records that check listed&#46; Required when the adoption anchors anything&#46;

### `vericairn estate export`

Write a verified export&#58; records&#44; objects&#44; manifest and documents with an inventory&#59; no keys or authority&#46;

Usage: `vericairn estate export [options]`

Options:

- `--out <out>`: Path of the export file to create &#40;never overwritten&#41;&#46; Required&#46;
- `--by <by>`: Principal id recorded as the exporter&#46;

### `vericairn estate first-authority`

List the self&#45;admissions that could be the estate&#39;s first authority&#44; with the evidence for each&#44; or name one of the root operator&#39;s own devices in the manifest&#39;s firstAuthority &#40;0&#46;9&#46;3&#41;&#46; Without &#45;&#45;device or &#45;&#45;admission it lists and writes nothing&#46; With one&#44; &#45;&#45;check shows the change and its plan hash&#44; writing nothing&#59; &#45;&#45;expect&#45;plan with that hash and &#45;&#45;by the root operator writes it&#46; Refused where witnessed history settles the first authority&#44; where the estate&#39;s first authority already works&#44; for a device that is no candidate&#44; for a device&#45;signed request and for anyone but the root operator&#46; Every other self&#45;admission still reads signature&#46;self&#45;admission&#59; removing those records is yours&#46;

Usage: `vericairn estate first-authority [options]`

Options:

- `--device <device>`: A device of the root operator&#39;s whose self&#45;admission to name&#58; its id&#44; or the id of any revision of its line&#46;
- `--admission <admission>`: The self&#45;admission to name&#44; by id&#59; required when the device admitted itself more than once&#46;
- `--check`: Show the change to the manifest and the plan hash &#45;&#45;expect&#45;plan names&#44; writing nothing&#46;
- `--expect-plan <expect-plan>`: The plan hash &#45;&#45;check printed&#58; the change is refused unless the estate still reads as that check read it&#46;
- `--by <by>`: The root operator the first charter names&#59; required to write&#46;

### `vericairn estate init`

Create a new estate&#58; operator principal&#44; charter and manifest&#44; validated together&#44; with first&#45;party bootstrap scripts&#46;

Usage: `vericairn estate init [options]`

Options:

- `--profile <profile>`: Storage profile&#58; repository&#45;synced &#40;records as files in a git repository&#41; or local&#45;only &#40;records in this machine&#39;s live store&#41;&#46; Default&#58; repository&#45;synced&#46;
- `--name <name>`: Estate display name&#46; Required&#46;
- `--slug <slug>`: Estate slug &#40;lower&#45;case kebab&#45;case&#41;&#46; Required&#46;
- `--purpose <purpose>`: Why the estate exists&#46; Required&#46;
- `--operator-name <operator-name>`: Display name of the root operator &#40;a human&#41;&#46; Required&#46;
- `--organization <organization>`: Organization display name&#46; Required&#46;
- `--github <github>`: GitHub organization login&#44; if any&#46;
- `--repository <repository>`: GitHub owner&#47;name of the Vericairn source to pin&#46; Default&#58; Vericairn&#47;vericairn&#46;
- `--commit <commit>`: Commit of the Vericairn source to pin &#40;40 hex digits&#41;&#46; Defaults to the running build&#39;s recorded commit&#59; required when the build records none&#46;
- `--release`: Verify and pin the running published release&#44; including its platform archive&#46;
- `--from <from>`: With &#45;&#45;release&#44; verify downloaded release responses&#44; SHA256SUMS and archive in this directory without network access&#46;
- `--line <line>`: Release line to follow&#46; Default&#58; current&#46;
- `--channel <channel>`: Release channel to follow&#58; stable&#44; lts&#44; prerelease or nightly&#46; Default&#58; stable&#46;

### `vericairn estate reconcile`

List what two diverged copies left to settle&#58; divergent revisions&#44; duplicate keys&#44; duplicate results&#46;

Usage: `vericairn estate reconcile [options]`

### `vericairn estate restore`

Verify an export against its inventory and restore it into an empty directory as a repository&#45;synced estate&#59; authority is not restored&#46;

Usage: `vericairn estate restore [options]`

Options:

- `--from <from>`: Export file&#46; Required&#46;
- `--to <to>`: Empty destination directory&#46; Required&#46;

### `vericairn estate upgrade`

Pin the estate to a published release and apply record&#45;format migrations as one reviewable change with a migration record&#46; From 0&#46;9&#46;4 it first says whether the previous release can still read the estate after it&#44; refuses a one&#45;way upgrade without &#45;&#45;one&#45;way&#44; records a restore point &#40;the estate&#39;s commit and this machine&#39;s local state&#41; before it writes anything&#44; and states how to return to the previous release&#46; Then a daemon of an older release serving the estate on this machine is stopped&#44; and the pinned release&#39;s started in its place when this command line is that release&#44; or the commands to run are named&#59; &#45;&#45;check leaves the runtime alone&#46;

Usage: `vericairn estate upgrade [options]`

Options:

- `--to <to>`: Published version within the followed line and channel or more stable&#44; using that release&#39;s command line&#46; Required&#46;
- `--by <by>`: Principal id applying the upgrade &#40;required unless &#45;&#45;check&#41;&#46;
- `--check`: Show the plan without changing anything&#46;
- `--from <from>`: Verify downloaded release responses&#44; SHA256SUMS and platform archive in this directory on the runtime&#39;s machine&#44; without network access&#46;
- `--line <line>`: Explicitly change the followed release line&#59; omitted&#44; stay on the manifest&#39;s line&#46;
- `--channel <channel>`: Explicitly change the followed channel&#58; stable&#44; lts&#44; prerelease or nightly&#59; omitted&#44; preserve it&#46;
- `--one-way`: From 0&#46;9&#46;4&#58; confirm a one&#45;way upgrade&#44; after which the previous release cannot read the estate&#59; refused without it&#46; The restore point is recorded either way&#46;

### `vericairn estate verify`

After an upgrade&#44; check on this machine that the runtime serving the estate is the release its manifest pins&#44; and that the estate check and status pass with it&#59; record each outcome as a verification of the estate for the pinned release&#44; superseding the earlier one&#46; Stops and starts nothing&#46;

Usage: `vericairn estate verify [options]`

Options:

- `--by <by>`: The principal whose admitted device signs the verifications&#46; Required&#46;

### `vericairn estate writing-exceptions`

Inspect the signed writing registry and every current match&#46;

Usage: `vericairn estate writing-exceptions [command] [options]`

Verbs: `add`, `remove`, `list`, `show`

#### `vericairn estate writing-exceptions add`

Validate and sign one exact writing token entry&#46;

Usage: `vericairn estate writing-exceptions add [options]`

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--body <body>`: Prepared JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;

#### `vericairn estate writing-exceptions list`

List writing entries&#44; removal history&#44; counts and locations&#46;

Usage: `vericairn estate writing-exceptions list [options]`

#### `vericairn estate writing-exceptions remove`

Sign a terminal removal against the expected entry hash&#46;

Usage: `vericairn estate writing-exceptions remove <id> [options]`

Arguments:

- `<id>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--expected <expected>`: Expected current entry hash&#46; Required&#46;
- `--reason <reason>`: Why the entry is removed&#46; Required&#46;
- `--basis <basis>`: Optional JSON authority basis file&#44; or &#39;&#45;&#39; for standard input&#46;

#### `vericairn estate writing-exceptions show`

Show one writing entry and its history by record id&#46;

Usage: `vericairn estate writing-exceptions show <id> [options]`

Arguments:

- `<id>`:

## `vericairn events`

Follow the estate&#39;s events&#58; hints that a record was written or a derived state changed&#44; carrying identities and states but no content&#46; An event is never authority&#59; read its subject before acting&#46;

Usage: `vericairn events [command] [options]`

Verbs: `watch`

### `vericairn events watch`

Follow the event stream of the daemon serving this estate&#44; one line per event&#44; reconnecting from the last cursor until interrupted&#46; Start it before reading the state it complements&#44; or resume with &#45;&#45;after from a cursor&#44; so no change is missed&#46; A reset line means re&#45;read that state&#44; then continue&#46; &#45;&#45;json prints the opening cursor&#44; each envelope and each reset as one JSON object per line&#46;

Usage: `vericairn events watch [options]`

Options:

- `--after <after>`: Resume after this cursor&#58; an event&#39;s&#44; a reset&#39;s or a state read&#39;s eventsCursor&#46; From now when omitted&#46;
- `--kind <kind>`: Only events of this kind&#58; record&#44; attention&#44; ask&#44; step&#44; request&#44; due&#44; run or presence&#59; repeatable&#46;
- `--type <type>`: Only events whose subject has this type&#44; such as a record type&#59; repeatable&#46;
- `--subject <subject>`: Only events about this record id&#59; a goal matches its work orders&#44; steps and runs&#59; repeatable&#46;
- `--to <to>`: Only events concerning this principal id&#59; repeatable&#46;
- `--category <category>`: Only attention of this category&#58; decision&#45;needed&#44; blocked&#44; uncertain&#45;effect&#44; failed&#45;check&#44; incident or information&#59; repeatable&#46;
- `--principal <principal>`: The principal to read for&#44; whose audience every event must pass&#46; The operator when omitted&#59; the runtime machine&#39;s user may name any principal&#46;
- `--count <count>`: Stop after this many events&#46; Follows until interrupted when omitted&#46;

## `vericairn goal`

Goals&#58; objectives the estate carries out&#44; done when their record predicates hold&#44; an evaluator who did none of the work finds every condition met&#44; and they are accepted&#46; Without a subcommand&#44; the current goal condition by condition&#58; the one goal neither achieved nor ended&#44; or with none or several&#44; the list&#46;

Usage: `vericairn goal [command] [options]`

Verbs: `show`, `next`, `due`, `propose`, `activate`, `pause`, `resume`, `stop`, `custody-exception`, `step`, `evaluate`, `accept`, `close`, `decide`

### `vericairn goal accept`

Accept a goal at its current revision&#44; relying on its current evaluation&#58; by its sponsor when the sponsor is a person&#44; or the principal the sponsor delegated an ordinary goal&#39;s acceptance to&#44; and by an operator&#44; only an operator&#44; when an agent sponsors it&#59; never by its evaluator or a step&#39;s author&#44; and only once every condition is found met and every record predicate holds&#46; From 0&#46;9&#46;4 &#45;&#45;reason or &#45;&#45;step&#45;reason also close the goal&#39;s run with its unsettled steps&#44; as goal close does&#44; recorded with the acceptance&#46;

Usage: `vericairn goal accept <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--statement <statement>`: What is accepted and on what basis&#46; Required&#46;
- `--reason <reason>`: From 0&#46;9&#46;4&#58; closes the goal&#39;s run&#44; with this reason for every step it has not settled that &#45;&#45;step&#45;reason gives none&#46;
- `--step-reason <step-reason>`: From 0&#46;9&#46;4&#58; the reason for one unsettled step&#44; as &lt;step&gt;&#61;&lt;reason&gt;&#44; the step as its key or key&#91;instance&#93;&#59; repeatable&#46;

### `vericairn goal activate`

Activate a proposed goal&#44; which grants its budget&#58; by its sponsor&#44; a person who holds the operator role or a grant of the spending scope&#44; or by an operator when an agent sponsors it&#46; An agent never activates a goal&#46;

Usage: `vericairn goal activate <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--note <note>`: Why&#44; and what remains&#59; a sentence naming the action when omitted&#46;

### `vericairn goal close`

Close a goal&#39;s run that will not complete&#44; from 0&#46;9&#46;4&#58; each step it has not settled&#44; neither done nor off&#44; is recorded with its reason&#44; and none of them counts as done&#46; By who decides for the goal&#44; a person&#58; its sponsor&#44; or an operator for a goal an agent sponsors&#59; an agent&#39;s close is refused&#46; Closing neither accepts nor stops the goal&#59; accept it with goal accept&#44; which takes the same reasons to close and accept at once&#46;

Usage: `vericairn goal close <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--reason <reason>`: From 0&#46;9&#46;4&#58; closes the goal&#39;s run&#44; with this reason for every step it has not settled that &#45;&#45;step&#45;reason gives none&#46;
- `--step-reason <step-reason>`: From 0&#46;9&#46;4&#58; the reason for one unsettled step&#44; as &lt;step&gt;&#61;&lt;reason&gt;&#44; the step as its key or key&#91;instance&#93;&#59; repeatable&#46;

### `vericairn goal custody-exception`

Record a sponsor&#39;s custody exception for a goal&#39;s current revision&#46; The worker&#39;s custody guard still applies to every agent launch&#46; Only the sponsor&#44; or an operator for a goal an agent sponsors&#44; may record the exception&#46;

Usage: `vericairn goal custody-exception <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--reason <reason>`: The reason for the exception record&#46; Required&#46;
- `--expires <expires>`: When the exception stops being in force&#44; for example 2026&#45;10&#45;20T00&#58;00&#58;00Z&#46; Required&#46;

### `vericairn goal decide`

Decide a run&#39;s decision step&#44; from 0&#46;9&#46;4&#58; the principal holding the step&#39;s assignment&#44; the person or the agent its role reached through goal step&#44; records the path or paths its transition takes&#44; with the reasons and the evidence by hash&#44; as the result of that assignment&#44; signed by its own device&#46; A rule&#39;s decision is never recorded here&#58; goal step records it&#46; The first decision of a round is final&#44; and only the step&#39;s current assignment decides&#46; Choosing a path performs nothing reserved and dispatches nothing&#59; goal step then takes the steps the path makes eligible&#44; and a reserved step still waits on the operator&#46; A decision the flow requires of a person&#44; or one never delegated&#44; is refused for an agent&#46;

Usage: `vericairn goal decide <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Deciding principal id &#40;ULID&#41;&#58; the contributor of the step&#39;s assignment&#46; Required&#46;
- `--step <step>`: The decision step&#58; its key&#44; or key&#91;instance&#93;&#46; Required&#46;
- `--path <path>`: A path of the step&#39;s transition the decision takes&#59; repeat it for several paths at once where the flow allows&#46; Required&#46;
- `--reason <reason>`: Why this path&#44; from the evidence named&#46; Required&#46;
- `--evidence <evidence>`: A record the decision rests on&#44; as id or type&#58;id&#44; pinned at its current hash&#59; repeatable&#46;

### `vericairn goal due`

From 0&#46;9&#46;4&#58; show a standing agent&#39;s occurrences as of an explicit UTC time&#58; its state&#44; each trigger and when it is next due&#44; its period&#39;s caps and spend&#44; its concurrency and failure pause&#44; and each occurrence with its key and state &#40;due&#44; deferred with its reason&#44; running&#44; assigned&#44; settled&#44; disposed or held&#41;&#46; The same on every machine for the same records and time&#59; it records and starts nothing&#44; and vericairn goal step carries one occurrence per call&#46;

Usage: `vericairn goal due [<goal>] [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#59; omit for the current goal&#46;

Options:

- `--as-of <as-of>`: The UTC time its triggers are evaluated at&#44; for example 2026&#45;12&#45;01T00&#58;00&#58;00Z&#59; this runtime&#39;s clock when omitted&#46;

### `vericairn goal evaluate`

Record the evaluation of a goal&#39;s current revision&#44; condition by condition&#44; with the records each verdict read&#59; by a principal other than any step&#39;s author&#46;

Usage: `vericairn goal evaluate <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--summary <summary>`: What was reviewed and how&#46; Required&#46;
- `--verdict <verdict>`: A condition&#39;s verdict&#44; n&#58;verdict&#58;reason with n from 1 and the verdict met&#44; not&#45;yet or impossible&#59; repeatable&#46; Every evidence statement needs one&#59; a record predicate gets the runtime&#39;s&#44; unless the evaluator judges one the runtime does not find met impossible&#46;
- `--read <read>`: A record the evaluator read for a condition&#44; n&#58;record&#45;id&#59; repeatable&#46; An evidence statement found met names at least one&#46;

### `vericairn goal next`

Show a goal&#39;s next steps routed from this machine&#58; each eligible step with the principal its role&#39;s roster reaches &#40;an agent where a launcher for its harness&#44; its admitted key and the goal&#39;s budget allow&#44; a person where needed&#44; a reserved action only to one who holds it&#41; or why none is available&#44; whether the goal&#39;s budget allows it&#44; and what holds the others&#46; It records and starts nothing&#59; vericairn goal step takes the next one&#46;

Usage: `vericairn goal next [<goal>] [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#59; omit for the current goal&#46;

Options:

- `--exposure-step <exposure-step>`: Read the full exposure of one step or exact run&#44; one page at a time&#46;
- `--exposure-offset <exposure-offset>`: Start at this zero&#45;based fact offset in the selected exposure&#46;

### `vericairn goal pause`

Pause an active goal&#59; its sponsor&#39;s&#44; or an operator&#39;s for a goal an agent sponsors&#46; Prevents new runs but does not stop runs already in flight unless &#45;&#45;stop&#45;runs asks them to&#59; otherwise use &#39;vericairn worker stop&#39; for each run that must stop&#46;

Usage: `vericairn goal pause [<goal>] [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#59; omitted with &#45;&#45;standing&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--note <note>`: Why&#44; and what remains&#59; a sentence naming the action when omitted&#46;
- `--standing`: From 0&#46;9&#46;4&#58; pause every active standing agent the acting principal may pause&#44; instead of one goal&#44; and say which it paused and which it may not&#46;
- `--stop-runs`: From 0&#46;9&#46;4&#58; also ask each run of the paused goal in flight to stop&#46;

### `vericairn goal propose`

Propose a goal&#44; or a revision of one&#58; what done looks like&#44; its constraints&#44; its budget and its sponsor&#46; A proposal authorizes and funds nothing&#46; Anyone may propose a goal&#59; a revision is its sponsor&#39;s when the sponsor is a person&#44; and an operator&#39;s when an agent sponsors it&#44; and anyone else proposes the change as an ask&#46;

Usage: `vericairn goal propose [options]`

Options:

- `--check`: Preview the proposal&#39;s inputs&#44; step routes&#44; briefs and exposure without signing&#44; recording or starting work&#46;
- `--repository <repository>`: With &#45;&#45;check&#44; the repository resource &#40;ULID&#41; whose registered clone to inspect for agent steps&#46;
- `--branch <branch>`: With &#45;&#45;check&#44; the intended work branch&#46;
- `--base <base>`: With &#45;&#45;check&#44; the intended workspace base&#46;
- `--configuration <configuration>`: With &#45;&#45;check&#44; the intended launcher configuration&#46;
- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--title <title>`: Short title&#46; Required&#46;
- `--objective <objective>`: What the sponsor wants&#44; in the sponsor&#39;s words&#46; Required&#46;
- `--done <done>`: A completion condition as JSON&#59; repeatable&#46; A record predicate&#44; &#123;&#34;type&#34;&#58; &#46;&#46;&#46;&#125; with optional subject&#44; product&#44; fields&#44; state&#44; min and max &#40;or the same inside &#123;&#34;record&#34;&#58; &#46;&#46;&#46;&#125;&#41;&#44; or an evidence statement&#44; &#123;&#34;evidence&#34;&#58; &#46;&#46;&#46;&#44; &#34;check&#34;&#58; &#46;&#46;&#46;&#125;&#46; Required&#46;
- `--sponsor <sponsor>`: The accountable principal&#59; the proposer when omitted&#46; A person who sponsors a goal activates and accepts it&#59; a goal an agent sponsors is activated and accepted by an operator&#44; and only an operator&#46;
- `--delegate <delegate>`: A principal the sponsor&#44; a person&#44; delegates the acceptance of an ordinary goal to&#59; it accepts while it holds the &#39;accept&#45;work&#39; scope&#44; and never a goal that includes a reserved action&#46;
- `--constraint <constraint>`: What must not change or happen&#59; repeatable&#46;
- `--budget <budget>`: A cap its activation grants&#44; unit&#61;value&#59; repeatable&#58; wallMinutes and attemptsPerStep &#40;both required&#41;&#44; tokens&#44; concurrency&#44; or currency&#61;&lt;amount in minor units&gt;&#58;&lt;unit&gt; such as currency&#61;5000&#58;USD&#46; A unit not given is not granted&#46;
- `--roster <roster>`: The roster record whose roles it uses&#59; the estate&#39;s current roster when omitted&#46;
- `--kind <kind>`: finite &#40;ends when done&#41; or stewardship &#40;holds a standing condition&#41;&#46; Default&#58; finite&#46;
- `--work-order <work-order>`: A work order the sponsor gives as its plan&#59; repeatable&#46; Without one a planner proposes its work&#44; as work orders that name the goal among their inputs&#46;
- `--input <input>`: A record it builds on&#44; as type&#58;id&#59; repeatable&#46;
- `--deadline <deadline>`: The goal&#39;s deadline&#44; for example 2026&#45;12&#45;01T00&#58;00&#58;00Z&#59; validated and recorded but not yet enforced&#46;
- `--flow <flow>`: A flow to run&#44; as id&#64;version&#44; a template of kind flow &#40;vericairn templates list&#41;&#58; the goal is a run of it&#44; whose plan gives exactly one &#45;&#45;work&#45;order and whose every work and review step is an assignment of it naming the step&#46;
- `--subject <subject>`: With &#45;&#45;flow&#44; a field of the flow&#39;s subject as name&#61;value&#58; a record field by its id &#40;or type&#58;id&#41;&#44; a list field as comma&#45;separated item names&#44; a text field as its text&#59; repeatable&#46;
- `--flow-option <flow-option>`: With &#45;&#45;flow&#44; the goal&#39;s own configuration as name&#61;value&#58; a flow option&#44; step&#46;&lt;key&gt;&#61;on&#124;off for an optional step&#44; or from 0&#46;9&#46;4 zone&#61;&lt;IANA time zone&gt; or when&#46;&lt;key&gt;&#61;&lt;timing as JSON&gt; for a step&#39;s timing&#44; narrower than the estate&#39;s and the product&#39;s template&#45;defaults&#59; repeatable&#46; No configuration turns off a required step&#44; a reserved marking or a step an estate policy requires&#46;
- `--flow-path <flow-path>`: With &#45;&#45;flow or &#45;&#45;standing&#44; a repository&#45;relative pattern for the goal&#39;s routed steps&#44; such as src&#47;&#42;&#42;&#46; It must agree with the step&#39;s declared paths and the work order&#39;s path&#58; entries&#44; where supplied&#46; Repeatable&#46;
- `--until <until>`: With &#45;&#45;flow&#44; the step the run ends at&#59; the steps after it are not part of the run&#46; From 0&#46;9&#46;4&#44; with &#45;&#45;standing&#44; the UTC time the standing agent returns to its sponsor&#59; thirty days from now when omitted&#46;
- `--standing <standing>`: From 0&#46;9&#46;4&#58; a standing agent&#44; with &#45;&#45;kind stewardship&#58; the flow it runs once per occurrence&#44; as id&#64;version&#44; a template of kind flow that declares the trigger kinds it uses and one routed work step&#46; Its plan gives exactly one &#45;&#45;work&#45;order&#59; each occurrence is an assignment of it naming the occurrence&#46; The proposal prints what would be due&#46; A flow grants nothing&#46;
- `--trigger <trigger>`: From 0&#46;9&#46;4&#44; with &#45;&#45;standing&#44; a trigger as JSON with its own key and kind&#59; repeatable&#58; schedule &#123;unit&#58; days&#124;months&#44; every&#44; firstAt&#125;&#44; duty &#123;policy&#44; rule&#125;&#44; event &#123;recordType&#44; fields&#63;&#44; roles&#63;&#125;&#44; condition &#123;record&#58; a record predicate&#125; or request&#46;
- `--period <period>`: From 0&#46;9&#46;4&#44; with &#45;&#45;standing&#44; a cap per UTC&#45;anchored period as unit&#61;value&#59; repeatable&#58; unit&#61;months&#124;days &#40;months when omitted&#41;&#44; every&#44; runs and wallMinutes &#40;both required&#41;&#44; tokens&#44; or currency&#61;&lt;amount in minor units&gt;&#58;&lt;unit&gt;&#46; The period caps the units the budget caps&#59; the budget is then each run&#39;s caps&#46;
- `--runs-on <runs-on>`: From 0&#46;9&#46;4&#44; with &#45;&#45;standing&#44; the runtime that dispatches it unattended&#44; by its identity&#39;s public&#45;key hash &#40;sha256&#58;&#46;&#46;&#46;&#41;&#46;
- `--awaiting-review <awaiting-review>`: From 0&#46;9&#46;4&#44; with &#45;&#45;standing&#44; how many of its results may await review before its dispatch defers&#59; three when omitted&#46;
- `--outputs <outputs>`: From 0&#46;9&#46;4&#44; with &#45;&#45;standing&#44; an output cap as name&#61;value&#59; repeatable&#58; possibilities &#40;each occurrence&#39;s&#44; five when omitted&#59; extras join one summary possibility&#41;&#44; drafts &#40;how many of them carry a draft work order&#44; three when omitted&#41; and open &#40;open outputs before its dispatch defers&#44; ten when omitted&#41;&#46;
- `--supersedes <supersedes>`: The goal this proposal revises&#44; by its current revision&#39;s id&#59; a revision needs a fresh activation&#44; and only its sponsor&#44; a person&#44; or an operator for a goal an agent sponsors records it&#46;

### `vericairn goal resume`

Resume a paused&#44; budget&#45;limited or blocked goal&#44; which grants its budget again&#59; by whoever may activate it&#46;

Usage: `vericairn goal resume <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--note <note>`: Why&#44; and what remains&#59; a sentence naming the action when omitted&#46;

### `vericairn goal show`

Show a goal condition by condition&#58; its status&#44; the budget its activation grants&#44; each condition&#39;s verdict with the records it read beside its current evaluation&#39;s&#44; its steps&#44; a run&#39;s position in its flow &#40;each step done&#44; next&#44; blocked with its failing predicate&#44; stale&#44; in review&#44; stopped or off&#44; from the records alone&#41;&#44; and what stands between it and its acceptance&#46;

Usage: `vericairn goal show [<goal>] [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#59; omit for the current goal&#46;

### `vericairn goal step`

Take a goal&#39;s next step&#44; one at a time&#58; its first eligible step whose route acts&#44; routed from this machine by the goal&#39;s roster&#44; for an operator&#44; the goal&#39;s sponsor when a person&#44; or a principal holding local&#45;engineering&#46; An agent&#39;s step goes on with the assignment that holds it&#44; or is assigned to the agent with the run&#39;s intent&#44; after the worker&#39;s whole preflight&#44; and its run starts through the worker&#59; every refusal before the intent records nothing&#44; the assignment included&#46; A person&#39;s step is assigned to the person and asked of them&#44; the two recorded together&#59; a step no principal is available for is asked of the sponsor&#44; never given to another contributor&#46; A run moves one step of its flow per command&#58; the first work or review step&#44; in the flow&#39;s order&#44; whose route acts&#44; its assignment naming the step and its brief pinning the step&#39;s inputs by hash&#59; a reserved step and the other kinds of step are never dispatched&#46; From 0&#46;9&#46;4 a standing agent carries one occurrence per command&#44; evaluated from the records at &#45;&#45;now&#58; the occurrence named&#44; a request made now&#44; or the oldest due one&#44; as one assignment naming its key&#44; within its period caps&#44; its concurrency and its failure pause&#59; a key holds one assignment&#44; whoever records it&#46; It activates&#44; funds&#44; accepts and answers nothing&#46;

Usage: `vericairn goal step [<goal>] [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#59; omit for the current goal&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--repository <repository>`: For an agent&#39;s step&#44; the repository resource whose clone&#44; registered on this machine &#40;vericairn sources clone&#41;&#44; its workspace is made from&#46;
- `--setting <setting>`: For an agent&#39;s step&#44; a setting of the launcher routing chose&#44; as name&#61;value&#44; for example command&#61;&lt;executable or JSON array&gt;&#59; repeatable&#46;
- `--wall-minutes <wall-minutes>`: For an agent&#39;s step&#44; the run&#39;s cap in wall minutes&#59; what remains of the goal&#39;s budget when omitted&#44; and never more&#46;
- `--branch <branch>`: For an agent&#39;s step&#44; the work branch&#59; work&#47; and the work order&#39;s key when omitted&#46;
- `--base <base>`: For an agent&#39;s step&#44; what a new work branch starts from&#59; the clone&#39;s HEAD when omitted&#46;
- `--detach`: Return once an agent&#39;s run is launched&#44; leaving it to the daemon that serves the estate&#59; without it the command waits until the run settles&#44; and Ctrl&#43;C asks it to stop&#46;
- `--check`: Preview the next step&#44; its brief&#44; exposure and decision basis&#46; Signs&#44; records and dispatches nothing&#46;
- `--basis <basis>`: Path to the JSON report from goal step &#45;&#45;check&#44; or its basis object&#46; Refuse if a dependency changed&#46;
- `--occurrence <occurrence>`: From 0&#46;9&#46;4&#44; for a standing agent&#58; the occurrence to carry&#44; by its key as vericairn goal due lists it&#44; or request for an occurrence of its request trigger made now&#59; the oldest due occurrence when omitted&#46;
- `--now <now>`: From 0&#46;9&#46;4&#44; for a standing agent&#58; the UTC time its triggers are evaluated at&#44; never later than the runtime&#39;s clock&#59; the runtime&#39;s clock when omitted&#46;
- `--configuration <configuration>`: Named local launcher configuration&#59; required choices never fall back to ambient harness settings&#46;
- `--execution <execution>`: An explicit execution choice as name&#61;value&#58; model&#44; effort&#44; provider&#44; destination&#44; dataBoundary or adapter &#40;disabled or local&#45;lossless&#41;&#59; repeatable&#46; Adapter admission requires the operator&#39;s efficiency&#45;adapter setting&#46; Inherited restrictions still apply&#46;
- `--input-tokens <input-tokens>`: Context input allocation&#44; within the run&#39;s token reservation&#59; not measured consumption&#46;
- `--output-tokens <output-tokens>`: Output allocation&#44; within the run&#39;s token reservation&#59; not measured consumption&#46;
- `--context-bytes <context-bytes>`: Maximum canonical context payload bytes&#44; separate from token reservations&#59; mandatory originals and accounting must fit&#46;
- `--context-package <context-package>`: Optional expected hash of the context package assembled for this run&#59; a mismatch refuses dispatch&#46;
- `--search <search>`: A search query whose top three new candidates join the run&#39;s package as optional sources pinned by exact hash&#59; repeatable&#44; at most five&#46; They grant no authority&#44; and the run&#39;s intent records each selection &#40;record format 3&#41;&#46;

### `vericairn goal stop`

Stop a goal&#58; its sponsor&#44; or an operator for a goal an agent sponsors&#44; ends it as abandoned and prevents new runs&#46; Runs already in flight are not stopped&#59; use &#39;vericairn worker stop&#39; for each run that must stop&#46; From 0&#46;9&#46;4 a standing agent&#39;s stop also asks each of its runs in flight to stop and retires its work order&#46;

Usage: `vericairn goal stop <goal> [options]`

Arguments:

- `<goal>`: Goal record id &#40;any revision&#41;&#46;

Options:

- `--by <by>`: Acting principal id &#40;ULID&#41;&#46; Required&#46;
- `--note <note>`: Why&#44; and what remains&#59; a sentence naming the action when omitted&#46;

## `vericairn guides`

Deterministic community build guides from explicit local sources&#59; private previews and local catalog preparation&#44; with no estate&#44; network or publication operation&#46;

Usage: `vericairn guides [command] [options]`

Verbs: `generate`, `check`, `compare`, `export`, `publication-check`, `request-validate`, `requests-reconcile`

### `vericairn guides check`

Compare a private preview&#39;s complete file membership and bytes with fresh generation&#59; writes nothing&#46;

Usage: `vericairn guides check [options]`

Options:

- `--catalog <catalog>`: Local catalog root&#59; only the index&#39;s allowlisted Markdown sources are read&#46; Required&#46;
- `--contracts <contracts>`: Local contracts root&#59; only explicitly pinned role contracts are read&#46; Required&#46;
- `--index <index>`: Reviewed source&#45;index JSON with exact file&#47;block pins&#44; stable row keys&#44; status&#44; boundaries and references&#46; Required&#46;
- `--out <out>`: Local private preview directory&#44; separate from input trees&#46; No public destination is supported&#46; Required&#46;
- `--select <select>`: Select planned keys or aliases&#59; repeat for several&#46; Omitted means all planned rows&#44; including planned remainders&#46;

### `vericairn guides compare`

Compare two local source manifests and list every guide whose inputs are due for review&#59; writes nothing&#46;

Usage: `vericairn guides compare [options]`

Options:

- `--before <before>`: Earlier private source&#45;manifest JSON&#46; Required&#46;
- `--after <after>`: Current private source&#45;manifest JSON&#46; Required&#46;

### `vericairn guides export`

Prepare a cleared catalog repository bundle in a new or empty local directory&#59; never creates a repository or publishes&#46;

Usage: `vericairn guides export [options]`

Options:

- `--catalog <catalog>`: Explicit local catalog source root&#46; Required&#46;
- `--contracts <contracts>`: Explicit local role&#45;contract source root&#46; Required&#46;
- `--index <index>`: Private exact source&#45;index JSON&#46; Required&#46;
- `--plan <plan>`: Private reviewed export selection and source allowlist JSON&#46; Required&#46;
- `--out <out>`: New or empty output directory&#44; separate from every input&#46; Required&#46;
- `--issues <issues>`: Explicit public entry&#45;to&#45;issue&#45;number JSON array&#59; omitted means an empty map&#46;

### `vericairn guides generate`

Generate a private guide set&#44; Markdown&#47;HTML index&#44; source manifest and coverage manifest in a caller&#45;selected directory&#59; existing files are checked&#44; never overwritten&#46;

Usage: `vericairn guides generate [options]`

Options:

- `--catalog <catalog>`: Local catalog root&#59; only the index&#39;s allowlisted Markdown sources are read&#46; Required&#46;
- `--contracts <contracts>`: Local contracts root&#59; only explicitly pinned role contracts are read&#46; Required&#46;
- `--index <index>`: Reviewed source&#45;index JSON with exact file&#47;block pins&#44; stable row keys&#44; status&#44; boundaries and references&#46; Required&#46;
- `--out <out>`: Local private preview directory&#44; separate from input trees&#46; No public destination is supported&#46; Required&#46;
- `--select <select>`: Select planned keys or aliases&#59; repeat for several&#46; Omitted means all planned rows&#44; including planned remainders&#46;

### `vericairn guides publication-check`

Compare a freshly generated catalog bundle with an explicit local destination checkout&#59; never publishes or writes the destination&#46;

Usage: `vericairn guides publication-check [options]`

Options:

- `--catalog <catalog>`: Explicit local catalog source root&#46; Required&#46;
- `--contracts <contracts>`: Explicit local role&#45;contract source root&#46; Required&#46;
- `--index <index>`: Private exact source&#45;index JSON&#46; Required&#46;
- `--plan <plan>`: Private reviewed export selection and source allowlist JSON&#46; Required&#46;
- `--destination <destination>`: Existing local checkout or empty comparison directory&#46; Required&#46;
- `--issues <issues>`: Explicit public entry&#45;to&#45;issue&#45;number JSON array&#59; omitted means an empty map&#46;

### `vericairn guides request-validate`

Validate shared request fields against an exact public bundle inventory&#59; never submits a request&#46;

Usage: `vericairn guides request-validate [options]`

Options:

- `--inventory <inventory>`: The exact bundle&#39;s indexes&#47;entries&#46;json&#46; Required&#46;
- `--request <request>`: Request fields as JSON&#59; unknown properties are refused&#46; Optional fields may be omitted&#46; Required&#46;

### `vericairn guides requests-reconcile`

Reconcile supplied attributable provider observations locally&#59; output is private and no provider write occurs&#46;

Usage: `vericairn guides requests-reconcile [options]`

Options:

- `--inventory <inventory>`: The exact bundle&#39;s indexes&#47;entries&#46;json&#46; Required&#46;
- `--observations <observations>`: Private complete observation snapshot JSON&#44; including revision history&#46; Required&#46;

## `vericairn handoff`

Prepare a complete record&#45;derived hand&#45;over&#59; refuse missing sources or overflow&#46; Remote does not open hand&#45;overs yet&#46;

Usage: `vericairn handoff [options]`

Options:

- `--out <out>`: Retain the portable package in a new file&#59; never overwrite&#46;
- `--max-bytes <max-bytes>`: Optional payload byte limit&#59; no truncation&#46; No limit when omitted&#46;

## `vericairn mcp`

The Model Context Protocol server&#58; serve the estate to a coding agent over standard input and output&#44; generate the agent orientation files&#44; or manage approved token clients&#46;

Usage: `vericairn mcp [command] [options]`

Verbs: `serve`, `orientation`, `authorize`, `clients`

### `vericairn mcp authorize`

Issue a one&#45;time approval for an OAuth MCP client from the runtime&#39;s machine&#46;

Usage: `vericairn mcp authorize [options]`

Options:

- `--principal <principal>`: The agent or service principal the client will act for&#46;
- `--by <by>`: The issuing administrator&#39;s principal&#46; Required&#46;
- `--scope <scope>`: The maximum tool scope for this approval&#44; read or contribute&#46; Required&#46;
- `--days <days>`: How many days the authorization lasts&#44; from 1 to 90&#46; Default&#58; 30&#46;
- `--renew <renew>`: Renew an admitted token device instead of creating one&#46;

### `vericairn mcp clients`

List MCP token devices&#44; their admission standing and local authorizations&#46;

Usage: `vericairn mcp clients [options]`

### `vericairn mcp orientation`

Write AGENTS&#46;md and the pointer files for the common agent harnesses from the estate&#39;s identity&#44; its qualifications of agent harnesses and the tool registry&#44; or check existing copies against a fresh generation&#46;

Usage: `vericairn mcp orientation [options]`

Options:

- `--out <out>`: Directory to write the files into&#44; a directory of their own such as docs&#47;vericairn&#45;orientation&#59; an estate&#39;s root is refused&#46; Required&#46;
- `--as <as>`: Principal id the files describe as the acting principal&#44; if any&#46;
- `--check`: Write nothing&#59; compare the files in &#45;&#45;out with a fresh generation and name every one that is missing or differs&#46;

### `vericairn mcp serve`

Serve the estate&#39;s tools over standard input and output until the input ends&#59; a client of the daemon or the embedded runtime&#44; never a second owner&#46; With &#45;&#45;connection&#44; serve a remote estate&#39;s network MCP over a paired connection instead&#46;

Usage: `vericairn mcp serve [options]`

Options:

- `--as <as>`: Principal id for mcp serve&#59; its admitted device on this machine signs the writes&#46; Without it only the read&#45;only tools are listed&#46;
- `--run <run>`: The run named by the worker&#39;s MCP binding&#46; A run id alone serves with session authority&#46; Set by the worker&#46;
- `--connection <connection>`: From 0&#46;9&#46;2&#58; bridge to the estate a paired connection reaches &#40;&#39;vericairn connections list&#39;&#41;&#44; by its id or its estate&#39;s name&#58; this machine&#39;s device signs every request and&#44; in two steps&#44; every record it writes&#59; the remote runtime judges each call as its API operation for that device&#46; Not with &#45;&#45;as&#46;

## `vericairn objects`

Content&#45;addressed objects&#58; put&#44; list&#44; verify&#46;

Usage: `vericairn objects [command] [options]`

Verbs: `put`, `list`, `verify`

### `vericairn objects list`

List held objects&#46;

Usage: `vericairn objects list [options]`

### `vericairn objects put`

Store a file&#39;s bytes as an object named by their hash&#46;

Usage: `vericairn objects put <file> [options]`

Arguments:

- `<file>`: File whose bytes become an object&#46;

### `vericairn objects verify`

Read every object and check its bytes against its name&#46;

Usage: `vericairn objects verify [options]`

## `vericairn observers`

From 0&#46;9&#46;4&#58; the automated observers declared on this machine&#44; such as CI on the main line&#44; scheduled workflows&#44; intake watching and status refresh&#46; Silence past an observer&#39;s interval plus its grace&#44; a failed report and a report that it could not observe &#40;an exhausted quota&#44; a disabled schedule&#41; are each attention&#44; never a pass&#46; Nothing is recorded&#46;

Usage: `vericairn observers [command] [options]`

Verbs: `list`, `declare`, `report`, `withdraw`

### `vericairn observers declare`

Declare an automated observer on this machine&#44; or declare it again&#44; with the interval it reports at and the grace its silence is allowed&#59; the operator&#39;s&#46;

Usage: `vericairn observers declare <name> [options]`

Arguments:

- `<name>`: A lower&#45;case kebab&#45;case name of at most 64 characters&#44; such as ci&#45;main&#46;

Options:

- `--kind <kind>`: ci&#44; scheduled&#45;workflow&#44; intake&#44; status&#45;refresh or other&#46; Required&#46;
- `--interval <interval>`: How often it reports&#44; as an ISO 8601 duration from PT1M to P31D&#44; such as PT1H or P1D&#46; Required&#46;
- `--grace <grace>`: How long past the interval its silence is allowed&#44; as an ISO 8601 duration up to P7D&#59; a quarter of the interval when omitted&#46;
- `--summary <summary>`: What it observes&#44; in a sentence of at most 300 characters&#46;
- `--by <by>`: The operator&#39;s principal id&#46; Required&#46;

### `vericairn observers list`

Show each observer declared on this machine&#58; its kind&#44; interval and grace&#44; its latest report and its state now&#46;

Usage: `vericairn observers list [options]`

### `vericairn observers report`

Keep one report of a declared observer on this machine&#58; passed&#44; failed&#44; or not&#45;observing with why&#46; Run it at the end of each of the observer&#39;s runs&#46;

Usage: `vericairn observers report <name> [options]`

Arguments:

- `<name>`: The declared observer&#39;s name&#46;

Options:

- `--outcome <outcome>`: passed &#40;it observed and found nothing wrong&#41;&#44; failed &#40;it observed a failure&#41; or not&#45;observing &#40;it could not observe&#41;&#46; Required&#46;
- `--reason <reason>`: For not&#45;observing&#44; and required there&#58; quota&#45;exhausted&#44; schedule&#45;disabled or unavailable&#46;
- `--at <at>`: When the observation was made&#44; as an RFC 3339 UTC timestamp to the second&#59; now when omitted&#46;
- `--detail <detail>`: What was observed&#44; in at most 300 characters&#46;
- `--by <by>`: The principal the reporter acts for&#46; Required&#46;

### `vericairn observers withdraw`

Withdraw a declared observer on this machine&#44; so that its silence stops being attention&#59; the operator&#39;s&#44; with a reason&#46;

Usage: `vericairn observers withdraw <name> [options]`

Arguments:

- `<name>`: The declared observer&#39;s name&#46;

Options:

- `--reason <reason>`: Why it no longer reports&#44; in at most 300 characters&#46; Required&#46;
- `--by <by>`: The operator&#39;s principal id&#46; Required&#46;

## `vericairn operator`

Inspect the actions waiting on the estate&#39;s operators&#46;

Usage: `vericairn operator [command] [options]`

Verbs: `list`, `record`, `unfinished`, `close`, `answer`, `act`, `fetch`, `request`, `carry`, `done`, `dismiss`

### `vericairn operator act`

With &#45;&#45;ready&#44; list every operator item whose command is ready &#40;acceptances of reviewed results&#44; answers with their recommendations&#44; a goal&#39;s&#44; a release candidate&#39;s or a milestone&#39;s acceptance&#44; and request closes&#41;&#44; each with what its signature records&#46; Choose with &#45;&#45;all or &#45;&#45;select&#44; leave items waiting with &#45;&#45;skip and dismiss a request with &#45;&#45;dismiss&#59; the rest sign in one reviewed act on your own admitted device&#44; under one presence check where presence sessions apply&#46; A changed item refuses the whole act&#46; Not exposed through MCP&#46;

Usage: `vericairn operator act [options]`

Options:

- `--ready`: List&#44; or act on&#44; every operator item whose command is ready&#46; Required&#46;
- `--all`: Sign every listed item except those skipped or dismissed&#59; refuses if the list changes&#46;
- `--select <select>`: Item id to sign&#59; repeat to select more than one&#46; Unselected items wait&#46;
- `--skip <skip>`: With &#45;&#45;all&#44; item id to leave waiting&#59; repeatable&#46;
- `--dismiss <dismiss>`: A request to dismiss&#44; as &lt;item id&gt;&#61;&lt;your reason&gt;&#59; repeatable&#46; Only a request is dismissed&#46;
- `--by <by>`: Operator acting on their own admitted device&#59; required to act&#46; The listing is theirs&#59; without it&#44; the root operator&#39;s&#46;
- `--stake <stake>`: Each answer&#39;s decision stake&#58; low&#44; medium&#44; high or critical&#46; Default&#58; low&#46;
- `--from <from>`: The saved operator act &#45;&#45;ready &#45;&#45;json listing you read&#44; or &#39;&#45;&#39; for standard input&#59; the act signs only its exact pins&#46; Required to act unless you confirm in a terminal&#46;

### `vericairn operator answer`

List the open asks waiting on the operators&#44; each by its exact revision with its recommendation and that recommendation&#39;s hash first&#46; Select some&#44; or all addressed to you&#44; to answer each with its recommendation in one act signed on your own admitted device&#58; one decision for each ask&#44; naming the act&#46; A changed ask or recommendation refuses the whole act&#46; Not exposed through MCP&#46;

Usage: `vericairn operator answer [options]`

Options:

- `--select <select>`: Ask id to answer with its recommendation&#59; repeat to select more than one&#46;
- `--all`: Answer every ask waiting on &#45;&#45;by with its recommendation&#59; refuses if that membership changes&#46;
- `--by <by>`: Operator the asks are put to&#44; acting on their own admitted device&#59; required with a selection&#46; Narrows the listing to that operator&#46;
- `--stake <stake>`: Each decision&#39;s stake&#58; low&#44; medium&#44; high or critical&#46; Default&#58; low&#46;
- `--from <from>`: Saved operator answer &#45;&#45;json listing&#44; or &#39;&#45;&#39; for standard input&#46; Reuses its exact ask and recommendation pins&#46;

### `vericairn operator carry`

Carry an exact open ask into a durable operator request&#44; retaining its words and original requester&#46; The original stays readable&#59; this does not answer a decision question&#46;

Usage: `vericairn operator carry <ask> [options]`

Arguments:

- `<ask>`: Exact open ask revision to carry over&#46;

Options:

- `--by <by>`: Authoring principal id&#46; Required&#46;
- `--body <body>`: JSON file or &#39;&#45;&#39; supplying kind&#44; destination and content&#59; optionally why&#46; The original ask supplies its wording&#46; Required&#46;
- `--subject <subject>`: Work order or release as type&#58;id&#58;hash&#46; Required&#46;
- `--expected <expected>`: Expected ask hash for carry&#45;over&#44; or predecessor hash for a revision&#46; Required&#46;

### `vericairn operator close`

List finished&#44; reviewed and unaccepted steps with their exact results&#44; reviews and exit questions&#46; Select some or all to sign their acceptances in one validated action on the operator&#39;s admitted device&#46; Changed evidence refuses the whole selection&#46; Not exposed through MCP&#46;

Usage: `vericairn operator close [options]`

Options:

- `--select <select>`: Work&#45;order key to close&#59; repeat to select more than one&#46;
- `--all`: Close every displayed candidate&#59; refuses if the complete membership changes&#46;
- `--by <by>`: Operator principal acting on their own admitted device&#59; required with a selection&#46;
- `--from <from>`: Saved operator close &#45;&#45;json listing&#44; or &#39;&#45;&#39; for standard input&#46; Reuses its exact evidence pins&#46;

### `vericairn operator dismiss`

Dismiss one exact operator request with a reason in one signed step&#44; keeping its record&#46;

Usage: `vericairn operator dismiss <request> [options]`

Arguments:

- `<request>`: Exact current operator request revision&#46;

Options:

- `--by <by>`: The operator or agent recording the close&#44; using their admitted device&#46; Required&#46;
- `--expected <expected>`: Optional expected hash of this exact request revision&#46;
- `--reason <reason>`: Why the operator dismissed this request&#46; Required&#46;
- `--link <link>`: Evidence link or the observed publication destination&#46;
- `--evidence <evidence>`: JSON array file&#44; or &#39;&#45;&#39;&#44; of evidence objects with summary and optional hash and location&#46;
- `--operator <operator>`: For an agent&#58; the operator whose words are cited&#46;
- `--statement <statement>`: For an agent&#58; the operator&#39;s exact words&#44; verbatim&#46;
- `--source <source>`: For an agent&#58; the citation locating those words&#46;
- `--said-at <said-at>`: For an agent&#58; when the operator spoke&#44; with Z or an explicit offset &#40;2026&#45;11&#45;24T10&#58;00&#58;00Z&#44; 2026&#45;11&#45;24T04&#58;00&#58;00&#45;06&#58;00&#41;&#44; written in UTC in whole seconds&#46; Without it&#44; the time of this recording&#46;

### `vericairn operator done`

Record one exact operator request as done in one signed step&#44; keeping its record&#46; Optional link or evidence&#59; a publication requires its observed link&#46; An agent cites the operator&#39;s own words&#46;

Usage: `vericairn operator done <request> [options]`

Arguments:

- `<request>`: Exact current operator request revision&#46;

Options:

- `--by <by>`: The operator or agent recording the close&#44; using their admitted device&#46; Required&#46;
- `--expected <expected>`: Optional expected hash of this exact request revision&#46;
- `--reason <reason>`: Why the operator dismissed this request&#46;
- `--link <link>`: Evidence link or the observed publication destination&#46;
- `--evidence <evidence>`: JSON array file&#44; or &#39;&#45;&#39;&#44; of evidence objects with summary and optional hash and location&#46;
- `--operator <operator>`: For an agent&#58; the operator whose words are cited&#46;
- `--statement <statement>`: For an agent&#58; the operator&#39;s exact words&#44; verbatim&#46;
- `--source <source>`: For an agent&#58; the citation locating those words&#46;
- `--said-at <said-at>`: For an agent&#58; when the operator spoke&#44; with Z or an explicit offset &#40;2026&#45;11&#45;24T10&#58;00&#58;00Z&#44; 2026&#45;11&#45;24T04&#58;00&#58;00&#45;06&#58;00&#41;&#44; written in UTC in whole seconds&#46; Without it&#44; the time of this recording&#46;

### `vericairn operator fetch`

Write a request&#39;s pinned files&#44; under their names&#44; and its guide &#40;guide&#46;md&#41; into a folder&#44; read from the estate&#39;s objects and checked against their hashes&#46; Refuses&#44; writing nothing&#44; when an object is missing&#44; a name is not a plain file name or a file exists already&#46; Records nothing&#46;

Usage: `vericairn operator fetch <request> [options]`

Arguments:

- `<request>`: The current revision of the operator request&#46;

Options:

- `--to <to>`: The folder to write into&#59; created when missing&#46; Existing files are never replaced&#46; Required&#46;

### `vericairn operator list`

List every open operator ask&#44; pending operator acceptance and recorded waiting reserved action&#44; with why&#44; what it waits on&#44; exact commands and required JSON input&#46; Reads record and sign nothing&#46; Communication settings change presentation&#44; never the queue&#59; &#45;&#45;json returns the complete record&#45;derived view&#46;

Usage: `vericairn operator list [options]`

### `vericairn operator record`

Sign your own operator record&#44; commit it with its generated register members on a new estate branch&#44; scan&#44; push&#44; open&#44; wait for declared checks and merge through recorded changes operations&#46; Identical input resumes the original action&#59; failures retain its branch and pull request and report the next command&#46; Requires your admitted device&#44; a clean estate repository and declared checks&#46; Not exposed through MCP&#46;

Usage: `vericairn operator record <type> [options]`

Arguments:

- `<type>`: Record type&#44; for example acceptance or decision&#46;

Options:

- `--by <by>`: Operator principal id acting on their own admitted device&#46; Required&#46;
- `--body <body>`: JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Supply the same body to resume&#46; Required&#46;
- `--subject <subject>`: Subject as type&#58;id or type&#58;id&#58;hash&#59; acceptances pin the exact hash&#46;
- `--supersedes <supersedes>`: Id of the record this one replaces&#46;
- `--product <product>`: Product declaring changes for this estate repository&#46; Defaults to its unique registered product&#46;
- `--wait-seconds <wait-seconds>`: Maximum wait for each check phase&#44; from 0 to 240 seconds&#59; 0 observes once&#46; Default&#58; 120&#46;
- `--reconciliation <reconciliation>`: How the previous known failure was settled&#59; required before retrying that effect&#46;

### `vericairn operator request`

Record an operator request with exact content hashes and a destination&#46; A changed draft supersedes its prior revision&#46; Publication requests record intent and dispatch nothing&#46;

Usage: `vericairn operator request [options]`

Options:

- `--supersedes <supersedes>`: Exact request revision replaced by this draft&#46;
- `--by <by>`: Authoring principal id&#46; Required&#46;
- `--body <body>`: Complete request body JSON file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--subject <subject>`: Work order or release as type&#58;id&#58;hash&#46; Required&#46;
- `--expected <expected>`: Expected ask hash for carry&#45;over&#44; or predecessor hash for a revision&#46;

### `vericairn operator unfinished`

Show this clone&#39;s unfinished operator action&#58; its signed record&#44; type and subject&#44; branch&#44; pull request and stage&#44; and what finishing it needs&#46; With &#45;&#45;finish&#44; finish an action whose merge is recorded once its target checks pass&#44; from its own records&#58; nothing is signed&#44; branched or committed&#46; Not exposed through MCP&#46;

Usage: `vericairn operator unfinished [options]`

Options:

- `--finish`: Finish the action from its records&#59; requires &#45;&#45;by&#46;
- `--by <by>`: Operator principal acting on their own admitted device&#59; required with &#45;&#45;finish&#46;
- `--wait-seconds <wait-seconds>`: With &#45;&#45;finish&#44; the maximum wait for pending target checks&#44; from 0 to 240 seconds&#59; 0 observes once&#46; Default&#58; 120&#46;

## `vericairn packages`

Record nuget&#46;org observations and account&#45;holder intents for a product&#39;s package versions&#46;

Usage: `vericairn packages [command] [options]`

Verbs: `observe`, `unlist`, `deprecate`

### `vericairn packages deprecate`

Record the exact deprecation intent&#44; then print the account holder&#39;s nuget&#46;org step&#59; never change the registry&#46;

Usage: `vericairn packages deprecate [options]`

Options:

- `--product <product>`: Current product id declaring this NuGet package&#46; Required&#46;
- `--version <version>`: Recorded release version&#44; or declared placeholder with &#45;&#45;reserved&#46; Required&#46;
- `--reserved`: Select a version declared reserved in the current product without a release record&#46;
- `--package <package>`: One NuGet package id from the product declaration&#46; Required&#46;
- `--by <by>`: Estate operator&#39;s principal id&#46; Required&#46;
- `--reason <reason>`: NuGet deprecation reason&#58; Legacy&#44; CriticalBugs or Other&#46; Repeat for multiple reasons&#46; Required&#46;
- `--message <message>`: Exact deprecation message&#44; at most 500 characters&#59; omitted means no message&#46;
- `--alternate-package <alternate-package>`: Replacement NuGet package id&#59; omitted means no replacement&#46;
- `--alternate-range <alternate-range>`: Replacement version range&#44; at most 256 characters&#59; requires &#45;&#45;alternate&#45;package&#46;

### `vericairn packages observe`

Record publication&#44; listing and deprecation from nuget&#46;org&#39;s public API&#44; or observe an original intent&#39;s outcome&#46;

Usage: `vericairn packages observe [options]`

Options:

- `--product <product>`: Current product id declaring its NuGet packages&#59; use with &#45;&#45;version&#46;
- `--version <version>`: Recorded release version&#44; or declared placeholder with &#45;&#45;reserved&#59; use with &#45;&#45;product&#46;
- `--reserved`: Select a version declared reserved in the current product&#59; use with &#45;&#45;product and &#45;&#45;version&#44; never &#45;&#45;operation&#46;
- `--operation <operation>`: Original unlisting or deprecation operation id&#59; use instead of &#45;&#45;product and &#45;&#45;version&#46;
- `--by <by>`: Observing principal id&#59; intent outcomes require the operator&#46; Required&#46;

### `vericairn packages unlist`

Record unlisting intent&#44; then print the account holder&#39;s nuget&#46;org step&#59; never change the registry&#46;

Usage: `vericairn packages unlist [options]`

Options:

- `--product <product>`: Current product id declaring this NuGet package&#46; Required&#46;
- `--version <version>`: Recorded release version&#44; or declared placeholder with &#45;&#45;reserved&#46; Required&#46;
- `--reserved`: Select a version declared reserved in the current product without a release record&#46;
- `--package <package>`: One NuGet package id from the product declaration&#46; Required&#46;
- `--by <by>`: Estate operator&#39;s principal id&#46; Required&#46;

## `vericairn policies`

Inspect and manage estate policy declarations and their evidence&#46;

Usage: `vericairn policies [command] [options]`

Verbs: `declare`, `revise`, `retire`, `except`, `revoke-exception`, `list`, `show`, `kinds`, `hash`, `check`

### `vericairn policies check`

Evaluate every policy and print its basis&#59; an explicit time or release target is a preview&#46;

Usage: `vericairn policies check [options]`

Options:

- `--as-of <as-of>`: Canonical UTC preview time&#46;
- `--release <release>`: Release record id selecting its exact product&#44; version and commit&#46;

### `vericairn policies declare`

Prepare and validate the exact policy change&#44; then sign as the acting principal&#46;

Usage: `vericairn policies declare [options]`

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--body <body>`: Prepared JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;

### `vericairn policies except`

Prepare and validate the exact policy change&#44; then sign as the acting principal&#46;

Usage: `vericairn policies except <key> [options]`

Arguments:

- `<key>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--body <body>`: Prepared JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--expected <expected>`: Expected current target hash&#46; Required&#46;

### `vericairn policies hash`

Print a prepared policy or duty body&#39;s definition hash&#46; Without &#45;&#45;retain&#44; the command reads only the body and writes nothing&#46;

Usage: `vericairn policies hash [options]`

Options:

- `--body <body>`: Prepared policy or duty body JSON file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--retain`: Store the canonical definition&#44; with basis omitted&#44; in this estate&#39;s object store for rendered approval&#46;

### `vericairn policies kinds`

List installed policy kind versions&#44; sources and bounds&#46;

Usage: `vericairn policies kinds [options]`

### `vericairn policies list`

List declarations&#44; exceptions and findings at recorded time&#46;

Usage: `vericairn policies list [options]`

### `vericairn policies retire`

Prepare and validate the exact policy change&#44; then sign as the acting principal&#46;

Usage: `vericairn policies retire <key> [options]`

Arguments:

- `<key>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--body <body>`: Prepared JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--expected <expected>`: Expected current target hash&#46; Required&#46;

### `vericairn policies revise`

Prepare and validate the exact policy change&#44; then sign as the acting principal&#46;

Usage: `vericairn policies revise <key> [options]`

Arguments:

- `<key>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--body <body>`: Prepared JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--expected <expected>`: Expected current target hash&#46; Required&#46;

### `vericairn policies revoke-exception`

Prepare and validate the exact policy change&#44; then sign as the acting principal&#46;

Usage: `vericairn policies revoke-exception <key> <id> [options]`

Arguments:

- `<key>`:
- `<id>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--body <body>`: Prepared JSON body file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--expected <expected>`: Expected current target hash&#46; Required&#46;

### `vericairn policies show`

Show a policy by key or record id with exact evidence&#46;

Usage: `vericairn policies show <key> [options]`

Arguments:

- `<key>`:

## `vericairn progress`

Show the estate&#39;s recorded progress with latest local agent claims and worker observations labelled separately&#58; where the estate stands&#44; the work orders by state&#44; each published release and what it contained&#44; what comes next by release&#44; the next eligible work and what waits on the operator&#46; Required attention names only open obligations with exact references and inspection commands&#59; ordinary after ordering is planning&#46; &#45;&#45;json includes complete attention references&#46;

Usage: `vericairn progress [command] [options]`

Verbs: `target`

### `vericairn progress target`

From 0&#46;9&#46;4&#58; keep the estate&#39;s progress at a target&#44; such as a pinned GitHub discussion&#44; through the adapter its configuration on this machine chooses&#46; Vericairn composes every text and checks it against the disclosure rules&#59; the adapter only places it&#46;

Usage: `vericairn progress target [command] [options]`

Verbs: `set`, `list`, `remove`, `resolve`, `refresh`, `follow`

#### `vericairn progress target follow`

Keep a progress target equal to the estate&#39;s progress&#58; follow the event journal of the daemon serving this estate&#44; refresh the target once the stream is open and again on each event its refresh triggers name&#44; and add a comment on each event its comment triggers name&#44; until interrupted&#46; Resumes after the cursor it last reached on this machine&#46;

Usage: `vericairn progress target follow <name> [options]`

Arguments:

- `<name>`: The target&#39;s name&#46;

Options:

- `--count <count>`: Stop after this many outcomes&#44; each refresh &#40;an unchanged one included&#41; and each comment counting one&#46; Follows until interrupted when omitted&#46;
- `--by <by>`: Confirm the principal whose admitted local device signs each effect&#46; Defaults to the sole principal with a local signer&#46;

#### `vericairn progress target list`

List the progress targets configured on this machine&#44; each with its adapter&#44; settings&#44; form&#44; triggers and the place it keeps&#46;

Usage: `vericairn progress target list [options]`

#### `vericairn progress target refresh`

Bring a progress target&#39;s text equal to the estate&#39;s progress now&#58; locate its place&#44; compose the text in the form its destination allows&#44; and create the place once or replace its text when it differs&#46; Names every record the text carries&#46;

Usage: `vericairn progress target refresh <name> [options]`

Arguments:

- `<name>`: The target&#39;s name&#46;

Options:

- `--dry-run`: Locate the place and compose the text&#44; show it&#44; and send nothing&#46;
- `--by <by>`: Confirm the principal whose admitted local device signs each effect&#46; Defaults to the sole principal with a local signer&#46;

#### `vericairn progress target remove`

Remove a progress target&#39;s configuration and what this machine kept of it&#46; The place it kept&#44; such as a discussion&#44; stays where it is&#46;

Usage: `vericairn progress target remove <name> [options]`

Arguments:

- `<name>`: The target&#39;s name&#46;

#### `vericairn progress target resolve`

From 0&#46;9&#46;5&#58; remove a comment entry a progress target keeps on this machine&#44; once you have checked its destination&#46; An uncertain comment is never sent again while its entry is kept&#59; once removed&#44; the same event or wait seen again is commented on&#46; Sends nothing&#46;

Usage: `vericairn progress target resolve <name> <key> [options]`

Arguments:

- `<name>`: The target&#39;s name&#46;
- `<key>`: The comment&#39;s event or wait key&#44; as &#39;progress target list&#39; shows it&#46;

#### `vericairn progress target set`

Configure a progress target on this machine&#44; or replace its configuration&#58; the adapter that places it&#44; the adapter&#39;s settings&#44; its form&#44; its title and the events that refresh it and add a comment&#46; Sends nothing&#46;

Usage: `vericairn progress target set <name> [options]`

Arguments:

- `<name>`: The target&#39;s name&#44; lower&#45;case kebab&#45;case&#46;

Options:

- `--adapter <adapter>`: The adapter that places the target&#44; by id&#44; such as github&#45;discussions&#59; no other is ever selected&#46; Required&#46;
- `--setting <setting>`: One of the adapter&#39;s settings as name&#61;value&#44; such as repository&#61;owner&#47;name or category&#61;Announcements&#59; repeatable&#46;
- `--form <form>`: private &#40;the report&#39;s sections as the records give them&#41; or public &#40;nothing a disclosure rule holds&#41;&#46; A destination readable beyond its own members always takes the public form&#46; Required&#46;
- `--title <title>`: The place&#39;s title&#46; &#34;Progress of&#34; and the estate&#39;s name when omitted&#46;
- `--refresh <refresh>`: An event that refreshes the target&#58; a named trigger &#40;release&#45;state&#44; work&#45;order&#45;merged&#44; result&#45;or&#45;acceptance&#44; step&#45;waiting&#45;on&#45;person&#44; step&#45;waiting&#45;on&#45;operator&#41; or an event kind with filters&#44; such as &#34;record type&#61;decision&#34;&#59; repeatable&#46; The defaults when omitted&#59; none for no event&#46;
- `--comment <comment>`: An event that adds a comment&#44; which notifies the target&#39;s readers&#44; written as for &#45;&#45;refresh&#59; repeatable&#46; The defaults when omitted &#40;a step waiting on the operator and a release&#39;s state change&#41;&#59; none for no comment&#46;

## `vericairn prompt`

Find and use categorized shared prompts&#59; every use is recorded and grants no authority&#46;

Usage: `vericairn prompt [command] [options]`

Verbs: `list`, `show`, `add`, `revise`, `retire`, `favor`, `hide`, `disable`, `copy`, `use`

### `vericairn prompt add`

Add a signed estate prompt from a complete definition&#46;

Usage: `vericairn prompt add [options]`

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--expected <expected>`: Expected definition hash&#59; defaults to the current offer read by this command&#46;
- `--body <body>`: Definition JSON file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;

### `vericairn prompt copy`

Copy a reviewed built&#45;in to a new estate key&#44; recording its exact origin&#46;

Usage: `vericairn prompt copy <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--expected <expected>`: Expected definition hash&#59; defaults to the current offer read by this command&#46;
- `--key <key>`: Required&#46;

### `vericairn prompt disable`

Disable a prompt estate&#45;wide as the operator&#59; &#45;&#45;undo enables it again&#46;

Usage: `vericairn prompt disable <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--undo`:

### `vericairn prompt favor`

Change your personal choice&#59; &#45;&#45;undo reverses it&#46;

Usage: `vericairn prompt favor <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--undo`:

### `vericairn prompt hide`

Change your personal choice&#59; &#45;&#45;undo reverses it&#46;

Usage: `vericairn prompt hide <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--undo`:

### `vericairn prompt list`

List by category and source&#44; with personal favorites first within each category&#46;

Usage: `vericairn prompt list [options]`

Options:

- `--person <person>`: Whose favorites&#44; hidden choices and suited roles to apply&#46;
- `--category <category>`: Include this category and its descendants&#46;
- `--role <role>`: Narrow the list to prompts suited to this role&#46;
- `--favorites`: Only this person&#39;s favorites&#46;
- `--all`: Also show hidden&#44; disabled and retired entries&#46;

### `vericairn prompt retire`

Retire an estate prompt without deleting it or changing past uses&#46;

Usage: `vericairn prompt retire <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--expected <expected>`: Expected definition hash&#59; defaults to the current offer read by this command&#46;

### `vericairn prompt revise`

Supersede a shared prompt&#44; preserving every earlier revision&#46;

Usage: `vericairn prompt revise [options]`

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--expected <expected>`: Expected definition hash&#59; defaults to the current offer read by this command&#46;
- `--body <body>`: Definition JSON file&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;

### `vericairn prompt show`

Inspect a prompt&#39;s exact source&#44; revision and described placeholders without using it&#46;

Usage: `vericairn prompt show <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

### `vericairn prompt use`

Use a prompt with one new assignment&#44; new run or ask answer&#59; the target records its exact source and values&#46;

Usage: `vericairn prompt use <prompt> [options]`

Arguments:

- `<prompt>`: Prompt source&#58;key&#44; as listed by prompt list&#46;

Options:

- `--by <by>`: The actual authoring principal&#46; Required&#46;
- `--expected <expected>`: Expected definition hash&#59; defaults to the current offer read by this command&#46;
- `--assignment <assignment>`: JSON file containing an AssignRequest&#46;
- `--run <run>`: JSON file containing a RunStartRequest&#46;
- `--ask <ask>`: The current ask addressed to the acting principal&#46;
- `--value <value>`: Literal name&#61;value placeholder values&#59; repeat for each name&#46;
- `--favor`: Also save this prompt as a personal favorite after successful use&#46;

## `vericairn records`

Create&#44; validate&#44; describe and format records&#46;

Usage: `vericairn records [command] [options]`

Verbs: `validate`, `new`, `show`, `describe`, `format`, `hash`

### `vericairn records describe`

Explain record types and their fields&#46;

Usage: `vericairn records describe [<type>] [options]`

Arguments:

- `<type>`: Record type to describe&#59; omit to list all types&#46;

### `vericairn records format`

Rewrite record files in canonical pretty form without changing their content or hash&#46;

Usage: `vericairn records format <files>... [options]`

Arguments:

- `<files>...`: Record files to rewrite in canonical pretty form&#46;

### `vericairn records hash`

Print the computed content hash of a record file&#46;

Usage: `vericairn records hash <file> [options]`

Arguments:

- `<file>`: Record file&#46;

### `vericairn records new`

Create a record in canonical form&#44; validate the estate with it&#44; and write it&#46;

Usage: `vericairn records new <type> [options]`

Arguments:

- `<type>`: Record type&#44; for example work&#45;order&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--body <body>`: Path to a JSON file holding the body&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--subject <subject>`: Subject as type&#58;id or type&#58;id&#58;hash&#46;
- `--supersedes <supersedes>`: Id of the record this one replaces&#46;
- `--at <at>`: Authoring time&#44; for example 2026&#45;10&#45;13T14&#58;00&#58;00Z &#40;default&#58; now&#41;&#46;
- `--id <id>`: Explicit record id&#59; only the root operator principal needs this&#46;
- `--expected <expected>`: Required for policy or placement authoring and for duty evidence&#44; a result with duties or a review of one&#44; which also needs an admitted device whose key this runtime holds&#58; the expected predecessor&#44; policy or current subject hash&#44; or the canonical body hash for a creation&#46; Optional for another result or review&#44; which needs no device&#59; when given&#44; it holds the current subject&#46;

### `vericairn records show`

Read one complete original record by id&#59; presentation depth never changes it&#46;

Usage: `vericairn records show <id> [options]`

Arguments:

- `<id>`: Exact record id&#46;

### `vericairn records validate`

Parse and validate every record and the manifest of an estate&#46;

Usage: `vericairn records validate [options]`

## `vericairn recover`

After an interruption or a move&#58; inspect what this copy holds and compare it with another&#46;

Usage: `vericairn recover [command] [options]`

Verbs: `inspect`, `compare`

### `vericairn recover compare`

Records only in this copy&#44; only in the other&#44; or &#40;never expected&#41; differing in content&#46; With &#45;&#45;json&#44; one object&#58; thisEstate&#44; otherEstate&#44; sameEstate&#44; and onlyHere&#44; onlyThere and differing&#44; each a list of type and id&#46;

Usage: `vericairn recover compare [options]`

Options:

- `--with <with>`: Root of the other copy&#46; Required&#46;

### `vericairn recover inspect`

What this copy knows&#44; which devices can author from here&#44; work in progress&#44; unresolved effects and reconcile tasks&#46;

Usage: `vericairn recover inspect [options]`

## `vericairn release`

Releases&#58; list the records and the providers&#44; submit a release through the provider its product declares or the request names as intent before effect&#44; observe the run&#44; the draft and the publication&#46;

Usage: `vericairn release [command] [options]`

Verbs: `list`, `providers`, `submit`, `basis`, `withdraw`, `review-brief`, `observe`

### `vericairn release basis`

Read a retained release basis by its evidence hash&#59; grants no new submission authority&#46;

Usage: `vericairn release basis <hash> [options]`

Arguments:

- `<hash>`: Retained release&#45;basis object hash from operation evidence or a release response&#46;

### `vericairn release list`

List current release records&#58; version&#44; status&#44; commit&#44; id&#44; signing&#46;

Usage: `vericairn release list [options]`

### `vericairn release observe`

Observe the run and the draft through the provider the operation records&#59; record the outcome&#44; the candidate release&#44; and later the operator&#39;s manual publication&#46;

Usage: `vericairn release observe [options]`

Options:

- `--withdrawal <withdrawal>`: Draft&#45;deletion intent id&#59; observe after the operator records dispatch&#46;
- `--version <version>`: The version to release&#44; for example 0&#46;4&#46;0&#46; Required&#46;
- `--by <by>`: Principal id recording the operation &#40;ULID&#41;&#46; Required&#46;
- `--product <product>`: Product record id&#44; to find the operation by product and version&#46;
- `--provider <provider>`: The provider id&#44; for example github&#45;releases&#59; the product&#39;s declared provider when omitted&#46;
- `--repository <repository>`: The setting repository &#40;for GitHub&#44; owner&#47;name of the repository whose workflow builds the release&#41;&#46;
- `--qualified <qualified>`: Platform whose qualification is recorded for the candidate&#59; repeatable&#46;
- `--limitation <limitation>`: A known limitation of the candidate&#59; repeatable&#46;
- `--signing <signing>`: Signing state recorded on the candidate&#46; Default&#58; unsigned developer build&#46;
- `--cancel <cancel>`: Settle an intent that was never dispatched&#44; or an outcome reconciled as having had no effect&#44; with this reason&#46;

### `vericairn release providers`

List the provider and adapter implementations available to the runtime&#44; with the settings each declares and its defaults&#46;

Usage: `vericairn release providers [options]`

### `vericairn release review-brief`

Write a candidate&#39;s full or focused review brief from its records&#59; optionally assign the exact brief to the Reviewer&#46;

Usage: `vericairn release review-brief <version> [options]`

Arguments:

- `<version>`: Candidate release version&#46;

Options:

- `--product <product>`: Product id&#44; required when the version is ambiguous&#46;
- `--decision <decision>`: Current operator decision recording the review scope and exact candidate&#46;
- `--out <out>`: Write the complete brief as UTF&#45;8 text to this file&#46;
- `--assign`: Record this brief as an assignment to the principal holding the reviewer role&#59; starts no launcher&#46;
- `--by <by>`: Assigning principal&#59; required with &#45;&#45;assign&#46;
- `--expected <expected>`: Previously prepared brief hash&#59; with &#45;&#45;assign&#44; refuse if the brief changed&#46;

### `vericairn release submit`

Record the intent&#44; then dispatch the build through the provider&#59; the run id and outcome are recorded as they are observed&#46; Never publishes&#46;

Usage: `vericairn release submit [options]`

Options:

- `--check`: Report every submission objection and its next action at the exact commit&#59; signs&#44; records&#44; retains and dispatches nothing&#44; and needs no presence&#46;
- `--product <product>`: Product record id the release belongs to&#59; its declared release destination supplies the provider and settings the request does not name&#46; Required&#46;
- `--version <version>`: The version to release&#44; for example 0&#46;4&#46;0&#46; Required&#46;
- `--by <by>`: Principal id recording the operation &#40;ULID&#41;&#46; Required&#46;
- `--provider <provider>`: The provider id&#44; for example github&#45;releases&#59; the product&#39;s declared provider when omitted&#46;
- `--repository <repository>`: The setting repository &#40;for GitHub&#44; owner&#47;name of the repository whose workflow builds the release&#41;&#46;
- `--ref <ref>`: The setting ref &#40;the branch or tag to build from&#41;&#59; the provider&#39;s default when omitted&#46;
- `--commit <commit>`: Prepared exact commit for every source check&#59; required in format 3 or for release&#45;repository document checks&#46;
- `--expected <expected>`: Expected current product hash&#59; required in format 3&#46;
- `--workflow <workflow>`: The setting workflow &#40;the release workflow file&#41;&#59; the provider&#39;s default when omitted&#46;
- `--setting <setting>`: Any declared setting as name&#61;value&#59; repeatable&#46;
- `--reconciliation <reconciliation>`: How an earlier failed&#44; canceled or uncertain attempt under the same identity was settled&#59; required for a retry&#46;
- `--line <line>`: Release line&#59; defaults to current&#46;
- `--channel <channel>`: stable &#40;default&#41;&#44; lts&#44; prerelease or nightly&#59; determines the manual publication command&#46;
- `--end-of-support <end-of-support>`: RFC 3339 end of support&#59; required only for lts&#46;
- `--backport-of <backport-of>`: Published release record id carried across from another line of this product&#46;
- `--backport-hash <backport-hash>`: Exact hash of &#45;&#45;backport&#45;of&#46;

### `vericairn release withdraw`

Record a candidate&#39;s withdrawal and draft&#45;deletion intent together&#59; the operator deletes the draft and records dispatch before observation&#46;

Usage: `vericairn release withdraw <release> [options]`

Arguments:

- `<release>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--expected <expected>`: Expected current candidate release hash&#46; Required&#46;
- `--provider <provider>`: Provider responsible for this draft&#59; recorded explicitly&#46; Required&#46;
- `--reason <reason>`: Why this candidate is withdrawn&#46; Required&#46;
- `--setting <setting>`: Provider setting as name&#61;value&#59; repeatable&#46; Keeps the candidate&#39;s repository&#44; version and product&#46;

## `vericairn resume`

Show every record&#44; pin and observed&#45;state change since a retained hand&#45;over&#46; The world may have moved&#59; this restarts nothing&#46;

Usage: `vericairn resume <package> [options]`

Arguments:

- `<package>`: The retained hand&#45;over JSON file&#44; or &#45; for standard input&#46;

## `vericairn run`

Reconcile the exposure of worker runs&#46;

Usage: `vericairn run [command] [options]`

Verbs: `reconcile`

### `vericairn run reconcile`

Review open unconfined runs whose recorded processes are gone&#46; Reconcile the batch in one verified presence check on a device unlisted by every open unconfined run&#46;

Usage: `vericairn run reconcile [options]`

Options:

- `--settled`: Include every eligible settled run in the batch&#46; Required&#46;
- `--by <by>`: The person reconciling&#46; Defaults to the estate&#39;s root operator or the paired principal&#46;
- `--check`: List the eligible runs&#44; their exit observations and process liveness without signing or recording&#46;
- `--connection <connection>`: Preview with &#45;&#45;check as the principal of a paired CLI connection&#46;

## `vericairn runtime`

The daemon that owns an estate&#39;s live state on this machine&#58; serve&#44; start&#44; stop&#44; status&#44; install&#44; uninstall&#44; configure &#40;the local&#45;network profile&#41; and rotate &#40;its certificate&#41;&#46;

Usage: `vericairn runtime [command] [options]`

Verbs: `serve`, `start`, `stop`, `status`, `install`, `uninstall`, `configure`, `rotate`

### `vericairn runtime configure`

Configure the runtime of this estate on this machine&#59; without options&#44; show the configuration&#46; Nothing listens beyond the local socket and loopback unless an address is set&#46;

Usage: `vericairn runtime configure [options]`

Options:

- `--mcp-gateway <mcp-gateway>`: The relay MCP gateway&#39;s DNS suffix&#46; Requires &#45;&#45;relay&#46; Use &#39;off&#39; to remove the gateway and its public endpoint&#46;
- `--mcp-gateway-acme <mcp-gateway-acme>`: Temporarily forward the gateway name to a TLS&#45;ALPN&#45;01 responder on 127&#46;0&#46;0&#46;1 at this port&#46; Use &#39;off&#39; to restore public MCP&#46;
- `--public-endpoint <public-endpoint>`: The HTTPS MCP host and port the certificate names&#46; &#39;off&#39; removes the listener&#46;
- `--public-bind <public-bind>`: The local IP address and matching port to bind for public MCP&#44; including an address on a private overlay&#46;
- `--public-certificate <public-certificate>`: The PEM certificate &#40;or full chain&#41; for the configured public MCP host&#46;
- `--public-key <public-key>`: The PEM private key file for the configured public MCP certificate&#46;
- `--local-network <local-network>`: The address and port the local&#45;network profile listens on from the runtime&#39;s next start&#44; an IP address of this machine such as 192&#46;168&#46;1&#46;20&#58;7443&#59; &#39;off&#39; turns it off&#46; Off unless set&#46;
- `--allow-public`: With &#45;&#45;local&#45;network&#44; allow a wildcard address &#40;every interface&#41; or one other networks can reach&#59; such an address is refused without it&#46;
- `--mcp <mcp>`: From 0&#46;9&#46;2&#58; &#39;on&#39; serves network MCP at &#47;mcp on the loopback and local&#45;network listeners from the runtime&#39;s next start&#44; to agents&#39; and services&#39; devices whose every request is signed&#59; &#39;off&#39; stops it&#46; Off unless set&#46;
- `--mcp-origin <mcp-origin>`: From 0&#46;9&#46;2&#58; an origin &#40;scheme&#58;&#47;&#47;host&#91;&#58;port&#93;&#41; a request to &#47;mcp may name&#44; repeated for more&#59; replaces the list&#44; and &#39;none&#39; empties it&#46; A request naming any other origin is refused before authentication&#59; none is allowed unless set&#46;
- `--relay <relay>`: The HTTPS relay URL used from the runtime&#39;s next start&#59; &#39;off&#39; stops registration&#46; Off unless set&#46;

### `vericairn runtime install`

Install the daemon as a per&#45;user service that starts at login &#40;launchd agent&#44; systemd user unit or a logon task&#41;&#46;

Usage: `vericairn runtime install [options]`

Options:

- `--plan`: Show the unit and the commands without installing anything&#46;

### `vericairn runtime rotate`

Replace the runtime certificate now &#40;it is also replaced on a schedule before it expires&#41;&#46; Paired devices keep working&#44; since they pin the runtime identity&#44; which signs the certificate in use&#59; loopback clients read the new one from the endpoint file&#46;

Usage: `vericairn runtime rotate [options]`

Options:

- `--compromised`: The certificate&#39;s key may be known to someone else&#58; also close every open connection&#44; so nothing continues under it&#46;
- `--identity`: The runtime identity&#39;s key may be known to someone else&#58; replace the identity too&#59; every paired device then pairs again&#46;
- `--replace-unreadable`: With &#45;&#45;identity and the runtime stopped&#44; make a new identity when the saved Secure Enclave identity cannot be read here &#40;its blob missing&#44; unusable or not matching&#44; or no Secure Enclave on this machine&#41; or its record cannot be read&#46; The replaced record is kept beside it&#46; Every paired device must pair again&#46;
- `--reason <reason>`: Why&#44; for the runtime&#39;s log&#46;

### `vericairn runtime serve`

Serve the estate in this process until stopped &#40;Ctrl&#43;C or &#39;runtime stop&#39;&#41;&#59; refuses when a daemon already serves it&#46;

Usage: `vericairn runtime serve [options]`

Options:

- `--no-loopback`: Disable the pinned loopback TLS endpoint&#46; The local socket and any configured local&#45;network listener remain available&#46;
- `--detached`: Write the daemon&#39;s output to its log beside the estate&#39;s live store instead of the standard streams&#59; &#39;runtime start&#39; serves this way&#46;

### `vericairn runtime start`

Start a daemon for the estate in the background and wait until it answers&#46;

Usage: `vericairn runtime start [options]`

### `vericairn runtime status`

Whether a daemon serves the estate and where&#44; with its release against the estate&#39;s pin and any mismatch&#44; or whether commands run the embedded runtime&#46;

Usage: `vericairn runtime status [options]`

### `vericairn runtime stop`

Ask the daemon serving the estate to stop&#59; closing a client never stops it&#46;

Usage: `vericairn runtime stop [options]`

### `vericairn runtime uninstall`

Remove the per&#45;user service installed by &#39;runtime install&#39;&#46;

Usage: `vericairn runtime uninstall [options]`

## `vericairn search`

Search the estate&#39;s machine&#45;local keyword index of records&#44; pinned documents and knowledge&#46; Candidates are untrusted data that grant no authority&#59; read one with the context read command it shows&#46; Writes no record&#46; To search for the bare word index&#44; replay or measure&#44; quote it as a phrase&#46;

Usage: `vericairn search <query> [command] [options]`

Arguments:

- `<query>`: Words&#44; double&#45;quoted phrases and the filters type&#58;&#44; kind&#58;&#44; path&#58;&#44; key&#58;&#44; since&#58;&#44; before&#58; and history&#59; at most 1&#44;024 UTF&#45;8 bytes&#46; Anything else&#44; including engine syntax&#44; is matched as text&#46;

Options:

- `--limit <limit>`: Candidates requested&#58; 10 when omitted&#44; at most 50&#46;
- `--allow-stale`: Answer from the index as it is&#44; labelled stale&#44; when bringing it up to date would overrun the query&#39;s time budget&#46;
- `--method <method>`: keyword &#40;the default&#41; or semantic&#59; semantic search needs a semantic search Adapter&#44; which this release does not include&#44; and is refused with its reason&#46;

Verbs: `index`, `replay`, `measure`

### `vericairn search index`

Bring the machine&#45;local search index up to date with the records and pinned documents&#44; or rebuild it&#44; and show its segments&#44; size and time&#46; The index is derived&#44; owner&#45;only and never committed&#44; exported or served&#59; deleting it loses nothing&#46;

Usage: `vericairn search index [options]`

Options:

- `--rebuild`: Discard every passage and build the index afresh&#46;

### `vericairn search measure`

Run a question set against search and report recall at 5 and 10&#44; mean reciprocal rank&#44; index size and build and query times&#46; Records nothing&#46; When the question set lies inside the estate&#44; candidates from that file itself are skipped&#46;

Usage: `vericairn search measure <questions> [options]`

Arguments:

- `<questions>`: A question set&#58; JSON &#40;format vericairn&#46;search&#45;questions&#47;1&#44; questions of query and expected&#41; or Markdown whose first table has Query &#40;or Question&#41; and Expected columns&#46; Expected names record ids&#44; keys&#44; document revision ids or paths&#46;

Options:

- `--rebuild`: Rebuild the index first and report the full build time&#46;

### `vericairn search replay`

Replay recorded searches&#58; rerun each on exactly its basis&#44; this copy&#39;s or its commit&#39;s read from local history&#44; and compare the ranked candidates&#46; When neither is available it says so and approximates nothing&#46;

Usage: `vericairn search replay [<selection>] [options]`

Arguments:

- `<selection>`: A JSON file holding a search selection&#44; a context package or its manifest&#59; every selection it holds is replayed&#46;

Options:

- `--record <record>`: An agent&#45;run operation record whose context selections and observed searches are replayed&#46;
- `--selection <selection>`: With &#45;&#45;record&#44; only the selection with this hash&#46;

## `vericairn security-reports`

Read the declared repositories&#39; security advisories&#44; drafts and private reports included&#44; and record the operator&#39;s triage&#59; while one is untriaged&#44; every release waits&#46;

Usage: `vericairn security-reports [command] [options]`

Verbs: `poll`, `triage`

### `vericairn security-reports poll`

Read every repository a product&#39;s security&#45;reports declaration names now&#44; through its reader&#44; and show each advisory&#39;s identifier&#44; state&#44; severity and content hash&#59; records and posts nothing&#46;

Usage: `vericairn security-reports poll [options]`

Options:

- `--by <by>`: The operator&#39;s principal id&#59; anyone else is refused alike&#46; Required&#46;

### `vericairn security-reports triage`

Record the operator&#39;s triage of one observed advisory revision by identifier&#44; repository and content hash&#59; the advisory&#39;s text never enters the record&#46;

Usage: `vericairn security-reports triage <advisory> [options]`

Arguments:

- `<advisory>`: The advisory&#39;s GHSA identifier&#44; as poll shows it&#46;

Options:

- `--repository <repository>`: The advisory&#39;s repository as owner&#47;name&#46; Required&#46;
- `--expected <expected>`: The observed revision&#39;s content hash&#44; as poll or attention shows it&#59; a changed advisory is refused&#46; Required&#46;
- `--disposition <disposition>`: security &#40;a vulnerability to fix&#41;&#44; duplicate or no&#45;action&#46; Required&#46;
- `--reason <reason>`: Why&#44; in your own words and at most 500 characters&#44; never the report&#39;s text&#59; required for no&#45;action&#46;
- `--by <by>`: The operator&#39;s principal id&#44; on an admitted device&#46; Required&#46;

## `vericairn sources`

Repositories the estate uses&#58; inspect read&#45;only&#44; adopt as a resource&#44; observe again&#44; and register this machine&#39;s clone&#46;

Usage: `vericairn sources [command] [options]`

Verbs: `inspect`, `adopt`, `observe`, `clone`, `render-review`

### `vericairn sources adopt`

Adopt a repository as a resource by observation&#58; a resource record and a first observation&#59; nothing in the repository changes&#46;

Usage: `vericairn sources adopt <path> [options]`

Arguments:

- `<path>`: Path of a git working tree on this machine&#59; never recorded&#46;

Options:

- `--boundary <boundary>`: Operator&#45;selected local directory that may contain the repository and its Git metadata&#46; Defaults to the repository root&#46;
- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--name <name>`: Display name of the resource&#46; Required&#46;
- `--role <role>`: What the estate uses the repository for&#46; Required&#46;
- `--visibility <visibility>`: public&#44; private or n&#47;a&#46; Default&#58; private&#46;
- `--notes <notes>`: Free text&#46;

### `vericairn sources clone`

Register this machine&#39;s clone of an adopted repository&#44; so that living documents in it can be read at a commit&#59; the path is machine configuration&#44; never a record&#46;

Usage: `vericairn sources clone <path> [options]`

Arguments:

- `<path>`: Path of a git working tree on this machine&#59; never recorded&#46;

Options:

- `--boundary <boundary>`: Operator&#45;selected local directory that may contain the repository and its Git metadata&#46; Defaults to the repository root&#46;
- `--resource <resource>`: Resource record id of the adopted repository&#46; Required&#46;

### `vericairn sources inspect`

Observe a repository read&#45;only&#58; commit&#44; branch&#44; remote&#44; working&#45;tree state&#44; tags&#44; recent history&#46;

Usage: `vericairn sources inspect <path> [options]`

Arguments:

- `<path>`: Path of a git working tree on this machine&#59; never recorded&#46;

Options:

- `--boundary <boundary>`: Operator&#45;selected local directory that may contain the repository and its Git metadata&#46; Defaults to the repository root&#46;

### `vericairn sources observe`

Record a fresh observation of an adopted repository&#46;

Usage: `vericairn sources observe <path> [options]`

Arguments:

- `<path>`: Path of a git working tree on this machine&#59; never recorded&#46;

Options:

- `--boundary <boundary>`: Operator&#45;selected local directory that may contain the repository and its Git metadata&#46; Defaults to the repository root&#46;
- `--resource <resource>`: Resource record id of the adopted repository&#46; Required&#46;
- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;

### `vericairn sources render-review`

Render the exact commits of a repository review from this machine&#39;s registered clone&#46; Writes nothing&#46;

Usage: `vericairn sources render-review <resource> [options]`

Arguments:

- `<resource>`: The current repository resource&#39;s id&#46;

Options:

- `--head <head>`: The exact reviewed head commit&#46; Required&#46;
- `--base <base>`: The exact base commit&#46; Omit only to render the repository&#39;s one baseline&#46;
- `--instructions`: Render each instruction file&#39;s path&#44; exact hash and bytes at the head&#46;

## `vericairn status`

Show the estate&#39;s current state derived from its records&#44; with compact required attention resolved from current evidence&#46; Each item names its exact source and inspection command&#46; &#45;&#45;json includes complete record&#45;derived attention references and exposure intervals verified on this machine&#46; Human status also shows labelled local worker concerns and&#44; when a daemon served it&#44; that daemon&#39;s release against the estate&#39;s pin&#46; Discloses and checks GitHub for a newer published release at most once per 24 hours&#44; shared with Workbench&#59; no identifiers or usage telemetry&#46; Disclosure and upgrade notices go to stderr&#44; leaving stdout and JSON unchanged&#46; Disable with vericairn updates configure &#45;&#45;enabled false&#46; Offline failures keep the cached answer and never fail this command&#46;

Usage: `vericairn status [options]`

Options:

- `--observe`: Explicitly record that a person observed status&#59; requires &#45;&#45;by&#46; Ordinary reads record nothing&#46;
- `--by <by>`: The observing human principal&#59; used only with &#45;&#45;observe&#46;
- `--run-history`: Include exposure summaries for closed run intervals&#46;

## `vericairn support`

Gather what support needs&#44; redacted and shown in full before you share it&#59; sharing is always your own act&#46;

Usage: `vericairn support [command] [options]`

Verbs: `bundle`

### `vericairn support bundle`

A diagnostic bundle&#58; version and build&#44; platform&#44; the estate check&#39;s codes&#44; status counts&#44; recent runtime errors and the relevant configuration&#44; with secrets&#44; tokens&#44; machine paths and record bodies left out or redacted&#46; Shows everything it holds&#59; sends nothing&#46;

Usage: `vericairn support bundle [options]`

Options:

- `--out <out>`: Also write the bundle&#44; byte for byte as shown&#44; to this new file&#59; an existing file is never replaced&#46;

## `vericairn templates`

Inspect declarative template versions&#59; a template grants no authority&#46;

Usage: `vericairn templates [command] [options]`

Verbs: `list`, `show`, `render`, `check`

### `vericairn templates check`

Check every required fact and reference against a separately pinned presentation request&#46;

Usage: `vericairn templates check <request> <candidate> [options]`

Arguments:

- `<request>`:
- `<candidate>`:

### `vericairn templates list`

List available exact template versions&#46;

Usage: `vericairn templates list [options]`

### `vericairn templates render`

Prepare an explicitly adopted presentation from an exact subject&#59; creates no record&#46;

Usage: `vericairn templates render <request> [options]`

Arguments:

- `<request>`: JSON TemplateRenderRequest&#59; an exact template and subject&#44; with any authored fields&#46;

### `vericairn templates show`

Show the complete contract of a template version&#46;

Usage: `vericairn templates show <template> [options]`

Arguments:

- `<template>`:

Options:

- `--version <version>`: Select one exact version&#59; omitted lists every available version of this template&#46;

## `vericairn updates`

Machine&#45;local release check settings shared by the CLI and Workbench&#59; nothing installs or upgrades automatically&#46;

Usage: `vericairn updates [command] [options]`

Verbs: `configure`

### `vericairn updates configure`

Show this machine&#39;s release check setting&#44; or replace it with &#45;&#45;enabled true or false&#46; Enabled by default&#59; the check is unauthenticated and carries no identifiers or usage telemetry&#46; Settings and the timestamped cache stay under VericairnHome&#47;updates&#44; outside repositories and estates&#46; Disabling makes no request and retains the cached answer&#46; This command itself never checks the network&#46;

Usage: `vericairn updates configure [options]`

Options:

- `--enabled <enabled>`: Whether to check for published releases at most once per 24 hours&#44; including failed attempts&#46; False prevents requests&#59; true enables future checks&#46; Omit to show the setting&#46;

## `vericairn version`

Print the version&#59; with &#45;&#45;json&#44; one object whose version field holds it&#46; Discloses and checks GitHub for a newer published release at most once per 24 hours&#44; shared with Workbench&#59; no identifiers or usage telemetry&#46; Disclosure and upgrade notices go to stderr&#44; leaving stdout and JSON unchanged&#46; Disable with vericairn updates configure &#45;&#45;enabled false&#46; Offline failures keep the cached answer and never fail this command&#46;

Usage: `vericairn version [options]`

## `vericairn work`

Create work orders&#59; read briefs and record assignments&#44; attempts&#44; results and amendments&#46;

Usage: `vericairn work [command] [options]`

Verbs: `new`, `move-plan`, `place`, `brief`, `assign`, `attempt`, `progress`, `result`, `review`, `amend`, `takeover`, `observe`, `overlap`

### `vericairn work amend`

Request a change to an assignment&#39;s outcome&#44; scope&#44; target&#44; budget or permitted effects&#59; it authorizes nothing&#46;

Usage: `vericairn work amend <assignment> [options]`

Arguments:

- `<assignment>`: Assignment record id&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--body <body>`: Path to a JSON file holding the body&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;

### `vericairn work assign`

Delegate a work order to a contributor under a brief&#44; pinned to the exact work&#45;order revision&#46;

Usage: `vericairn work assign <work-order> [options]`

Arguments:

- `<work-order>`: Work&#45;order key &#40;for example M1&#45;WORK&#41; or record id&#46;

Options:

- `--contributor <contributor>`: Principal id of the contributor the work is delegated to&#46; Required&#46;
- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--brief <brief>`: Path to a JSON file holding the brief &#40;outcome&#44; sources&#44; permittedChanges&#44; prohibitedEffects&#44; workspace&#44; limits&#44; expectedOutputs&#44; reviewCriteria&#44; recovery&#41;&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;
- `--note <note>`: Free text&#46;
- `--repository <repository>`: From 0&#46;9&#46;4&#58; the repository the work changes&#44; a repository resource&#39;s id or estate&#44; when the brief names none&#46; A brief with a path pattern names its repository&#59; without this&#44; the estate&#39;s own repository fills it when the estate names no repository resource&#46;

### `vericairn work attempt`

Record the start of an attempt by the assignment&#39;s contributor&#46;

Usage: `vericairn work attempt <assignment> [options]`

Arguments:

- `<assignment>`: Assignment record id&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--workspace <workspace>`: Where the work happens&#44; named without machine paths &#40;a repository and branch&#44; a clone&#44; a tool&#41;&#46; Required&#46;
- `--note <note>`: What the contributor intends to do&#46; Required&#46;
- `--at <at>`: Start time&#44; for example 2026&#45;10&#45;13T14&#58;00&#58;00Z &#40;default&#58; now&#41;&#46;

### `vericairn work brief`

Export the brief of a work order&#58; everything a contributor needs&#44; from the records alone&#46;

Usage: `vericairn work brief <work-order> [options]`

Arguments:

- `<work-order>`: Work&#45;order key &#40;for example M1&#45;WORK&#41; or record id&#46;

Options:

- `--agent-context`: Use the measured agent brief served by MCP&#59; named optional bodies stay withheld without a byte allocation&#46;
- `--max-bytes <max-bytes>`: Context byte allocation&#59; implies &#45;&#45;agent&#45;context&#46; Mandatory overflow refuses instead of truncating&#46;
- `--search <search>`: A search query whose top three new candidates join the brief&#39;s package as optional sources pinned by exact hash&#59; repeatable&#44; at most five&#59; implies &#45;&#45;agent&#45;context&#46; Candidates grant no authority&#46;

### `vericairn work move-plan`

Move every planned member of a release carrier together&#44; checking the complete prepared set before writing&#46;

Usage: `vericairn work move-plan <carrier> [options]`

Arguments:

- `<carrier>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--expected <expected>`: Expected current source carrier hash&#46; Required&#46;
- `--expected-work <expected-work>`: JSON file mapping every planned member&#39;s exact revision id to its expected hash&#59; &#123;&#125; for an empty plan&#46; Required&#46;
- `--to <to>`: Destination carrier key or id&#59; choose this or &#45;&#45;version&#46;
- `--expected-target <expected-target>`: Expected destination carrier hash&#44; required with &#45;&#45;to&#46;
- `--version <version>`: New version for the source carrier and its planned placements&#59; choose this or &#45;&#45;to&#46;

### `vericairn work new`

Create a work order from flags&#44; or from 0&#46;9&#46;4 from a possibility&#39;s draft&#44; validate the estate with it&#44; and sign as the author&#46;

Usage: `vericairn work new [options]`

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--key <key>`: Required short upper&#45;case key&#44; for example W&#45;1&#46;
- `--title <title>`: Required short title&#46;
- `--intent <intent>`: Required intent&#58; why this work exists&#46;
- `--scope <scope>`: What is in scope&#59; repeat for each item&#46; At least one is required&#46;
- `--deliverable <deliverable>`: What will exist when the work is done&#59; repeat for each item&#46; At least one is required&#46;
- `--exit-question <exit-question>`: Required question whose honest yes closes the work&#46;
- `--kind <kind>`: ordinary or milestone&#46; Default&#58; ordinary&#46;
- `--after <after>`: Work&#45;order record id this work starts after&#59; repeat for each dependency&#46;
- `--input <input>`: Input reference as type&#58;id&#59; repeat for each input&#46;
- `--from-possibility <from-possibility>`: From 0&#46;9&#46;4&#58; adopt an open possibility&#44; by any revision&#39;s id&#58; its draft work order supplies every field left out&#44; it joins the inputs&#44; and its revision adopting it as the new work order is stored with it&#46; A principal other than its author adopts it&#44; whoever raised it&#44; and no agent tied to its standing agent &#40;named by an assignment of its work or by a revision of its role&#41;&#59; a held finding&#39;s work order is held from disclosure too&#46;

### `vericairn work observe`

Show a work order&#39;s assignments&#44; attempts&#44; results&#44; amendments&#44; reviews and acceptances&#46;

Usage: `vericairn work observe <work-order> [options]`

Arguments:

- `<work-order>`: Work&#45;order key &#40;for example M1&#45;WORK&#41; or record id&#46;

### `vericairn work overlap`

From 0&#46;9&#46;4&#58; list the active assignments by repository and every overlap of their effective permitted paths &#40;permitted patterns less exclusions&#41;&#44; with the patterns&#44; witnesses and resolution of each and the concurrent&#45;paths policies that hold it&#59; with &#45;&#45;brief&#44; preview a draft brief&#39;s overlaps before it is recorded&#46; Reads only&#59; witnesses and integration are read from this machine&#39;s registered clones and labeled so&#46;

Usage: `vericairn work overlap [options]`

Options:

- `--brief <brief>`: Path to a JSON file holding a draft brief&#44; as work assign takes it&#44; or &#39;&#45;&#39; for standard input&#58; its overlaps with the active assignments are previewed&#44; and nothing is recorded&#46;
- `--repository <repository>`: A repository resource&#39;s id or estate&#58; only that repository&#39;s assignments and overlaps&#44; or the repository a draft brief would change when it names none&#46;

### `vericairn work place`

Prepare and sign a work revision in one current release plan or named backlog&#46;

Usage: `vericairn work place <key> [options]`

Arguments:

- `<key>`:

Options:

- `--by <by>`: Acting principal id&#46; Required&#46;
- `--expected <expected>`: Expected current work&#45;order hash&#46; Required&#46;
- `--expected-selection <expected-selection>`: Expected current carrier or placement&#45;policy hash&#46; Required&#46;
- `--release-plan <release-plan>`: Carrier work&#45;order key or id&#46;
- `--backlog <backlog>`: Named backlog in the placement registry&#46;

### `vericairn work progress`

Submit the contributor&#39;s progress claim&#59; only a completed phase writes a record&#46;

Usage: `vericairn work progress <attempt> [options]`

Arguments:

- `<attempt>`: Attempt record id&#46;

Options:

- `--by <by>`: Contributing principal id&#46; Required&#46;
- `--phase <phase>`: Stable lower&#45;case phase name&#46; Required&#46;
- `--note <note>`: The contributor&#39;s claim about this phase&#46; Required&#46;
- `--state <state>`: active or completed&#46; Required&#46;
- `--progress <progress>`: Typed value JSON file &#40;accurate&#44; best&#45;effort or not&#45;measurable&#41;&#44; or &#39;&#45;&#39; for standard input&#46;
- `--status-text <status-text>`: Short status sentence&#59; required when the effective progress request says so&#46;

### `vericairn work result`

Submit the result of an attempt&#58; outcome&#44; summary&#44; outputs by hash&#44; evidence&#44; checks&#44; limitations&#44; unresolved effects&#44; next step&#46;

Usage: `vericairn work result <attempt> [options]`

Arguments:

- `<attempt>`: Attempt record id&#46;

Options:

- `--expected <expected>`: Expected current attempt hash&#59; required when the result carries duties&#46;
- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--body <body>`: Path to a JSON file holding the body&#44; or &#39;&#45;&#39; for standard input&#46; Required&#46;

### `vericairn work review`

Review an exact result with its evidence read&#44; signed as the acting principal&#59; records no acceptance&#46; It always needs &#45;&#45;expected and an admitted device whose key this runtime holds&#46; A result with duties is reviewed this way or with records new review &#45;&#45;expected&#59; a review of a result without duties can be recorded with records new review&#44; which needs neither&#46;

Usage: `vericairn work review <result> [options]`

Arguments:

- `<result>`: Exact current result id&#46;

Options:

- `--by <by>`: Reviewing principal id&#46; Required&#46;
- `--expected <expected>`: Expected current result hash&#46; Required&#46;
- `--body <body>`: Review JSON with independence&#44; outcome&#44; summary&#44; findings and exact read references&#59; &#39;&#45;&#39; reads standard input&#46; Required&#46;

### `vericairn work takeover`

Take over a step an agent holds&#58; the hand&#45;over is a new assignment of the step to a person&#44; carrying the agent&#39;s brief and naming the agent&#39;s assignment&#44; which holds the step from then on&#59; every run of the agent&#39;s assignment still in flight is asked to stop&#44; and its later attempts&#44; progress claims and results are refused&#46; From 0&#46;9&#46;4 a person may hand it to any principal the roster names for its role&#44; citing the lapse ask &#40;&#45;&#45;basis&#41;&#46; A person records it&#44; the one taking the step over&#44; the sponsor of its goal or an operator&#44; never an agent&#46;

Usage: `vericairn work takeover <assignment> [options]`

Arguments:

- `<assignment>`: Assignment record id&#46;

Options:

- `--by <by>`: Authoring principal id &#40;ULID&#41;&#46; Required&#46;
- `--contributor <contributor>`: Who takes the step over&#58; a person&#44; or from 0&#46;9&#46;4 any principal the roster names for its role with &#45;&#45;basis&#59; the recording principal when omitted&#46;
- `--note <note>`: Why&#59; a sentence naming the hand&#45;over when omitted&#46;
- `--basis <basis>`: From 0&#46;9&#46;4&#58; the lapse ask about the agent&#39;s assignment that the hand&#45;over answers&#44; recorded as its basis&#59; required to hand the step to anyone but a person&#46;

## `vericairn worker`

The worker &#40;vericairn&#46;worker&#47;1&#41;&#58; a coding agent carries one assignment toward its exit question through a launcher&#44; in a workspace on a work branch&#44; with its cap from its goal&#39;s budget recorded before it starts and its observed usage after&#46; It accepts nothing&#59; the agent&#39;s result is a claim another principal reviews&#46;

Usage: `vericairn worker [command] [options]`

Verbs: `launchers`, `configure`, `qualify`, `run`, `stop`, `drill`, `settle`, `runs`

### `vericairn worker configure`

Show or replace this machine&#39;s workspace root&#44; a native launcher&#39;s configuration with &#45;&#45;launcher&#44; or a workspace setup command for a launcher or a repository&#46; &#45;&#45;workspaces sets an absolute root for every launcher&#46; With no choices&#44; show what is configured&#59; setting a launcher requires both model and effort and replaces the allowlists&#46; Show&#44; import or remove the separately provisioned Claude Code setup token&#46; Settings and provisioned sign&#45;in have separate owner&#45;only files under VericairnHome&#46; This command calls no API and runs no probes&#46;

Usage: `vericairn worker configure [options]`

Options:

- `--launcher <launcher>`: The native launcher&#58; codex or claude&#45;code&#59; omitted to show or set the workspace root&#46;
- `--workspaces <workspaces>`: Absolute machine&#45;local workspace root for every launcher&#44; outside repositories&#44; estates and ancestors holding harness configuration&#46; New roots are owner&#45;only&#46; Omit &#45;&#45;launcher&#46;
- `--model <model>`: Default portable model selector&#59; required with &#45;&#45;effort when setting&#46;
- `--effort <effort>`: Default effort in the launcher&#39;s native vocabulary&#59; required with &#45;&#45;model when setting&#46;
- `--allow-model <allow-model>`: Permitted model selector&#59; repeatable&#44; including the default&#46; Omitted&#58; only the default model&#46;
- `--allow-effort <allow-effort>`: Permitted native effort&#59; repeatable&#44; including the default&#46; Omitted&#58; the launcher&#39;s supported efforts&#46; Never expands its capabilities&#46;
- `--adapter <adapter>`: Operator&#45;only efficiency&#45;adapter admission&#58; local&#45;lossless or disabled&#46; Separate from launcher defaults&#46; Do not enable before its security review&#46;
- `--allow-launcher <allow-launcher>`: Launcher admitted for &#45;&#45;adapter local&#45;lossless&#58; codex or claude&#45;code&#59; repeatable&#46;
- `--repository <repository>`: The repository resource a setup command belongs to&#59; alone&#44; show its setup command&#46;
- `--setup-command <setup-command>`: An executable&#44; or a JSON array of it and its arguments&#44; that the worker runs in a run&#39;s workspace before the agent starts&#44; as you and outside the agent&#39;s sandbox&#44; for &#45;&#45;launcher or &#45;&#45;repository&#59; a repository&#39;s comes before a launcher&#39;s&#46; The workspace holds the work branch&#44; which an earlier run&#39;s agent may have changed&#44; so a command that runs the branch&#39;s own scripts runs that content as you&#46; It receives the environment a harness would&#44; without credential or loader variables&#44; and only the variables &#45;&#45;setup&#45;variable names besides&#46; Only its status&#44; exit code and duration are recorded&#46;
- `--setup-timeout <setup-timeout>`: The setup command&#39;s deadline in seconds&#44; 1 through 600&#59; 300 when omitted&#46;
- `--setup-variable <setup-variable>`: A variable of the worker&#39;s environment that the &#45;&#45;setup&#45;command it is given with receives besides a harness&#39;s own&#44; as the worker holds it&#44; even a credential&#59; repeatable&#44; never a VERICAIRN&#95; variable&#46;
- `--clear-setup`: Remove the setup command of &#45;&#45;launcher or &#45;&#45;repository&#46;
- `--import-setup-token`: Import the bare token from claude setup&#45;token for &#45;&#45;launcher claude&#45;code&#46; Wait for the hidden prompt before entering it&#44; or use &#45;&#45;token&#45;stdin&#46; Requires &#45;&#45;account&#45;type&#46;
- `--account-type <account-type>`: State the account type for &#45;&#45;import&#45;setup&#45;token&#58; pro or max&#46;
- `--token-stdin`: Read one bare token from redirected standard input for &#45;&#45;import&#45;setup&#45;token&#46;
- `--remove-setup-token`: Remove the locally provisioned Claude Code setup token&#46; Revoke it separately in your Claude account&#46;

### `vericairn worker drill`

From 0&#46;9&#46;4&#58; the timed stop drill&#46; The worker on the runtime&#39;s machine starts a scratch run that ignores the stop it is sent&#44; asks it to stop as &#39;worker stop&#39; does&#44; and records the time from the stop to the observed containment and to the run&#39;s last write as a stop&#45;drill verification of the estate&#46; A run not contained within the limit fails the drill&#44; which is attention&#46;

Usage: `vericairn worker drill [options]`

Options:

- `--by <by>`: The principal running the drill&#44; whose admitted device on this machine signs its verification&#46; Required&#46;
- `--grace <grace>`: Seconds the scratch run has to stop once the stop is transmitted before its process tree is killed&#44; 0 to 3600&#59; the worker&#39;s default&#44; ten&#44; when omitted&#46;
- `--limit <limit>`: Seconds from the stop to containment that pass the drill&#44; 1 to 3600&#59; 60 when omitted&#46;

### `vericairn worker launchers`

List the coding&#45;agent launchers available to the runtime&#44; providers of vericairn&#46;launcher&#46;agent&#47;1&#44; with their settings and limitations&#46;

Usage: `vericairn worker launchers [options]`

### `vericairn worker qualify`

Record an authorized human&#39;s qualification of one exact installed harness version from local probe digests&#58; version&#44; help&#45;confirmed flags&#44; closed tools&#44; isolated configuration&#44; login boundary and effective MCP&#46; Confinement probes may start a scripted local harness turn without live inference or assignment dispatch&#46; A qualification grants no version range or work acceptance&#46; Admission allows the shipped baseline or a current qualification whose repeated local probes have identical digests&#46; Claude Code setup&#45;token sign&#45;in always requires a format&#45;3 qualification with the operator&#39;s account type statement&#46; A superseding record revokes the qualification&#46; The existing inventory policy still applies&#46; Remote cannot qualify a harness&#58; qualification is machine&#45;local&#46; With &#45;&#45;check&#44; probe Claude Code&#39;s local inventory and report the provisioned sign&#45;in&#44; version qualification and model setting&#46; The check needs no person and writes no record&#46;

Usage: `vericairn worker qualify [options]`

Options:

- `--launcher <launcher>`: The native launcher&#58; codex or claude&#45;code&#46; Required&#46;
- `--by <by>`: Required to record a qualification&#46; A human operator or human explicitly granted the qualify scope&#59; never an agent&#46;
- `--setting <setting>`: Local launcher setting as name&#61;value&#44; including command&#61;&lt;executable or JSON array&gt;&#59; repeatable&#46; Values are never recorded&#46;
- `--confinement`: Require confinement from the controlled probe&#46; In 0&#46;9&#46;5 the confinement probe is a diagnostic&#46; No shipped launcher is counted confined on macOS&#44; Linux or Windows&#46; RUN&#45;10 takes up the confinement redesign&#46;
- `--check`: Check the launcher here without recording a qualification or using a person&#39;s device&#46;

### `vericairn worker run`

Run a coding agent on an assignment&#46; The worker checks the active goal and its budget&#44; this machine&#39;s device custody&#44; and the run&#39;s holds&#44; reads and sends before preparing a workspace and recording the intent&#46; It launches the harness with the brief and MCP server&#44; then observes the run and records its usage&#46;

Usage: `vericairn worker run <assignment> [options]`

Arguments:

- `<assignment>`: The assignment the agent carries&#44; whose contributor it is&#46;

Options:

- `--launcher <launcher>`: The launcher&#58; claude&#45;code&#44; codex or generic &#40;generic process launch is not complete agent support&#41;&#46; Required&#46;
- `--agent <agent>`: The agent principal the harness acts for&#58; the assignment&#39;s contributor&#44; with an admitted device whose key this machine holds&#46; Required&#46;
- `--by <by>`: The principal recording the run&#58; the operator&#44; the goal&#39;s sponsor when the sponsor is a person&#44; or a principal with the local&#45;engineering scope&#46; Required&#46;
- `--repository <repository>`: The repository resource whose clone&#44; registered on this machine &#40;vericairn sources clone&#41;&#44; the workspace is made from&#46; Required&#46;
- `--goal <goal>`: The goal the run is charged to&#44; when the work belongs to more than one active goal&#46;
- `--branch <branch>`: The work branch&#59; work&#47; and the work order&#39;s key when omitted&#46; A later run of the branch continues in its workspace&#46;
- `--base <base>`: What a new work branch starts from&#59; the clone&#39;s HEAD when omitted&#46;
- `--wall-minutes <wall-minutes>`: The run&#39;s cap in wall minutes&#59; what remains of the goal&#39;s budget when omitted&#44; and never more&#46;
- `--setting <setting>`: A launcher setting as name&#61;value&#44; for example command&#61;&lt;executable or JSON array&gt;&#59; repeatable&#46;
- `--prepare-only`: Prepare and register a workspace for inspection&#44; print its location and exit&#46; This runs no harness probe or setup command and records and launches nothing&#46; A subsequent run replaces uncommitted and ignored files and runs its configured setup command&#46;
- `--detach`: Return once the harness is launched&#44; leaving the run to the daemon that serves the estate&#59; without it the command waits until the run settles&#44; and Ctrl&#43;C asks it to stop&#46;
- `--configuration <configuration>`: Named local launcher configuration&#59; required choices never fall back to ambient harness settings&#46;
- `--execution <execution>`: An explicit execution choice as name&#61;value&#58; model&#44; effort&#44; provider&#44; destination&#44; dataBoundary or adapter &#40;disabled or local&#45;lossless&#41;&#59; repeatable&#46; Adapter admission requires the operator&#39;s efficiency&#45;adapter setting&#46; Inherited restrictions still apply&#46;
- `--input-tokens <input-tokens>`: Context input allocation&#44; within the run&#39;s token reservation&#59; not measured consumption&#46;
- `--output-tokens <output-tokens>`: Output allocation&#44; within the run&#39;s token reservation&#59; not measured consumption&#46;
- `--context-bytes <context-bytes>`: Maximum canonical context payload bytes&#44; separate from token reservations&#59; mandatory originals and accounting must fit&#46;
- `--context-package <context-package>`: Optional expected hash of the context package assembled for this run&#59; a mismatch refuses dispatch&#46;
- `--search <search>`: A search query whose top three new candidates join the run&#39;s package as optional sources pinned by exact hash&#59; repeatable&#44; at most five&#46; They grant no authority&#44; and the run&#39;s intent records each selection &#40;record format 3&#41;&#46;

### `vericairn worker runs`

List the agent runs with their caps&#44; their observed usage&#44; what each is charged &#40;its cap for what was not reported&#44; and while in flight&#41; and their stops&#44; and the ledgers of their goals&#46;

Usage: `vericairn worker runs [options]`

### `vericairn worker settle`

Settle an exited run whose settlement could not be recorded&#44; using the worker&#39;s retained observation on this machine&#44; or a run whose supervising worker and harness are gone&#44; with nothing observed for longer than its stall limit&#44; as exited without observation&#46; Missing facts remain unresolved&#46;

Usage: `vericairn worker settle <run> [options]`

Arguments:

- `<run>`: The run&#39;s id&#44; any operation revision id&#44; or its identity&#46;

Options:

- `--by <by>`: The principal asking&#59; the same authority as stopping this run&#46; Required&#46;
- `--records-checked`: Confirm that no branch or copy of the estate holds a settlement for the run&#59; required when its retained observation is already marked settled but these records hold none&#46;

### `vericairn worker stop`

Ask a run to stop and report what was observed&#58; the request&#44; its transmission to the harness&#44; the harness&#39;s acknowledgment&#44; an escalation after the grace period and the containment&#44; each only once observed&#46; A stop that is not observed is reported as requested&#59; a run whose supervising worker and harness are gone&#44; with nothing observed for longer than its stall limit&#44; is settled as exited without observation&#46;

Usage: `vericairn worker stop <run> [options]`

Arguments:

- `<run>`: The run&#58; its id&#44; the id of any of its operation&#39;s revisions&#44; or its identity&#46;

Options:

- `--by <by>`: The principal asking for the stop&#46; Required&#46;
- `--reason <reason>`: Why&#46;
- `--grace <grace>`: Seconds the harness has to stop once the stop is transmitted before its process tree is killed&#59; the worker&#39;s default&#44; ten&#44; when omitted&#46;

Build version: 0&#46;9&#46;5; provenance instant: 2026&#45;12&#45;10T20&#58;04&#58;03Z.

## Generation basis

Build commit: `e6acdc8a9aea110b8754a611197eb0aceb7345b9`.

Generator: `vericairn.software/cli-reference/1`; implementation: `vericairn.software.companions/1`; source digest: `sha256:8051f72e0ab3f1c701a6815a44352bfdf7a1b99f0cda1d07f7d3241217b422b1`.

Input digest: `sha256:88ef4e54e1eb0b7bd53c90d12f1ea5187a8e823bbab3f15cae01666cc19bb9d7`.

| Input | SHA-256 | Bytes |
|---|---|---|
| inputs&#47;commands&#46;json | `sha256:2777069c961f362bc8b1837c95cdadaa5704fd6be2e4b0b272f3c71c2e4a9081` | 183087 |
