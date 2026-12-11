# Run an estate with people and agents

Use this arrangement when agents contribute under a person's direction and a
person decides whether the work is acceptable. Agent principals, admitted devices,
assignments, results and reviews work today; the charter's operating-mode field
and mode-specific checks are planned.

This guide uses the current build's existing commands. See
[people only](people-only.md) for an entirely human workflow and
[agents only](agents-only.md) for agent review and ordinary-work acceptance under
an operator's standing grant.

| Responsibility | In this walkthrough |
| --- | --- |
| Scope, assignment, identities and reserved acts | Human operator |
| Produce the file and submit evidence | Agent contributor |
| Review and accept the exact result | Human operator |

For a larger team, a different agent may review the contributor's result, honestly
labelled `independent-agent`. A separate authorized principal accepts it; the
contributor does not accept its own result in this arrangement. A role name alone
does not grant acceptance authority. The agents-only guide demonstrates the
existing `accept-work` grant; releases and milestones still need a person.

## Set up a practice estate

Install the [command line](install.md) first. These examples require Bash, Git and
Python 3, with `vericairn` on the command search path. On Windows, install
[Git and Python](install.md#prerequisites-for-the-examples), then open Git Bash
to run the blocks. With the NuGet tool, replace the
executable `vericairn` with `dotnet vc` throughout. Run the blocks in order in one
Bash session, starting in an empty practice directory. `field` reads one field
from a JSON receipt, so the examples use the identities your estate actually creates.

The walkthrough is offline. Its first Vericairn command disables the machine's
optional release checks; that setting persists until you enable it again through
the [release notice settings](software.md#newer-release-notices-073).
File custody here is for disposable practice identities. For a real estate, use
each person's own device and the strongest available custody, with presence where
supported; follow [devices and admission](operator-guide.md#3-principals-devices-and-admission).
When a presence prompt expires, is refused or times out while you enroll a device, follow
[enrollment troubleshooting](enrollment-troubleshooting.md) and inspect before running anything again.
When a signed command fails at once, before any dialog, as one run from a sandboxed process can, tell a sandbox limit from
a missing helper or a refusal with [a signed command that fails at once](enrollment-troubleshooting.md#a-signed-command-that-fails-at-once-094).
Keep signing keys outside the repository and never give an agent a person's key.

From 0.9.4 a person's Mac device may ask one presence check for an operator action's announced list, a presence
session, instead of one check for every signature: only with a release build's signed helper on a macOS version that
release lists as qualified, and until a release qualifies one, every signature keeps its own check. Records a person
judges are listed by exact hash, at most 16 to a check, and acts on the root of trust and on policy keep their own check.
An estate that wants one check per signature sets the charter's `policies.presence` to `per-signature`, and a device's
owner can ask the same on the machine holding the key with `vericairn devices presence`; the stricter wins. Nothing binds
a presence key to Vericairn's helper: a program running as you can use your key after one approval of a dialog it wrote,
so refuse a dialog you did not expect ([presence sessions](operator-guide.md#presence-prompts-announced-and-counted-093)). Agents and services
sign without presence, as before. The worker's custody guard still counts a Secure Enclave key with presence: a session
opens only on a presence check and signs only its list, and while a run this machine's worker started is unsettled under
the person's own operating-system user, records the person judges each ask their own check and only an action's mechanics
share one. An agent the runtime did not start, such as one you run by hand under your own user, can still ask the runtime
for an operator action on the local socket and cause a check, as it could cause a prompt before; read the dialog, and set
per-signature presence where that matters. From 0.9.5, a repository baseline, commit-range review or instruction-file
review can cut when the runtime observes a person's verified-presence signature from a device outside the open
unconfined reading intervals that would list it. Use a Mac with the Secure Enclave helper after clearing open
reading runs. The runtime accepts verified Android presence signatures on instruction-file reviews and run
reconciliations through the SDK. Use the SDK or desktop command line for these actions. In 0.9.5 the runtime
also verifies rendered cuts of individual records and exact stop approvals.
Remote shows eligible cuts whose material it can render in full.
[Review procedure](holds-reads-sends.md)

From 0.9.5, an MCP session the runtime did not launch has unknown exposure and cannot read outside text. The serving
runtime marks a person's or service's session writes as outside-derived in its live store and owner-only write receipts.
That evidence stays on the serving machine. A clone with only the records can still derive the unknown origin of an
agent-signed record when it lacks evidence of an admitted run write.

```bash
set -euo pipefail
if ! command -v python3 >/dev/null; then
  python3() { python "$@"; }
fi
python3 --version
field() {
  python3 -c 'import json,sys; print(json.load(sys.stdin)[sys.argv[1]])' "$1"
}
mkdir people-and-agents-estate
cd people-and-agents-estate
git init --quiet
git config core.autocrlf false
mkdir -p .vericairn/guide docs
printf '.vericairn/\n' > .gitignore
vericairn updates configure --enabled false
vericairn --json estate init --name "People and agents practice" --slug people-and-agents-practice \
  --purpose "Practice a reviewed local documentation task." \
  --operator-name "Practice Operator" --organization "Practice" \
  > .vericairn/guide/init.json
operator=$(field operator < .vericairn/guide/init.json)
operator_device=$(vericairn --json devices create --principal "$operator" \
  --name "Operator practice device" --custody file | field id)
vericairn devices admit "$operator_device" --by "$operator" \
  --note "Admit the practice operator."
```

Initialization pins the running build's source commit and creates the human
operator, charter, manifest and bootstrap scripts. It does not select an operating
mode. Use an installed build that reports its source commit; a build without one
needs the explicit commit option described in the
[initialization guide](operator-guide.md#2-create-an-estate).

The operator adds an agent contributor with its own device. The product name
names a harness, not a model or a grant of authority.

```bash
vericairn --json records new principal --by "$operator" --body - \
  > .vericairn/guide/contributor.json <<'JSON'
{"kind":"agent","name":"Practice Author","roles":["contributor"],"agent":{"vendor":"OpenAI","product":"Codex"}}
JSON
contributor=$(field id < .vericairn/guide/contributor.json)
contributor_device=$(vericairn --json devices create --principal "$contributor" \
  --name "author practice device" --custody file | field id)
vericairn devices admit "$contributor_device" --by "$operator" \
  --note "Admit the practice author."
```


```bash
vericairn devices list
vericairn estate check
```

Every listed practice device should be admitted, and the check should report zero
errors and warnings. Receipts under `.vericairn/guide` are local scratch; the
records themselves are authored only by Vericairn.

## Work a task through review and acceptance

The deliverable is one local file containing `Ready for review.` and a newline.
The operator creates an ordinary work order; the operator assigns it to the contributor.
The brief names the scope, evidence and prohibited effects before work begins.

```bash
vericairn --json work new --by "$operator" --key GUIDE-1 \
  --title "Write a readiness note" \
  --intent "Practice producing and accepting an exact local output." \
  --scope "docs/readiness.txt" --deliverable "docs/readiness.txt" \
  --exit-question "Does the reviewed file contain the required sentence and newline?" \
  > .vericairn/guide/order.json
order=$(field id < .vericairn/guide/order.json)
vericairn --json work assign GUIDE-1 --contributor "$contributor" --by "$operator" \
  --brief - > .vericairn/guide/assignment.json <<JSON
{
  "outcome":"A reviewed readiness note.",
  "sources":[{"type":"work-order","id":"$order"}],
  "permittedChanges":["docs/readiness.txt"],
  "prohibitedEffects":["no publication","no spending","no credential use"],
  "workspace":["practice estate, local working tree"],
  "limits":["one local documentation task"],
  "expectedOutputs":["docs/readiness.txt"],
  "reviewCriteria":["The file is exactly Ready for review. followed by a newline.","The output hash and byte count match."],
  "recovery":"Read this brief and the latest result before continuing."
}
JSON
assignment=$(field id < .vericairn/guide/assignment.json)
vericairn work brief GUIDE-1
attempt=$(vericairn --json work attempt "$assignment" --by "$contributor" \
  --workspace "practice estate, local working tree" \
  --note "Write and check the readiness note." | field id)
printf 'Ready for review.\n' > docs/readiness.txt
python3 - <<'PY' > .vericairn/guide/result-body.json
import hashlib, json
from pathlib import Path
data = Path('docs/readiness.txt').read_bytes()
assert data == b'Ready for review.\n'
print(json.dumps({
    'outcome': 'completed',
    'summary': 'Wrote and checked the readiness note.',
    'outputs': [{'name': 'readiness note', 'location': 'docs/readiness.txt',
                 'hash': 'sha256:' + hashlib.sha256(data).hexdigest(), 'bytes': len(data)}],
    'evidence': [{'summary': 'Compared the file bytes with the required sentence and newline.'}],
    'checks': [{'name': 'exact content', 'outcome': 'passed', 'summary': 'The bytes match.'}],
    'limitations': ['A local documentation exercise; no software release was built.'],
    'unresolvedEffects': [],
    'nextStep': 'A different principal reviews and accepts the exact result.'
}))
PY
vericairn --json work result "$attempt" --by "$contributor" \
  --body .vericairn/guide/result-body.json > .vericairn/guide/result.json
result=$(field id < .vericairn/guide/result.json)
result_hash=$(field hash < .vericairn/guide/result.json)
```

The result is now a claim awaiting review. The operator reads the stored result and
the actual output, then records a review of that exact result hash. The expected
hash also guards against the result changing before the review is recorded. In real work,
the reviewer performs these checks using their own admitted device; changing the
name passed to a command does not make a person's inspection independent.

```bash
vericairn --json records show "$result" > .vericairn/guide/result-record.json
cat docs/readiness.txt
python3 - <<'PY'
import hashlib, json
from pathlib import Path
record = json.loads(Path('.vericairn/guide/result-record.json').read_text())
output = record['body']['outputs'][0]
data = Path(output['location']).read_bytes()
assert data == b'Ready for review.\n'
assert output['bytes'] == len(data)
assert output['hash'] == 'sha256:' + hashlib.sha256(data).hexdigest()
print('Content, byte count and hash match the recorded output.')
PY
vericairn --json records new review --by "$operator" \
  --subject "result:$result:$result_hash" --expected "$result_hash" --body - \
  > .vericairn/guide/review.json <<JSON
{
  "independence":"operator",
  "outcome":"pass",
  "summary":"Read the result and verified the exact file content, byte count and hash against the brief.",
  "findings":[],
  "read":[{"type":"result","id":"$result","hash":"$result_hash"}]
}
JSON
review=$(field id < .vericairn/guide/review.json)
vericairn records new acceptance --by "$operator" \
  --subject "result:$result:$result_hash" --body - <<JSON
{
  "statement":"Accept the exact readiness-note result from its passing review.",
  "basis":["$review"],
  "self":false
}
JSON
vericairn work observe GUIDE-1
vericairn status
vericairn estate check
```

The observation should show a completed, accepted result with its review and
acceptance; the estate check should still have zero errors and warnings. This
accepts the result, not a release, and it does not close the work order: `GUIDE-1`
stays planned until a review of the work order and an acceptance of it close it, as
[review and acceptance](operator-guide.md#6-review-and-acceptance) describes. A review
used as an acceptance basis must judge the same subject: do not reuse this result
review to accept a work-order record.
Changed output needs a new result and a fresh review and acceptance of its hash.
A failed check calls for a `partial` or `blocked` result with limitations and a
next step; a review with findings calls for another attempt, not a passing label.

Commit the estate's records and the deliverable when satisfied. Local receipts and
keys are not part of that commit. Git history carries the signed records between
clones; it does not confer signing authority.

## Run the daily loop

```bash
vericairn status
vericairn progress
vericairn ask --to "$operator"
vericairn policies list
vericairn policies check
vericairn work observe GUIDE-1
vericairn estate check
```

The person selects the next work order and its limits, assigns the agent,
and inspects the returned evidence and output before review and acceptance.
Watch worker observations as well as the agent's claims. Answer the operator's
asks with explicit decisions; silence does not authorize another effect.

Read policy findings together with their basis. The default evaluation uses the
latest recorded timestamp, so it is not a live deadline clock. An unavailable
source remains unavailable, and a refuse-level finding holds release submission
even when the estate check reports it as a warning. An empty policy list in this
practice estate does not clear a real estate's obligations. See
[estate policies](policies.md) for adoption, exact approvals and release gates.

Keep a result and its next step before handing work over. Reconcile an uncertain
external effect under its existing identity before retrying it; an effect needs
recorded intent before dispatch and observation afterwards. A successful process
exit, a green check or an agent's progress claim does not accept work.

## Connect an agent and run real work

The walkthrough above rehearses record authoring with practice identities. It
does not launch a coding harness or establish that an independent agent inspected
the output. For real work, the operator admits each agent's device on the machine
where it runs and supplies that agent with its exact assignment brief.

For an MCP-capable harness, configure its stdio server to run the following command
from the estate directory, using the contributor id saved above. A client
configuration needs the actual id, not an unexpanded shell variable. This server
waits for the client's protocol input; it is not a command that prints a report
and exits. Disconnect the client to end the session before using the embedded
runtime from another process.

```bash
vericairn mcp serve --as "$contributor"
```

Give the agent the assignment id and require it to read its brief, record its own
attempt with `work_attempt`, and submit its own evidence and result with
`work_result`. Those tools bind authorship to the connected principal. Missing an
admitted key makes the server read-only. The server does not activate, fund or
accept goals or launch workers. Its `work_review` tool is operator-only; an agent
reviewer uses an authorized CLI or SDK record-authoring route as in this guide,
not that MCP tool. See [MCP setup](mcp.md) and
[agent builders](agent-builders.md). For simultaneous clients, arrange the daemon
first as described in the MCP guide; two embedded sessions cannot share the store.

For Vericairn-managed coding runs, complete the
[worker setup](operator-guide.md#18-routing-asks-and-the-worker) and
[worker requirements](software.md#coding-agents-the-worker-and-its-launchers):
a registered repository clone, an exact configured and qualified launcher, the
agent's admitted device, and an active goal with an authorized budget. The person
who decides for the goal activates and funds it. The operator, a human sponsor or
a principal holding `local-engineering` can dispatch an eligible step. Community
dispatches one step per call; unattended multi-step scheduling is not built.

Keep every person's signing key inaccessible to the worker account or use
custody that requires the owner's presence. The practice file keys above are
usable without presence. The worker refuses launch if it can use any person's
unattended key or cannot establish safe custody. A custody exception leaves
the launch guard in force. Spending limits are
soft, and unknown usage is charged at the run's cap. Agent claims and the worker's
observed liveness, usage and settlement are different evidence.

## What stays with a person

The estate has a human operator at its root. In this guide, people administer
principals and devices, admit and revoke devices, change the charter, and grant,
withdraw or renew authority. Agents use only their own admitted signing devices.
Keep the `operator` role and `administer` scope with people. The planned universal
refusal of agent administration is not implemented; these arrangements must be
maintained by the operator with the current role and grant system.

The human operator accepts every release and milestone, authorizes publication
and spending, and keeps credentials in human custody. Ordinary-work grants do not
confer those permissions. For a product release, follow the
[release journey](operator-guide.md#8-releases): inspect the candidate's evidence
and applicable gates, accept it, and authorize publication separately.
Legal commitments (contracts, terms and filings), transfers of estate, product,
domain or account ownership, and destructive operations on the estate's records
or repositories stay with people in every mode, including the planned agents mode.
Granting, widening or renewing a planned delegated reserved act also stays human;
even a planned credential-use grant would leave the credential material in human custody.

The operator retains the ability to withdraw authority, pause goals and request
run stops. Pausing a goal prevents further dispatch; it does not stop a run already
in flight. A stop request is distinct from observed containment and settlement;
check those facts before assuming a run ended. Nothing an agent writes removes
the operator's authority. Follow the
[worker's stop and custody rules](software.md#coding-agents-the-worker-and-its-launchers)
when agents are running.

## Run exposure (0.9.5)

See [operating under holds, reads and sends](holds-reads-sends.md#operate-before-a-launcher-qualifies) for the worker's admission gate, repository baselines and when a person needs to take the step.

## Planned, not available

The accepted operating-mode design separates the intended arrangement from today's
implementation. These parts are planned and have no release placement yet:

- `ESTATE-02`: charter fields `operatingMode` and `checkpointDays`, mode changes and
  contradiction warnings, people-mode refusal of agent authorship, assignments and
  runs, and the universal refusal of never-delegable acts by agents.
- `ID-04`: checked, bounded, expiring grants for `accept-release`, `publish`, `spend`
  and `use-credential`, plus refusal and asks outside their bounds. Today an unknown
  authority scope can be stored as free text; these four names grant no such power.
- `OPS-06`: human checkpoints and the agents-only attention view, including grant
  bounds, expiry, delegated acts and renewal asks. The accepted design calls for
  grants to return to a person within at most 30 days; no automatic checkpoint or
  renewal mechanism exists today.

Do not add those charter fields or assume those refusals or delegations exist.
Changing today's arrangement means a person deliberately changes principals,
assignments and current grants and handles any running work; there is no shipped
atomic mode-switch operation. The current attention views still show ordinary
asks, policies, work and worker observations.
