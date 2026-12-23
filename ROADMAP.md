# Vericairn roadmap

This page shows where Vericairn is headed, release by release. Everything after the current published
release is planned, not promised, and has no dates. Each release's notes and documentation set are the
record of what shipped.

## 0.9.5 — published

0.9.5 follows 0.9.4. It extends Remote and network MCP and checks what a worker can hold, read and send before
dispatch. On a paired phone, Remote reviews eligible goal and run interventions against the exact current subject:
a stop is reviewed first and requested only after the person approves it, and the worker's observed effect stays
apart from the request. Remote checks the runtime and its workers from its Nodes view, hands an exact task, draft
and reason to Workbench on the serving runtime, and opens permitted readable companions where it cannot render an
item. A paired connection tries the direct path and can use a self-run relay the operator configures, with the
client and runtime authenticating each other inside the relayed connection, and Remote and Workbench show which
path a connection used. Remote follows private notices for the selected account while it can reach the runtime's
event stream, with quiet hours, coalescing and content-free alerts, and supervised windows can raise persistent
reminders. Developer builds were exercised on an Android phone, which signed with its presence key, and on an
iPhone. Network MCP gains a separate, opt-in HTTPS listener for OAuth clients, whose initial authorization an
administrator approves, with read or contributor scope, and stdio and Streamable HTTP serve the stateless
`2026-07-28` protocol revision beside the session-based `2025-11-25` revision. `goal step --check` previews
dispatch, and admission checks the combination of private holds, outside reads and unattended sends, the custody of
people's keys, a committed checkout and an exact review of instruction files. A checked push, pull request opening
or merge can stop for the operator, who reviews the pinned effect, signs the exact rendered outcome with verified
presence and resumes or cancels the operation. `devices reach` lists a device's signatures and what the serving
runtime observed of its revocation. The framework-dependent command line can run on .NET 11, an upgrade's restore
point includes the on-disk live store, and Vericairn requires an absolute per-user state directory on every
platform. The self-contained archives are built with .NET SDK 10.0.405 and embed the 10.0.16 runtimes from the
December 8, 2026 .NET security release. Sending a saved prompt to a running agent in one step, and Remote's
qualification on real phones, move to 0.9.8. Everything 0.9.4 brought remains, with Remote still a developer build
you make from source. Its [release notes](docs/releases/0.9.5/release-notes.md) and [documentation
set](docs/releases/0.9.5/README.md) describe what shipped and its limits.

## 0.9.6 — current published release

0.9.6 is a patch release of 0.9.5, built from the 0.9.5 release branch, and carries three fixes. A checked change or
an operator action past its deadline stops only at a safe point, waits for a slow presence prompt, which names the
device it waits on, and a push from a clone that has not fetched its target is refused before anything is pushed.
An estate check, a read or a signed record write reads each pinned commit once: on a copy of an estate with many records,
checks and reads finish well within their limits, and signed writes are expected to fit their deadlines, to be confirmed
on the first signed write. An estate's bootstrap, once refreshed for the patch, unpacks on Windows without `unzip`.
It adds nothing else. On December 12, 2026, the work displaced by the patch moved to 0.9.7. On December 14, 2026,
later placements moved MCP-09, FIX-211 and FIX-200 to 0.9.8.

## 0.9.7 — planned

0.9.7 puts three things first, in this order: ways out of the stops 0.9.5 added for work that read outside text,
checks on the changes of every repository a product uses, and fixes to stepping a goal. One review of an
operator action covers its push, the pull request's opening and its merge, while a changed head or action still
needs a new review, and a result that read outside text can be accepted on the operator's own rendered reviews.
A stuck operator action can be canceled or abandoned with a recorded reason, keeping on record everything it
already did. A checked push made on its own, outside an operator action, is held: it shows its exact outgoing
commits, payload and destination, with its reason and the next step to take, and it can be canceled but not yet
approved. A held release is submitted and observed once the operator approves that exact release, rendered in
full, with verified presence. A release's notes list the work placed in it, not the work accepted in its time
window.

A product can declare every repository it uses, each with its own settings, and any setting looser than its
default is recorded with its reason and named wherever it lets a change through. A guard gives a plain push from
a guarded clone the same checks a checked push makes, or stops it. A repository cannot be recorded as public, or
take a checked or guarded push while it is public on its host, without a passing scan of its whole history, a
push that changes a CI workflow is checked against the workflow policy before it can trigger CI, and an audit
asks the operator about the commits it finds on a target branch without a checked merge. The checked-changes
guides cover each of these.

Stepping a goal says what it waits on: `goal next` lists the placed work a step still needs, a release commit
counts as done only once CI has passed on that exact commit, and a step whose input changed can be reassigned
while a review of its earlier result is assigned. Goal and status reads on an estate with many records answer
within their limits while a build runs. The operator's lists say what is ready and what is held and why, with
the exact command that works, publication requests close in one act, with one presence check for up to 16 of
them, and a refused act prints every finding. A flow's review step can go to any reviewer the roster names,
agents included, and a standing agent's proposal shows each grant or operator request it needs. A release's
candidate and publication evidence are bound to the destination chosen, progress feeds dashboards with filtered
sections, tables, metrics and a file or webhook target, and Workbench on macOS keeps the record box in view,
closes tabs, and shows which flow revision ran and what settled each step.

0.9.7 also settles designs that later releases build on: every flow and run as a navigable graph that can be
stepped through and debugged, typed hand-off data with viewers and editors a domain pack defines, one definition of
each role, the screen-reader behavior of the new Remote and Workbench screen by screen, closed history sealed so
checks stay fast without deleting anything, missing files stored, recovered or disclosed as lost, redaction that no
recovery, backup or sync recreates, and checkpoints that pause, capture, branch and resume an estate.

## 0.9.8 — planned

0.9.8 brings conversation intake, outbound reports and advisories, and an always-on server to run them from. An
estate follows the GitHub conversations it subscribes to through its own GitHub App, triages each one, with
read-only access for an agent that triages, and answers only under recorded authority, keeping outside text no
longer than decided. It follows each report it files with another project through to the release that carries the
fix, warning while that fix waits to be verified, and a private report stays private until its advisory is
published. A release's advisories are drafted from its Security section for you to publish, and every release's
bill of materials is checked against published advisories before acceptance and daily after.

You can run Vericairn as an always-on server for your estates: one machine serves each estate on its own pinned
release, installed as a service under a dedicated account that holds no person's key, while every person still
signs on their own device. Your command line and Workbench reach an estate on a server as they reach one on your
own machine, over the local network or the relay. Every hosted estate keeps a replica you hold, scheduled backups
come with a restore drill that never restores authority, and an owner can carry an estate's history away from a
host and verify the handoff. The server comes as a container image and Linux packages.

Work placed in a later release waits for its line's release commit: every local push and the merge queue hold it,
a release's protected branch keeps its candidate while main moves on, and an interrupted landing is reconciled to
its exact range. An approved held push is sent only behind a fence that voids the approval if its target moved
after the review, to a local repository and, where the provider can enforce that fence, to a hosted one, and one
approval can cover an eligible batch of record changes from push to merge. The push guard's early refusals name
what they refused and what to do next, and its guide states exactly what its check of Git's push event covers.
Dependency changes in a result are judged before acceptance, an author can check a record against the current
estate before anyone is asked to sign it, and the public MCP endpoint is hardened from 0.9.5's reviews.

Work that was planned for 0.9.7 moved here on December 18, 2026. An estate stays fast as its records grow: a
write judges the current and the proposed estate once each and walks no repository, a long-lived runtime keeps
its judgment until something it read changes, checkpoint inventories and release evidence stay bounded as
history grows, writes that touch different records publish side by side, and everything that grows with an
estate declares its size limits, with a warning in the estate check before an object nears its cap. Every file a
record pins is stored and verified before the record is signed, and a second copy can be checked in isolation. A
checked merge reads the merge queue's run of the commit that lands. Where `goal next` says a person is asked, a
recorded ask exists, and `goal step` either acts or says why not. A release can be written to a local folder
with no network. Remote and every other surface show a held push with only the commands the runtime would
accept.

Two parts of 0.9.5's plan move here: from Workbench or the phone, a saved prompt can be sent to a running agent in
one step, steering it without widening what it may do, and Remote is qualified on real phones. Remote and Workbench
are redesigned around one selection flow and screen-reader model, with the screen-reader behavior 0.9.7 specifies
built screen by screen, notifications can wake a phone without carrying estate content, and a reserved act waiting
on someone who is away shows when they return. Vericairn installs with one command through Homebrew, winget or a
checked install script, with signed, notarized installers and a Workbench application. Packaged plugins and
connectors let people reach their estate from the coding agents and chat assistants they already use, never with
more scope than the operator approved, and Vericairn is listed where developers look for MCP servers and
coding-agent tools.

0.9.8 also designs what comes next: selectable processes inside process profiles, so an estate chooses by name how
its work is reviewed, pushed, merged and branched, within rules no option can weaken; an agent's conversation seen
and steered from every surface; every capability on every surface, a browser included; proposed work orders that
someone authorized adopts or declines; operator-signed exceptions to a push's secret scan; an estate creation
wizard and example estates that run continuously; estate-hosted views and editors; lessons kept as records and
shown at the moment of action; and the server's user journeys, end to end.

## 0.10.x — planned

The 0.10.x series begins by completing continuous operation: an operation's work keeps moving through its people
and agents at the times its steps declare, from an always-on server. Standard and Pro carry a run from step to step
by themselves, stopping only where a person holds the role, a reserved act has no grant or attention is needed,
while Community keeps one step per command. A reserved act waits for a person unless a bounded, recorded grant lets
a named agent carry it, in the estate's way of working: people only, people and agents, or agents only. Some acts
are never delegated, such as changing who may act or making a legal commitment, and always wait for a person.
Reports to other projects and advisories each run on one flow, from draft to a verified upgrade or an observed
publication, and a person can answer an ask and start presence from Remote. The creator domains follow, one release
at a time: websites and web applications with the software foundries and work kept outside git; music production
and publishing; creator merchandise and comics; then books, book series and world building. Each takes the work
from drafting through templates and review to a publishable package with its metadata; you publish on the
platform, and Vericairn records the publication. These domains ship within the Community distributable and move
to separate packages at the next milestone.

## Later milestone: packages, the registry, Knowledge and websites — planned

Extensions install, update and remove as packages, with a registry carrying their trust, and the creator domains
move from the Community distributable into packages. Knowledge holds an estate's articles, terminology and guides,
and Vericairn's websites, including this roadmap, the catalog and the documentation, are generated from the same
records.

## Later milestone: teams and organizations — planned

An organization runs Vericairn for its members on a shared server it operates: many estates, each in its own
account and process, with administration, quotas, monitoring, archiving and upgrades without downtime. Teams work
in the practices they choose, such as Kanban, Scrum or Stage-Gate, on the same records. All of it is Community.

## Editions — planned direction

Community stays free and open source, and no Community feature will move behind payment. Standard is
planned to license the coordinated production features for one person and Pro the same features for teams
and organizations; there are no offers or prices yet. Everything a paid edition includes, such as a relay
for Remote, backups or first-tier support by agents, is planned as software you can run yourself at the
edition that sells it. You will never be locked in:

1. Everything an edition sells is software you can run yourself.
2. No access to your estate requires a Vericairn account; an account only buys and manages paid rights.
3. An estate moves between your own machines and a hosting provider you choose in either direction without loss.
4. Paid rights are verified offline, without contacting Vericairn, and outlive its servers.
5. Ending a subscription never ends self-hosting of covered releases or any Community right.

## Later milestone: paid editions — planned

Once offers are decided, Standard brings coordination of one person's work across machines and Pro the same
across a team, with sign-in through an organization's directory, and support by agents comes with both. At every
edition, you can run an estate's runtime on your own machines or with a hosting provider you choose. Each is
software you can run yourself at the edition that sells it, under the five rules of the Editions section, and no Community
feature moves behind payment.

## Later milestone: specialist workflows — planned

Courses and video, crowdfunding, Unity projects and games follow, with the further foundries, adapters and
providers of the creator domains beyond their first versions. Vericairn's catalog plans more than 3,000 entries
across creative and technical work and 28 industries, listed in the [README](README.md#planned); each further
domain is placed on this roadmap when it is chosen.
