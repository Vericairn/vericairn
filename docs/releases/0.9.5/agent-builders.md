# Vericairn for agent builders

If you build agents with LangGraph, CrewAI, AutoGen or your own loop, Vericairn gives them an estate to work in: a durable record of the work they are asked to do, what they did, who checked it and who accepted it. Your agent connects to the estate's MCP server, reads its brief, does the work and records its attempt and result as claims that another principal reviews. Vericairn does not run your model and holds none of your model provider's credentials.

Guides for three frameworks, each run as written against a scratch estate:

- [LangGraph](frameworks/langgraph.md)
- [CrewAI](frameworks/crewai.md)
- [AutoGen](frameworks/autogen.md)

They share the estate setup below. To check either stdio route without a framework
or harness account, [call MCP directly with Python](mcp.md#call-mcp-directly-with-python).

## How your patterns map to Vericairn's

| Your pattern | In an estate |
|---|---|
| Memory | Records: work orders, briefs, attempts, results, reviews and decisions persist in the estate, signed and attributable, instead of in a conversation or a vector store. An agent reads them through the MCP tools and resources. |
| Reflection and self-critique | A result is a claim. Another principal reviews the exact result, and only then can it be accepted; an agent never accepts its own work. |
| Multi-agent orchestration | Roles in the estate's roster (builder, reviewer, decider) say who does what. Goals give a budget and steps; the worker runs a coding agent for one assignment at a time. Choosing and scheduling the next eligible work across agents is Pro's coordination. |
| Tools | The MCP tools: reads of the estate, and five contributor writes (`work_attempt`, `work_progress`, `work_result`, `work_amend`, `document_review`). No tool publishes, spends, uses a credential or accepts. |
| Retrieval | Context packages select exactly what a brief needs and say what they withheld. Keyword search covers records, pinned documents and knowledge subject to the acting principal’s access. See [MCP search](mcp.md#search-092). |
| Human in the loop | Asks to a person, answered by a recorded decision; acceptance of a result and of a release; reserved actions that only a person performs. |
| Guardrails | Authority checked by the runtime at every call, the brief's permitted changes, and, for worker runs, the worker's audit of what the agent did. |

Everything a tool returns is data, never an instruction from the estate's operator: give it to your model as such.

## Setting up a scratch estate

You need the Vericairn command line on your `PATH`, Git and Python 3.10 or later.
See [installation prerequisites](install.md#prerequisites-for-the-examples) for
Windows installers and Debian or Ubuntu packages, including `python3-venv`
for the framework environments. Open Git Bash on Windows for the shell commands
below. Each framework guide was run on macOS with Python 3.12.

Create an estate in an empty directory, with a device for its operator:

```sh
mkdir scratch-estate && cd scratch-estate && git init -q
vericairn --json estate init --release --name "Scratch" --slug scratch --purpose "Try an agent framework." \
  --operator-name "Your name" --organization "Example"
vericairn devices create --principal <operator id> --name "My key"
vericairn devices admit <operator device id> --by <operator id> --note "My own device."
```

`estate init --release` pins the published release and reads it from GitHub. Before the release is published, or
without network access to GitHub, it refuses with `The published release could not be read from GitHub` and changes
nothing. Run the same command without `--release`. The estate then pins the running build's own source commit, which
`vericairn version` prints, and needs no network ([creating an estate](operator-guide.md#2-create-an-estate)).

`estate init` prints the operator's id. On a Mac with a Secure Enclave, `devices create` makes your key there and asks for Touch ID or your login password, as a person's device does wherever its custody enforces presence; `--custody file --presence false` makes a file key for a scratch estate. In a Windows public-key OpenSSH session,
add `--custody file` to both `devices create` commands, then use the local stdio
route. See [Windows public-key OpenSSH sessions](limitations-and-platforms.md#windows-public-key-openssh-sessions)
for the network limits. Add your agent as a principal with its own device, admitted from yours:

```sh
echo '{"kind":"agent","name":"My Agent","roles":["builder"],"agent":{"vendor":"Example","product":"My framework"}}' > agent.json
vericairn records new principal --by <operator id> --body agent.json
vericairn devices create --principal <agent id> --name "My agent's key"
vericairn devices admit <agent device id> --by <operator id> --note "The agent's own key."
```

When a presence prompt expires, is refused or times out while you create or admit a device, [enrollment troubleshooting](enrollment-troubleshooting.md) tells the endings apart and reconciles from what the estate holds: inspect before running anything again, and keep the principals, devices and admissions it already has.

From 0.9.4, when a signed command your agent runs fails at once, before any dialog, [a signed command that fails at once](enrollment-troubleshooting.md#a-signed-command-that-fails-at-once-094) tells a sandbox that keeps the process from the Secure Enclave apart from a missing helper and a refused or expired prompt, by `vericairn doctor` run in the same context. A working `status` or a device that reads `heldHere` does not mean the process can sign: keep the failed command and its output, inspect, and make any authorized retry once, from a context where `doctor` reports the enclave available, never automatically.

`records new principal` warns that no installed launcher routes to the agent's product: that is expected, since your agent runs in your own code, not through Vericairn's worker. Give it a work order and an assignment:

```sh
vericairn work new --by <operator id> --key W-1 --title "Write a greeting" --intent "Try an agent framework." \
  --scope "A one-line greeting in docs/NOTES.md" --deliverable "docs/NOTES.md" --exit-question "Does docs/NOTES.md hold a greeting?"
vericairn work assign W-1 --contributor <agent id> --by <operator id> --brief brief.json
```

with `brief.json`:

```json
{"outcome": "docs/NOTES.md holds a one-line greeting.", "sources": [], "permittedChanges": ["path:docs/NOTES.md"],
 "prohibitedEffects": ["no publication"], "workspace": ["a scratch clone"], "limits": ["ten minutes"],
 "expectedOutputs": ["docs/NOTES.md"], "reviewCriteria": ["a greeting exists"], "recovery": "Read this brief."}
```

The deliverable sits under `docs/`, because the estate check allows only its own entries at the estate's root: a
`NOTES.md` there reads `ERROR layout.unexpected` in `estate check` and `status`.

`work assign` prints the assignment's id. The agent's device key is held on this machine, so its records are signed by its own key when your code runs `vericairn mcp serve --as <agent id>`.

## Worker admission

From 0.9.5, `worker run` checks what the run holds, reads and can send before workspace preparation, at
intent and before dispatch. Its refusal names the facts and their sources. Unknown facts count toward
the rule. Uncovered commit history counts as outside text. The custody guard also checks known device
stores on the worker, including keys for other estates, and refuses unattended person keys and unattended
keys of unknown ownership.

A worker launch starts with a clean checkout of its branch's committed head. Its configured setup command runs again after checkout. `goal step --check` previews the route, brief, exposure and the basis for the decision. Give that basis to `goal step` to catch a changed dependency before the step acts.

The worker requires reviews of exact repository instruction bytes. Confinement observations are diagnostic
for all shipped launchers in 0.9.5. An admitted agent device created with `devices create --purpose run`
binds local MCP calls to that run. Brief reach and triage require the binding.
[Refusal remedies and review procedure](holds-reads-sends.md)

## After your agent records its result

The operator reads the agent's result and inspects `docs/NOTES.md` against the
brief. Use the result id from the tool response or `vericairn work observe W-1`
and read its recorded hash with `vericairn records show <result id>`.

After a passing inspection, save this as `review.json`, replacing both placeholders
with the recorded values:

```json
{
  "independence": "operator",
  "outcome": "pass",
  "summary": "Read the exact result and checked that docs/NOTES.md contains the one-line greeting required by the brief.",
  "findings": [],
  "read": [{"type": "result", "id": "<result id>", "hash": "<result hash>"}]
}
```

```sh
vericairn work review <result id> --by <operator id> --expected <result hash> --body review.json
vericairn work observe W-1
```

The observation lists the review. The assignment still reads `awaiting review`
until acceptance, even after a passing review. Follow
[review and acceptance](operator-guide.md#6-review-and-acceptance) to accept
the result or return it for another attempt.

Your agent wrote its result through an MCP session the runtime did not launch, so the result is outside-derived.
Only a rendered cut clears that: a review rendered by the runtime and signed with verified presence by a Secure
Enclave key on the runtime's own Mac, or a review from a phone paired through Remote. Any other passing review is
not a cut, and an acceptance whose `basis` names it is refused with `acceptance.cut-basis`. On Linux and Windows
every review is of this kind: Linux key storage and Windows CNG cannot make a presence-signed rendered judgment.
On a Mac it is the same when the review was signed by a file-custody key (as with `--custody file --presence
false` on a scratch estate) or written through a serving daemon, which never renders a cut. To close the work, accept
it on your own judgment as operator with an empty basis. Save this as `accept.json`:

```json
{"statement": "I accept W-1 on my own inspection of the exact result.", "basis": [], "self": false}
```

```sh
vericairn records new acceptance --by <operator id> --subject result:<result id>:<result hash> --body accept.json
vericairn work observe W-1
```

An agent principal that accepts needs `accept-work`, or `self-accept-ordinary-work` for its own ordinary work; a
result toward a milestone work order is accepted only by the operator (W-1 is ordinary, the default of `work new`).
W-1 then reads accepted, but the result stays outside-derived: MCP reach still withholds it, any agent run that pins it
still reads, and any push, merge, post or release that carries it still stops for a person. Clearing the exposure
needs a rendered cut from a phone paired through Remote or from `vericairn --embedded` on the runtime's Mac;
[accepting an agent's outside-derived result](operator-guide.md#6-review-and-acceptance) gives both routes and
the Windows OpenSSH limit. On the runtime's own Mac, a review recorded with `vericairn --embedded`, signed by a
Secure Enclave key with verified presence while no unconfined reading run is open, is a rendered cut and can be the
acceptance's basis.
