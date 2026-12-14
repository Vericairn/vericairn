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
qualification on real phones, move to 0.9.7. Everything 0.9.4 brought remains, with Remote still a developer build
you make from source. Its [release notes](docs/releases/0.9.5/release-notes.md) and [documentation
set](docs/releases/0.9.5/README.md) describe what shipped and its limits.

## 0.9.6 — current published release

0.9.6 is a patch release of 0.9.5, built from the 0.9.5 release branch, and carries three fixes. A checked change or
an operator action past its deadline stops only at a safe point, waits for a slow presence prompt, which names the
device it waits on, and a push from a clone that has not fetched its target is refused before anything is pushed.
An estate check, a read or a signed record write reads each pinned commit once: on a copy of an estate with many records,
checks and reads finish well within their limits, and signed writes are expected to fit their deadlines, to be confirmed
on the first signed write. An estate's bootstrap, once refreshed for the patch, unpacks on Windows without `unzip`.
It adds nothing else; the work planned for 0.9.6 before this patch moves to 0.9.7.

## 0.9.7 — planned

An estate follows the GitHub conversations it subscribes to and answers only under recorded authority, and it
follows each report it files with another project through to the release that carries the fix. A release's
advisories are drafted from its Security section for you to publish, and every release's bill of materials is
checked against published advisories before acceptance and daily after. You can run Vericairn as an always-on
server for your estates, with every hosted estate keeping a replica you hold. Beside the server, Standard and Pro
carry a run from step to step by themselves, stopping only where a person holds the role, while Community keeps
one step per command.

Two parts of 0.9.5's plan move here: from Workbench or the phone, a saved prompt can be sent to a running agent in
one step, steering it without widening what it may do, and Remote is qualified on real phones against a redesigned
Remote and Workbench whose screen-reader behavior is specified screen by screen. A person can answer an ask and
start presence from Remote, and notifications can wake a phone without carrying estate content. Checked changes
cover every repository a product uses, with a guard for pushes made outside them, dependency changes in a result
are judged before acceptance, and the public MCP endpoint is hardened from 0.9.5's reviews. Vericairn installs with
one command through Homebrew, winget or a checked install script, with signed, notarized installers and a Workbench
application, and the server comes as a container image and Linux packages.

## 0.10.x — planned

The 0.10.x series begins by completing continuous operation: an operation's work keeps moving through its people
and agents at the times its steps declare, from an always-on server. A reserved act waits for a person unless a
bounded, recorded grant lets a named agent carry it, in the estate's way of working: people only, people and
agents, or agents only. Some acts are never delegated, such as changing who may act or making a legal commitment,
and always wait for a person. The creator domains follow, one release at a time: websites and web applications
with the software foundries and work kept outside git; music production and publishing; creator merchandise and
comics; then books, book series and world building. Each takes the work from drafting through templates and
review to a publishable package with its metadata; you publish on the platform, and Vericairn records the
publication. These domains ship within the Community distributable and move to separate packages at the next
milestone.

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
and organizations; there are no offers or prices yet. Every paid service Vericairn plans, such as hosting,
a relay for Remote, backups, managed workers or first-tier support by agents, is planned as the same
software you can run yourself at the edition that sells it. You will never be locked in:

1. Every paid service has a self-hosted path at the edition that sells it.
2. No access to your estate requires a Vericairn account; an account only pays for and manages hosted services.
3. An estate moves between Vericairn's hosting and your own in either direction without loss.
4. Paid rights are verified offline, without contacting Vericairn, and outlive its servers.
5. Ending a subscription ends only Vericairn's operation of a service, never self-hosting of covered releases or any Community right.

## Later milestone: paid editions — planned

Once offers are decided, Standard brings coordination of one person's work across machines and Pro the same
across a team, with sign-in through an organization's directory, and support by agents comes with both. Hosting
of an estate's runtime, by Vericairn or a provider you choose, is offered to every edition. Each is software you
can run yourself at the edition that sells it, under the five rules of the Editions section, and no Community
feature moves behind payment.

## Later milestone: specialist workflows — planned

Courses and video, crowdfunding, Unity projects and games follow, with the further foundries, adapters and
providers of the creator domains beyond their first versions. Vericairn's catalog plans more than 3,000 entries
across creative and technical work and 28 industries, listed in the [README](README.md#planned); each further
domain is placed on this roadmap when it is chosen.
