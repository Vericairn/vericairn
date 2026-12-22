# Release documentation sets

The current published release is **0.9.6**, published on December 13, 2026 at 13:49:08 UTC,
with tag `v0.9.6` at `a7320092a764e50f18d5da741cd27824983204ab`, a patch built from the `release/0.9.5` branch.
It follows 0.9.5, published on December 11, 2026 at 14:16:39 UTC with tag `v0.9.5` at
`b86e18b82d3ef0945f188fefdd9bafddf9c042d7`. 0.9.6 was published after the Reviewer's independent review of its
corrected candidate passed and the operator's acceptance was recorded: the review passed with four warnings and two
informational findings, none blocking the release, and the acceptance followed. 0.9.6's
[release notes](0.9.6/release-notes.md) have no Security section, and neither do 0.9.5's
[release notes](0.9.5/release-notes.md). 0.9.4's [Security section](0.9.4/release-notes.md#security)
discloses FIX-147's, FIX-160's and FIX-161's corrections to how git runs on a repository Vericairn did not
create, to what the secret scan of a checked push takes from the clone and to how Vericairn finds a program
before it starts it, 0.9.3's [Security section](0.9.3/release-notes.md#security) FIX-132's correction to how public keys in forms Vericairn does not make, and local-network client
certificates dated at the edge of the calendar, are read, 0.9.2's [Security section](0.9.2/release-notes.md#security)
FIX-102's, FIX-110's, FIX-111's, FIX-104's, FIX-105's, FIX-106's and FIX-115's corrections to how
admissions and an estate's root of trust are read, to which records give roles and scopes, to policy
authority after an operator role is removed, to per-user state on Linux, to the matching of held keys and
blocked terms, to estate reloads by requests that had not authenticated and to the .NET runtime every 0.9.1
distributable embeds, 0.9.1's [Security section](0.9.1/release-notes.md#security) FIX-91's and FIX-88's
corrections to the .NET runtime every 0.9.0 distributable embeds and to the
temporary directory a worker run gives Vericairn's MCP server, 0.9.0's
[Security section](0.9.0/release-notes.md#security) FIX-74's, FIX-79's and FIX-84's corrections to a worker
run's temporary directory, to charter revisions under required signatures and to which document revisions
clear, 0.8.4's [Security section](0.8.4/release-notes.md#security) FIX-67's correction to how a checked push
reads a clone's objects, 0.8.3's [Security section](0.8.3/release-notes.md#security) FIX-60's correction to
how a checked push runs git, and 0.8.2's [Security section](0.8.2/release-notes.md#security) the corrections
from 0.8.0's security review. The frozen 0.9.2 set states FIX-102's remedy for an estate with several
self-admissions of the root operator's device without the removal of the extra one, which the maintained
guides and 0.9.3's set add (decision `01M78HY4YZWESCWM83GSXJCMDN`).
0.7.2's [Security section](0.7.2/release-notes.md#security)
discloses the export-restore integrity defect in releases 0.1.0 through 0.7.1 and its correction in 0.7.2.

## Readiness disclosures

Read these before relying on the current published release, 0.9.6, a patch of 0.9.5. The disclosures here
cover 0.9.6 and earlier. The [limitations and platforms](../limitations-and-platforms.md) guide gives the
maintained limits.

- **Security.** 0.9.6's and 0.9.5's release notes have no Security section, and no advisory is published for either.
  0.9.4's release notes open with a [Security](0.9.4/release-notes.md#security) section:
  three corrections. FIX-147: in every published release from 0.2.0 through 0.9.3, Vericairn ran git on a
  repository it did not create with that repository's own configuration in force, so a program the configuration
  names, such as an fsmonitor hook, a filter driver, a signature program or a partial clone's fetch command,
  started as the user running Vericairn whenever it read such a repository, through the commands and runtime
  reads the Security section lists; a repository received as a folder carries its configuration, while a
  `git clone` does not copy it. From 0.9.4 every git process on a repository Vericairn inspects or adopts, on a
  registered clone or on a checked push's clone runs without the system configuration, with an empty global
  configuration and a hooks path of its own and with those commands overridden, and fetches no missing object;
  these reads no longer apply your own system git configuration, nor, with git 2.32 or later, your global one.
  FIX-160: from 0.8.0 through 0.9.3, the secret scan of a checked push applied a `.gitleaksignore` it found in the
  clone, so whoever could add a file to the clone could let a push carrying a secret pass; from 0.9.4 the scan
  runs in an empty folder of its own and applies only the rules and the empty ignore file it writes. FIX-161: from
  0.1.0 through 0.9.3, a program Vericairn started by name, such as git, gitleaks, gh or dotnet, could be taken
  from the directory Vericairn ran in or from an empty or relative `PATH` entry; from 0.9.4 every program is
  chosen as one absolute path before it starts, a bare name only from the absolute directories of `PATH`, and a
  `check run` command named by a relative path is refused. Upgrade before inspecting, adopting, registering or
  pushing from a repository received as a folder or one whose configuration others can change, and upgrade every
  machine that makes checked pushes or runs Vericairn in an estate root or a clone others can add files to; until
  then take the interim steps the Security section gives, and check what an earlier release read or pushed as it
  describes. Each has a published advisory: FIX-147
  ([GHSA-4fhm-q93f-486j](https://github.com/Vericairn/vericairn/security/advisories/GHSA-4fhm-q93f-486j)),
  FIX-160 ([GHSA-xj33-r655-4385](https://github.com/Vericairn/vericairn/security/advisories/GHSA-xj33-r655-4385))
  and FIX-161 ([GHSA-w6cw-x3cg-gwpg](https://github.com/Vericairn/vericairn/security/advisories/GHSA-w6cw-x3cg-gwpg)),
  which also states FIX-161's reach on each platform. Restart running workers after upgrading; the upgrade's runtime step replaces a daemon of an
  older release. 0.9.3's
  [Security](0.9.3/release-notes.md#security) section: one correction, FIX-132. Before 0.9.3, a record file carrying a public key in a form Vericairn does not make,
  signed or not, such as a key with its curve parameters written out in full, on another named curve or with a
  point off the curve, could make the platform's or the framework's own key reader raise an error Vericairn did
  not handle, so `vericairn estate check`, `vericairn status` and the runtime operations behind them failed
  until the file was removed; a local-network client certificate dated at the edge of the calendar made the
  runtime's authentication fail with an error instead of its usual refusal, which told a client whether the
  device it named existed. No record, signature or authority was accepted because of either. From 0.9.3 a key is
  usable only as a named P-256 key with an uncompressed point, checked before any platform reads it; any other
  is reported with its record's findings (`device.public-key`, or `body.length`) and verifies nothing, and every
  client certificate the device's key did not issue gets the same refusal whatever its dates. Upgrade every
  machine that reads an estate others can add files to, and until then remove such a file to restore the
  checks; the advisory follows the publication. Restart any running worker and daemon after upgrading. 0.9.2's
  [Security](0.9.2/release-notes.md#security) section: seven corrections. FIX-102 counts an admission or revocation only when the device that signed it was
  admitted, at that time, through admissions that count from the estate's first authority, its signature
  verifies and its author may admit, and reads the root operator only from the charter the manifest names and
  the first authority only from the admission the manifest names (`firstAuthority`) or the only one. FIX-110
  gives no role or scope through a principal or authority record whose author lacked the authority it needs,
  and FIX-111 ends a removed operator's policy authority. FIX-104 makes the Vericairn home, the live store and
  the other per-user state owner-only on Linux. FIX-105 folds text with Vericairn's own Unicode NFKC and case
  folding, so compatibility forms no longer hide a held key or a blocked term. FIX-106 stops requests that
  had not authenticated from reloading the estate. FIX-115 builds every distributable on .NET SDK 10.0.404
  with runtime, ASP.NET Core and apphost 10.0.15, replacing the 10.0.14 that 0.9.1 embeds. Upgrade every clone
  that reads or writes an estate to 0.9.2 or later, since earlier releases refuse a manifest that names its first
  authority; run `vericairn estate upgrade`, then `vericairn estate check`, review any new admission,
  signature or first-authority finding as the Security section describes, and adopt history checkpoints. An
  estate whose manifest names no first authority while it holds more than one self-admission of the root
  operator's device is refused by the upgrade until you name your first device's self-admission in the
  manifest's `firstAuthority`, from 0.9.3 with `vericairn estate first-authority`, and remove the other
  self-admission, which otherwise still reads `signature.self-admission`; the frozen 0.9.2 set omits the
  removal, which 0.9.3's set states. On Linux, run any command against each estate, such as `vericairn status`,
  to narrow existing state. 0.9.1's
  [Security](0.9.1/release-notes.md#security) section: two corrections. FIX-91 corrects the command line and Workbench archives of 0.9.0 and earlier: 0.9.0's
  embed .NET and ASP.NET Core runtime 10.0.11, which Microsoft's advisories published since then affect, and
  0.9.1's are built on .NET SDK 10.0.403 and embed runtime, ASP.NET Core and apphost 10.0.14, with the
  embedded packs listed in the bill of materials. The framework-dependent `dotnet-vc` tool uses the .NET
  runtime installed with the SDK, which its user keeps current. FIX-88 corrects a 0.9.0 worker run, which could give Vericairn's MCP
  server the run's own temporary directory when the worker's environment named none: from 0.9.1 the server's
  temporary variables are always set, from the worker's environment or else the worker's resolved temporary
  directory, never to the run's own temporary directory or a path inside it. A harness qualification recorded on Linux without a temporary directory in the
  worker's environment must be redone. 0.9.0's [Security](0.9.0/release-notes.md#security) section:
  three corrections for 0.8.4 and earlier, each with a published advisory. FIX-74
  ([GHSA-rvpw-g4hh-4h9r](https://github.com/Vericairn/vericairn/security/advisories/GHSA-rvpw-g4hh-4h9r))
  gives each worker run its own owner-only temporary directory, and a Codex run's sandbox no longer admits the
  user's shared temporary directory or `/tmp`. FIX-79
  ([GHSA-qhww-fvfp-m326](https://github.com/Vericairn/vericairn/security/advisories/GHSA-qhww-fvfp-m326))
  counts a charter revision under required signatures only with the root operator's authentic signature from
  an admitted device. FIX-84
  ([GHSA-r3wc-9fxm-qr4r](https://github.com/Vericairn/vericairn/security/advisories/GHSA-r3wc-9fxm-qr4r))
  lets a document revision clear only when its author meets the declaration's `clearedBy`, never for
  `independent`, and the declared checks pass. If an estate upgraded from 0.8.4 or earlier requires
  signatures, run `vericairn estate check` after upgrading: a `signature.charter` error
  names a charter revision that never counted. If a document declared `clearedBy: independent` was cleared only
  by its author's own revision, review it again. 0.8.4's [Security](0.8.4/release-notes.md#security) section:
  FIX-67 corrects a checked push in 0.8.0 through 0.8.3, whose fast-forward check could trust a clone's
  derived object caches (a commit-graph, pack bitmaps, a multi-pack-index), so a crafted cache in a clone
  another person or an agent could write might let a push that rewrites history pass as one that only adds
  commits. If you used `changes push` from such a clone before 0.8.4, compare each pushed branch on the
  remote with the head Vericairn recorded. 0.8.3's [Security](0.8.3/release-notes.md#security) section:
  FIX-60 corrects how `changes push` ran git in 0.8.0 through 0.8.2, with the clone's own and the user's
  configuration and any protocol, and says what to check in a clone used with it before 0.8.3; the user's system and global git
  configuration, and files they include, applied before 0.8.3 too, so check them as well. 0.8.2's
  [Security](0.8.2/release-notes.md#security) section: FIX-34 through FIX-38 harden the worker's command audit and settlement, the release gate, checked pushes
  and merges, and the upgrade, and CI-03 builds releases with only the tokens each step needs. 0.7.2's
  [Security](0.7.2/release-notes.md#security) section discloses F-01, which affected export restoration in
  every published release from 0.1.0 through 0.7.1. Upgrade to 0.7.2 or later before restoring an export.
  The fix binds restored bytes to the verified inventory; it does not authenticate the export's producer.
- **Candidate and review.** 0.9.6's candidate, at `a732009`, was built from the release line `release/0.9.5`. Its
  submission, made with the command line built from 0.9.6's own release commit, passed its gate, but its dispatch
  stopped at 0.9.5's exposure check, so the operator dispatched the release workflow outside the checked flow by a
  recorded decision, and the candidate was recorded by hand from that build's draft, since `release observe` refuses
  an exposure-stopped submission. Because it was recorded by hand, the policy and duty re-check that observation
  makes at a candidate's admission was not run for it; the built commit is the submitted one. The Reviewer's first
  independent review failed on one limitation, which said the candidate was recorded by observing the submission; the
  corrected candidate, written under the operator's decision, passed the Reviewer's re-review with four warnings and
  two informational findings, none blocking the release, and the operator's acceptance followed. Its assets are
  exactly the reviewed candidate's: the 37 files it names by hash are the files the release's `SHA256SUMS` lists.
- **Known issues.** None blocks the release. The Reviewer's four warnings concern the estate's own publication steps
  under 0.9.5's release flow after the candidate was recorded by hand, not the shipped build; the operator's
  acceptance records them as handled in this release's publication or carried into 0.9.7. The release record's
  168 limitations are fuller than the frozen [limitations guide](0.9.6/limitations-and-platforms.md); the record
  is the authority. Among them,
  from the patch's own fixes: a push refused with "Fetch first" names the target branch to fetch but not the exact
  `git` command, which 0.9.7 gives; in a long-lived process such as Workbench or the MCP server, an operation
  abandoned before its first record write can still sign a draft, raising a presence prompt nobody waits for, and
  write the operator checkpoint outside the write lock, so decline such a prompt; an operation that keeps
  reporting progress but never commits is bounded neither by the stall limit nor by the two-hour ceiling; that a
  presence-signed write now leaves the person at least four of its six minutes was not measured; and an existing
  estate unpacks a release on Windows without `unzip` only after it
  upgrades to 0.9.6 and refreshes its committed `bootstrap` with `vericairn estate bootstrap --force`. The
  `Expand-Archive` branch is tested only with a stand-in. At publication on December 13, 2026, a Windows cold start
  with the refreshed launchers had yet to be demonstrated. Later that day, estate runs `49118388626` and
  `49119043054` passed the Windows cold start and the three-platform comparison with the refreshed 0.9.6 launchers. As in
  0.9.5, an explicit relative `VERICAIRN_HOME` is still resolved against the directory a command runs in, so a
  command run from an estate root can create the Vericairn home, with a new device's private key, inside the
  checkout, where git does not ignore it; set `VERICAIRN_HOME` only to an absolute directory outside every
  repository and estate. FIX-211, placed in 0.9.8, refuses a relative home before anything is written; where the
  frozen release notes say the case is followed up in 0.9.6, the patch does not carry FIX-211. The frozen notes
  also say three times that MCP-09 is in 0.9.6, where it is placed in 0.9.8. Remote is unchanged from 0.9.5, and
  its Android TalkBack focus defect on Attention cards remains. The frozen 0.9.6 set keeps its bytes; its
  limitations guide corrects the two passages of 0.9.5's that said an iPhone presence key enforces presence and that
  an iPhone paired through Remote can sign a rendered cut. 0.9.4's restore point without `live.db` for a
  repository-synced estate upgraded with no daemon running
  ([issue 440](https://github.com/Vericairn/vericairn/issues/440)) is corrected from 0.9.5: an upgrade's restore
  point includes the on-disk live store, whichever runtime applies it.
- **Interfaces.** [API compatibility](../api-compatibility-0.9.6.md) lists 0.9.6's interface changes. No operation,
  route, record type or interface member is added or removed: `IEstateApi` keeps 0.9.5's 179 synchronous
  operations, each with its cancellable counterpart, and the OpenAPI document its 184 operations. FIX-204 adds the
  optional `device` and `deviceName` to `PresenceNotice`, set on a prompt, and the `ClientOperation.StallLimit` and
  `ClientOperation.WriteCeiling` properties, and a change stopped at its deadline answers with the new problem code
  `operation.deadline`. The record format stays 3. [API compatibility for 0.9.5](../api-compatibility-0.9.5.md)
  lists the changes 0.9.5 made, among them the `run-stop-request` record type and optional fields for holds, reads
  and sends, so upgrade every reader of an estate before sharing records that use them.
- **Record format 3.** Upgrading an estate to record format 3 is forward-only, and a format-2-only binary
  refuses the upgraded estate, so every writer and clone moves to 0.8.0 or later together. The upgrade
  declares no policy or duty; the operator adopts them explicitly, as the
  [adoption guide](../policy-adoption.md) describes.
- **Sources and guides.** Ordinary builds from main carry the `0.9.7-dev` version. For published 0.9.6 behavior,
  use the [frozen 0.9.6 set](0.9.6/README.md). The maintained guides also describe changes on main.
  Earlier release sets keep their original bytes.
- **Release checks.** Release checks reach only GitHub, ignore system proxies, are disabled with
  `vericairn updates configure --enabled false` and retain cached information when disabled. From 0.9.0 a
  check holds a command for at most its own two-second deadline and fails soft (FIX-73).
- **Signals and attention.** Command observations remain signals, not an enforcement boundary. Required
  attention cannot infer closure from prose or missing evidence; its [rules](../required-attention.md) keep
  undecidable items visible as unknown.
- **Platforms and downloads.** For 0.9.6, the command line is qualified on `linux-x64`, `osx-arm64` and
  `win-x64`, where the release's tests ran. The `linux-arm64`, `osx-x64` and `win-arm64` archives are
  provided but unqualified. Workbench is not qualified on any platform. The archives are unsigned developer
  builds, without code signing or notarization; verify downloads as the [install guide](0.9.6/install.md)
  describes. 0.9.6 attaches 37 files and `SHA256SUMS`, every file `SHA256SUMS` names, among them the
  self-contained `vericairn-relay-0.9.6-<platform>` archive of the self-run relay for each of the six platforms.
  Check the files you download with `--ignore-missing`, as the guide does. Remote, the phone companion, is a
  developer build, unchanged from 0.9.5: the release carries no iOS or Android client and it is not distributed
  through the App Store or Google Play. Developer builds of 0.9.5 were exercised on an Android phone and an iPhone,
  as 0.9.5's [release notes](0.9.5/release-notes.md#remote-and-workbench) describe; Remote's qualification on real
  phones is planned for 0.9.8. [Remote](0.9.6/remote.md) describes building it from source.
- **NuGet.** All eight command-line and library packages are available at 0.9.6 on nuget.org, pushed by the
  release event's Trusted Publishing run
  ([run 49117561845](https://github.com/Vericairn/vericairn/actions/runs/49117561845)) with the symbol packages
  of the seven that carry assemblies; `Vericairn`, which brings the SDK's packages, carries none. The release
  event's `mcp-registry` run ([run 49117561849](https://github.com/Vericairn/vericairn/actions/runs/49117561849))
  listed `io.github.Vericairn/vericairn` at 0.9.6 in the official MCP Registry, as 0.9.2's
  run first listed it (FIX-101). From 0.9.4 (CI-08) each of the two runs publishes only after its approval in
  the repository's protected `release` environment, as both 0.9.6 runs were. The `dotnet-vc`
  tool is framework-dependent; the self-contained archives continue to ship `vericairn` for machines without
  the SDK, and the macOS archives also carry the Secure Enclave helper. The NuGet tool does not bundle that
  helper or Workbench. The worker's agent-side MCP command still resolves `vericairn`; keep the archive
  executable on PATH for worker runs. A NuGet-only worker installation is not qualified by the package
  installation checks. `Vericairn` brings `Vericairn.Sdk`, `Vericairn.Protocol` and `Vericairn.Records`,
  preserving their namespaces and assemblies; `Vericairn.Runtime`, `Vericairn.Daemon` and `Vericairn.Mcp`
  are also available, and the SDK front door does not embed a runtime or daemon. The packages contain
  Community code only. Commands written as `vericairn ...` in the archive documentation take the same
  arguments as `dotnet vc ...`.
- **Worker setup.** The native worker baselines are codex-cli `0.159.0-alpha.12.1`, from 0.9.0 also
  `0.163.0-alpha.10.2`, the build the desktop app bundles, and `0.163.0` (FIX-81), and Claude Code `2.1.296`;
  another exact version needs a person's authorized RUN-03 qualification. A desktop app update that moves its
  bundled Codex to another version stops Codex workers that run it; the
  [software guide](../software.md#desktop-app-updates-and-a-pinned-codex-fix-81) gives the pinned-install
  route. From 0.9.1 (FIX-86), `vericairn worker run --prepare-only` prepares and registers a run's workspace
  before the agent starts, and a workspace setup command configured on the worker's machine, for a launcher or
  a repository, runs in the workspace before a run's intent, as the person, outside the sandbox, without
  `VERICAIRN_` variables, and can refuse the run; from 0.9.2 (FIX-96) it runs with the harness's filtered
  environment and only the variables `--setup-variable` names. The [software guide](../software.md) describes
  both.
  Generic worker dispatch is refused. Before a native run, configure that machine's worker with
  `vericairn worker configure --launcher codex --model <model> --effort <effort>` (or
  `--launcher claude-code`); omit model and effort to show it. Repeated `--allow-model` and `--allow-effort`
  options narrow the permitted choices and never widen the qualified harness inventory. FIX-18 adds Codex's
  `max` effort in 0.7.2; the harness validates model/effort support at launch, and an observed refusal is
  recorded as a failed run. Configuration is per machine and is never recorded in the estate. Its Vericairn
  home must be outside every Git repository and estate; if your home directory is a repository, set
  `VERICAIRN_HOME` elsewhere for the CLI and daemon before starting them. If your home holds `.claude` or
  `.codex` settings, move workspaces outside it with
  `vericairn worker configure --workspaces <absolute-directory>`; `vericairn worker configure` shows the
  root. The root applies to every launcher, must be outside repositories, estates and configured ancestors,
  and is reread by the CLI and daemon for each run. New roots are owner-only. The harness configuration scan
  remains strict. Codex also refuses the user's own `~/.agents` customization, independently of workspace
  placement or `CODEX_HOME`; use a worker account without that discovery root. An empty ordinary directory or
  one containing only recognized instruction files is allowed by the native scan; skills, other entries and
  uninspected links are refused. Harness qualification is machine-local too: paired local-network devices
  are refused. The [software guide](../software.md#explicit-execution-and-environment-admission-run-01-070)
  describes the setup and admission checks.
- **Live qualification.** The seventh live Codex run committed the permitted file in its independent
  workspace on macOS; settlement audited the commit and fetched its branch into the registered clone. Only
  the workspace's own `.git` is added to Codex's writable roots. This live qualification covers the reported
  macOS path, not other harness versions, accounts, platforms, provider billing or acceptance of the work.
  FIX-81's live run, on macOS with codex-cli `0.163.0-alpha.10.2`, was admitted as a shipped baseline,
  committed exactly the permitted change in its own workspace repository and settled observed-success; it
  covers that exact build on macOS, and `0.163.0` was not run live. 0.9.0's other worker changes, each run's
  own temporary directory (FIX-74) and settlement after an unrecorded settlement or a dead supervising process
  (FIX-76, FIX-82), establish no further live qualification, and neither do 0.9.1's, FIX-86's workspace
  preparation and setup commands and FIX-88's temporary directory for the MCP server, or 0.9.2's, among them
  FIX-96's filtered setup environment, or 0.9.4's, among them what a run can reach (CODE-82), public retrieval
  for research runs (RUN-04) and starting every program by its absolute path (FIX-161).
  0.8.2's worker changes, FIX-32 through FIX-35, have live runs on macOS from the estate's 0.8.3 worker runs.
  The [software guide](../software.md#native-inventory-qualification-run-02-and-run-03) retains all seven
  observations and FIX-81's run.
- **Limits.** Worker spending limits are soft, and unknown usage is charged at the reserved cap. The
  launchers are tested with stand-in processes; live coding-agent sessions and sign-in are not qualified by
  those tests. Process containment and the workspace audit have platform limits, detailed in the
  [software guide](../software.md#launch-accounting-and-containment). The local
  [efficiency adapter](../efficiency-adapter.md) is built and disabled by default: it runs only after the
  operator's machine configuration admits it for named launchers and a run selects it, and 0.9.0's release
  security review covers it. Standing agents and timed steps are carried one `goal step` at a time, by hand or
  by the owner's script; the 0.10.x series plans for Standard and Pro to carry a run from step to step by
  themselves, while Community keeps one step per command. Context tokens remain unknown without a qualified
  local tokenizer. Remote is a developer build, as above. Community build guides and the proposed catalog
  repository are prepared locally only; publishing them and opening implementation requests remain the operator's separate decisions
  ([community build guides](../community-build-guides.md)). A disclosure hold is enforced only by Vericairn's
  checked push to a repository recorded as public, and the support bundle redacts by the shapes the estate
  check knows, so review a bundle before sharing it. Spending, containment and these limits remain as the
  [limitations guide](../limitations-and-platforms.md) describes.

## Documentation sets

The [0.9.6 set](0.9.6/README.md) documents the current published release, a patch built from the `release/0.9.5` branch and published on December 13, 2026 at tag `v0.9.6`, commit `a7320092a764e50f18d5da741cd27824983204ab` (estate release record `01M9QTMJEWRBRVMEGWHQPEBRSP`), after published 0.9.5. It follows published 0.9.5 and carries checked changes and operator actions that wait while they progress and stop only at safe points, with presence prompts that name their device and a push refused until a stale clone fetches its target (FIX-204); one read of each pinned commit per operation (FIX-212); and a Windows bootstrap that unpacks a release without `unzip` (FIX-213); everything else is as in 0.9.5. Its release notes have no Security section, and they also list eleven items that shipped in 0.9.5 but were accepted after 0.9.5's notes were written. An estate at format 3 upgrades to it without a format step; after upgrading, refresh the estate's committed `bootstrap` with `vericairn estate bootstrap --force` from the 0.9.6 command line. The self-contained archives are still built with .NET SDK 10.0.405 and embed the .NET and ASP.NET Core 10.0.16 runtimes. The source version is `0.9.6-dev`. Its references retain build commit `531c72b7fb2ef1d87b478d4388ce59a79a43531b`, with 234 commands, 184 API operations, 49 record types and 67 required documents, `api-compatibility-0.9.6.md` among them. Its notes render the estate's records after `2026-12-08T03:26:06Z` through `2026-12-12T22:33:16Z`. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its release notes say that MCP-09 is in 0.9.6 and that the relative `VERICAIRN_HOME` case is followed up in 0.9.6, where both are placed in 0.9.8; the [readiness disclosures](#readiness-disclosures) note the corrections. See [API compatibility in 0.9.6](../api-compatibility-0.9.6.md) for the interface additions.

The [0.9.5 set](0.9.5/README.md) documents an earlier published release, published on December 11, 2026 at tag `v0.9.5`, commit `b86e18b82d3ef0945f188fefdd9bafddf9c042d7`, after published 0.9.4. It follows published 0.9.4 and carries Remote's reviewed interventions, Nodes view and desktop handoffs (REMOTE-04), private notices and persistent reminders for supervised windows (REMOTE-05 and WATCH-04), readable companions on Remote (READ-05), paired relay access and the relay's MCP gateway (REMOTE-06, REMOTE-07 and REMOTE-10), verified Android presence (REMOTE-12 and FIX-183) and Remote's accessibility and return to the originating row (REMOTE-16 and FIX-194); network MCP's opt-in OAuth listener and the stateless `2026-07-28` revision (MCP-04, MCP-06, FIX-197 and FIX-198); run admission's checks of private holds, outside reads and unattended sends, person-key custody, a committed checkout and exact instruction-file reviews, with the run's admitted brief served through bound MCP and unconfined runs reconciled by a person (CODE-85, CODE-86, CODE-88, RUN-06, RUN-07, RUN-08 and DOCS-43); the operator's exact review of a checked push, pull request opening or merge that stops, and rendered cuts on individual record revisions (GOAL-15); a device's signatures and revocation reach, an acknowledged deletion no checkpoint witnessed, and write refusals reported before signing (ID-17, ID-19, FIX-151 and FIX-158); upgrade, restore, Secure Enclave and runtime-installation corrections (FIX-169, FIX-174, FIX-175, FIX-177, FIX-178, FIX-180, FIX-181, FIX-188 and FIX-189) and an absolute per-user state directory on every platform (FIX-206); the tally and starter walkthroughs and candidate smoke checks on pinned example estates (DOCS-49, DOCS-51 and CI-13); and the other accepted work its notes list. Its release notes have no Security section. An estate at format 3 upgrades to it without a format step. The self-contained archives are built with .NET SDK 10.0.405 and embed the .NET and ASP.NET Core 10.0.16 runtimes (FIX-199), and the release adds the self-contained relay archives. The source version is `0.9.5-dev`. Its references retain build commit `25d2771be33462777257db81debd61469dca0ad3`, with 234 commands, 184 API operations, 49 record types and 66 required documents. Its notes render the estate's records after `2026-11-23T14:17:47Z` through `2026-12-08T03:26:06Z`. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its limitations guide says that an iPhone presence key enforces presence and that an iPhone paired through Remote can sign a rendered cut, which the build refuses, as its Remote guide says; the [readiness disclosures](#readiness-disclosures) note the correction.

The [0.9.4 set](0.9.4/README.md) documents an earlier published release, published on November 24, 2026 at tag `v0.9.4`, commit `2b45bff0855eb454710e2ae70f1e084e325691a0` (estate release record `01M85J11PSYZGYGEE6H75BVNGA`), after published 0.9.3. It follows published 0.9.3 and carries standing agents and their outputs, with the duty carrier, researcher and bug hunter as built-in roles (GOAL-07, GOAL-08 and PROC-08, with FIX-155); step timing and decision transitions (PROC-18 and PROC-19), with a run closed with a reason for each unsettled step (FIX-143) and FIX-142, FIX-144 and FIX-146; concurrent assignments compared by their permitted paths and the concurrent-paths policy (CODE-73 and POLICY-08); presence leases, availability and quiet hours (ID-11, GOAL-11 and DOCS-25) and presence sessions (ID-15, ID-16, CODE-80 and DOCS-37); the dispatcher's scope, role closings and what a run can reach, with public retrieval for research runs (ID-07, ID-14, CODE-82 and RUN-04); the operator's answers, reviewed acts and optional requests (OPS-16, OPS-24 and OPS-22); automated observers, the stop drill and progress targets (OPS-20, OPS-21 and WATCH-06); an upgrade's restore point and way back (FIX-145); reads that judge the estate once (FIX-136, FIX-148 and FIX-152); the held guides' fragments, each set's llms files and MCP tool annotations (OPS-17, DOCS-38 and MCP-07); and CODE-81, FIX-134, FIX-135, FIX-137 to FIX-141, FIX-149, FIX-150, FIX-154, FIX-156, FIX-157, FIX-159, FIX-163, FIX-165, CI-08, CI-09, DOCS-35, DOCS-41, DOCS-45, DOCS-46 and DOCS-48. Its [Security section](0.9.4/release-notes.md#security) discloses FIX-147, FIX-160 and FIX-161: how git runs on a repository Vericairn did not create, what the secret scan of a checked push takes from the clone, and how Vericairn finds a program before it starts it. An estate at format 3 upgrades to it without a format step. Every distributable is still built with .NET SDK 10.0.404 and embeds the 10.0.15 runtimes. The source version is `0.9.4-dev`. Its references retain build commit `a7a7e5de6863997cf44394c6336ba41216e537b4`, with 227 commands, 175 API operations, 48 record types and 64 required documents. Its notes render the estate's records with `--from 0.9.3 --to 0.9.4` and open with the Security section. It corrects the 0.9.3 set's API compatibility notes, which list every other self-admission in `estate first-authority`'s `remaining`, where a forged one is not. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its limitations guide says the `concurrent-paths` kind's findings, refusals and exceptions (POLICY-08) are not in the build, which installs them, and its guides do not say that on macOS the 0.9.4 command line cannot sign with an earlier release's Secure Enclave helper; the maintained guides correct both and 0.9.5's set notes the corrections.

The [0.9.3 set](0.9.3/README.md) documents an earlier published release, published on November 14, 2026 at tag `v0.9.3`, commit `0416289d5e5061baa739e107f29d0364d0bc4c35` (estate release record `01M7D71HQ4TAD2EY07QVG16QBM`), after published 0.9.2. It follows published 0.9.2 and carries presence prompts announced and counted, with release steps that sign only what they store (FIX-124 and FIX-130); required merge queues, the operator action's push and merge trail and accepted work read as accepted, so a release can run on its declared flow (CODE-71, FIX-126 and FIX-128, with FIX-125 and FIX-127); `estate first-authority` (CODE-72) and the enrollment troubleshooting guide (DOCS-33); the impossible verdict and proposals that wait for a goal's sponsor (FIX-116 and FIX-117); the estates' reported fixes FIX-107, FIX-109, FIX-112, FIX-113, FIX-114, FIX-119, FIX-120, FIX-122 and CODE-70; near-linear judging of key closings and admissions (FIX-121 and FIX-131); the cold-recovery inventories (DOCS-32); and CI-07, FIX-118 and FIX-133. Its [Security section](0.9.3/release-notes.md#security) discloses FIX-132: keys in forms Vericairn does not make, which stopped the estate check and status, and client certificates at the edge of the calendar. An estate at format 3 upgrades to it without a format step. Every distributable is still built with .NET SDK 10.0.404 and embeds the 10.0.15 runtimes. The source version is `0.9.3-dev`. Its references retain build commit `05cbc6aca523e6ac47a16196afaa43cb995a7e5d`, with 206 commands, 156 API operations, 48 record types and 57 required documents. Its notes render the estate's records with `--from 0.9.2 --to 0.9.3` and open with the Security section. It corrects the 0.9.2 set's statement of FIX-102's remedy for an estate with several self-admissions of the root operator's device, which leaves out removing the extra one. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its API compatibility notes say that after a write `estate first-authority`'s `remaining` lists each other self-admission, where a forged one is reported by `vericairn estate check` and not in `remaining`, as its release notes record; the maintained notes correct it and 0.9.4's set notes the correction.

The [0.9.2 set](0.9.2/README.md) documents an earlier published release, published on November 12, 2026 at tag `v0.9.2`, commit `2aa8adfdaa0d61182a7d71fc22c4ca7bb5ef6c79` (estate release record `01M78KCZ048RT5CFX35M0XW0PK`), after published 0.9.1. It follows published 0.9.1 and carries flows and their stops with the software pack's release and upgrade flows (PROC-05, PROC-06, PROC-07 and PROC-10); signed history with checkpoints, closings and authority read as it stood at a record's time (ID-05, ID-06, OPS-07, FIX-108 and DOCS-15); the event journal and MCP subscriptions (WATCH-05 and MCP-05); network MCP over Streamable HTTP (MCP-03); keyword search and search-selected context (CONTEXT-02); security reports that hold a release until triaged (OPS-11); an upgrade's runtime step (OPS-05); the documentation-set tooling (DOCS-11); the large-artifact guide (DOCS-29); the merge queue (CI-06); FIX-85, FIX-89, FIX-93 to FIX-101, FIX-103 and FIX-123; and FIX-115's update to .NET SDK 10.0.404 with the 10.0.15 runtimes. Its [Security section](0.9.2/release-notes.md#security) discloses FIX-102, FIX-104, FIX-105, FIX-106, FIX-110, FIX-111 and FIX-115: how admissions and the root of trust are read, which records give roles and scopes, policy authority after an operator role is removed, per-user state on Linux, held-term and blocked-term matching, request authentication and the .NET runtime every 0.9.1 distributable embeds. An estate at format 3 upgrades to it without a format step; the upgrade names the estate's first authority in the manifest, which earlier releases refuse. The source version is `0.9.2-dev`. Its references retain build commit `3ed419acd5a157cea43a2d86a346f710d05cf986`, with 205 commands, 154 API operations, 48 record types and 55 required documents. Its notes render the estate's records with `--from 0.9.1 --to 0.9.2` and open with the Security section. It corrects the 0.9.1 set's Remote guide, which places PROMPT-02 in 0.9.2. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its README, release notes, install guide and operator's guide state FIX-102's remedy for an estate with several self-admissions of the root operator's device without the removal of the extra one, which the maintained guides add and 0.9.3's set corrects (decision `01M78HY4YZWESCWM83GSXJCMDN`).

The [0.9.1 set](0.9.1/README.md) documents an earlier published release, published on November 7, 2026 at tag `v0.9.1`, commit `0231711a3d0e8e1c56662cde65482f6caea8a3a5` (estate release record `01M6SVS9P4X7GEE4YWJYSNMG22`), after published 0.9.0. It follows 0.9.0 as a security patch and carries FIX-86's workspace preparation before the agent starts, with workspace setup commands; FIX-87's refusal of a decision dated after its own record; FIX-90's release version in the bill of materials; FIX-92's batched reads of historical repository content for policy evaluation; and FIX-91's update to .NET SDK 10.0.403 with the 10.0.14 runtimes. Its [Security section](0.9.1/release-notes.md#security) discloses FIX-91 and FIX-88: the .NET runtime every 0.9.0 distributable embeds, and the MCP server's temporary directory in a worker run. An estate at format 3 upgrades to it without a format step. The source version is `0.9.1-dev`. Its references retain build commit `fbe48293b36a07622790935f0f0228041b037c58`, with 191 commands, 141 API operations, 47 record types and 53 required documents. Its notes render the estate's records with `--from 0.9.0 --to 0.9.1` and open with the Security section. It corrects the 0.9.0 set's limitations guide, which says the bill of materials lists no embedded .NET or ASP.NET Core runtime, and its Remote guide, which places PROMPT-02 in 0.9.1. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its Remote guide places PROMPT-02 in 0.9.2; 0.9.2's set corrects it.

The [0.9.0 set](0.9.0/README.md) documents an earlier published release, published on November 2, 2026 at tag `v0.9.0`, commit `fba531475bc60d0fec713e7d2f574afe74b166ff` (estate release record `01M6F0T7MVPJ045AN1KH5P87PG`), after published 0.8.4. It carries Remote, the phone companion for iOS and Android, as a developer build (REMOTE-01, REMOTE-02, REMOTE-03 and REMOTE-11, with POLICY-05's policy and recurring-duty attention); CODE-12, CODE-13 and CODE-14's release lines, channels and cadence; CODE-16's disclosure hold and CODE-17's blocked terms; CODE-11's redacted support bundle; WATCH-02 and WATCH-03's requested progress and overdue signal; OPS-04's withdrawn warnings; DOCS-10's generated revision lines; GUIDE-01 and GUIDE-02's community build guides and catalog preparation; EFF-01's opt-in local efficiency adapter, disabled by default; DOCS-13 and DOCS-14's agent-builder and operating-mode guides; DOCS-09's public example estate; and FIX-73, FIX-75, FIX-76, FIX-77, FIX-78, FIX-80, FIX-81, FIX-82 and FIX-83. Its [Security section](0.9.0/release-notes.md#security) discloses FIX-74, FIX-79 and FIX-84: each worker run's own temporary directory, charter revisions under required signatures, and which document revisions clear. An estate at format 3 upgrades to it without a format step. The source version is `0.9.0-dev`. Its references retain build commit `9f5cadc281839f43baa2ee6ebee1c0b944ffda1d`, with 191 commands, 140 API operations, 47 record types and 52 required documents. Its notes render the estate's records with `--from 0.8.4 --to 0.9.0` and open with the Security section; they also record the work verified but not yet accepted at the set's window. It corrects the 0.8.4 set's three guides that name 0.8.2's recorded end for the notes window: the maintained guides name 0.8.4's. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its limitations guide says the bill of materials lists no embedded .NET or ASP.NET Core runtime, and its Remote guide places PROMPT-02 in 0.9.1; 0.9.1's set corrects both.

The [0.8.4 set](0.8.4/README.md) documents an earlier published release, published on October 28, 2026 at tag `v0.8.4`, commit `a41263f35a3433f1c92337ebffa03bb935f657ae` (estate release record `01M61R2J5NY521VVDNEMPX32Y2`), after published 0.8.3. It carries PROMPT-01's saved-prompt library; TPL-01, TPL-02 and TPL-COMMS-01's declarative document templates for the estate's own documents and for communication; OPS-02's signed operator-close action and OPS-03's durable operator requests; CODE-09's generated release-review brief run as an assignment and CODE-10's guided decision from an answered ask; DOCS-12's release documentation pass; MCP-02's read-only MCP resources and prompts; FIX-68's first-party bootstrap for every estate; FIX-64, FIX-65, FIX-66, FIX-69 and FIX-72; and CI-05's CI time limits. Its notes also record work verified but not yet accepted at the set's window: FIX-63, FIX-70, FIX-71 and FIX-67, whose correction to a checked push's trust in a clone's derived object caches the [Security section](0.8.4/release-notes.md#security) discloses. An estate at format 3 upgrades to it without a format step. The source version is `0.8.4-dev`. Its references retain build commit `3a9bd5f6a108f85017193ac308525a05263a4c4d`, with 180 commands, 134 API operations, 47 record types and 41 required documents. Its notes render the estate's records with `--from 0.8.3 --to 0.8.4` and open with the Security section. The set was frozen before publication, so it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish; every file's checksum is in `frozen-sha256.json`. Its first freeze was replaced before any candidate was observed: the guides it froze still described 0.8.3, and pull request 240 corrected them and replaced the set's own checksum entries, which no published asset had contained. Three of its guides name 0.8.2's recorded end for the notes window, which 0.9.0's set corrects.

The [0.8.3 set](0.8.3/README.md) documents an earlier published release, published on October 24, 2026 at tag `v0.8.3`, commit `fb5b497df0686079e917ec5eac375a7d48d27504` (estate release record `01M5Q7AE5C6VRH8YH9JBP19GQS`), after published 0.8.2: FIX-47 and CODE-07 for a first estate without hand-written JSON, CODE-08's withdrawal and plan moves, FIX-52's verified pins of a published Vericairn release ([issue 177](https://github.com/Vericairn/vericairn/issues/177)), FIX-55's submission check, FIX-60's correction to how a checked push runs git, FIX-61's platform-independent libraries ([issue 184](https://github.com/Vericairn/vericairn/issues/184)), FIX-62's warning about an older background runtime, FIX-50 and FIX-56 through FIX-59, CI-04 and BRAND-04. An estate at format 3 upgrades to it without a format step. The source version is `0.8.3-dev`. Its references retain build commit `a1aac5a1849570994a6f676dfd5242e5ee19a748`, with 150 commands, 108 API operations, 42 record types and 34 required documents. Its notes render the estate's records with `--from 0.8.2 --to 0.8.3` and open with the operator's approved Security section. The set is frozen for its release build, with every file's checksum in `frozen-sha256.json`; it records no publication, tag, package availability or platform qualification, which the estate's release record and this index establish.

The [0.8.2 set](0.8.2/README.md) documents an earlier published release, published on October 22, 2026 at tag `v0.8.2`, commit `e000a12ea980a4ac0c7e7a127a714f6423e27d7f` (estate release record `01M5HNSF7RT7FZDBKM9RCY655V`). It carries the work of the withdrawn 0.8.1 candidate, after published 0.8.0, with
FIX-53, which lets the macOS and Linux single-file command lines start processes again, and FIX-54, which rechecks a
retained basis's record digest when it is read. That work is FIX-34 through FIX-38 and CI-03, the corrections from
0.8.0's security review; FIX-39 through FIX-46 and FIX-48, found while adopting estate policies;
FIX-29, FIX-32, FIX-49 and CI-01 for test timing and CI; FIX-51, the release gate's retained basis by reference; DIST-02, DIST-03 and DIST-04 for package registry
observations, the package icon and MCP Registry discovery; DOCS-07's exact-byte document pins; and
BRAND-02's README openings. An estate at format 3 upgrades to it without a
format step. The source version is `0.8.2-dev`.
The set was frozen before publication, so it records no publication, tag, package availability or platform qualification; the estate's release record and this index do.
Its references retain build commit `479634f023cd377aba29861312a52ba855795eda`,
with 147 commands, 104 API operations, 42 record types and 32 required documents.
Its notes render the estate's records with `--from 0.8.0 --to 0.8.2` and open with the operator's
approved Security section. The set is frozen for its release build, with every file's checksum in
`frozen-sha256.json`.

The [0.8.1 set](0.8.1/README.md) stays frozen and indexed in `frozen-sha256.json`. Its candidate, built from `d9adbc9faff0a59131a78d9909a9484fb1366f5a` by release run 39640015331, was withdrawn before publication under decision `01M5GAS5XYGCRMMJ99ZXCQDSWF`, recorded by withdrawal `01M5GASTQG0DY20QJN9274CNZ5`, following review `01M5FVAK36D8J2FV1QH5JP1RVC`: its self-contained single-file command lines for macOS and Linux could start no process. It is not a published release or an upgrade target, and the operator deletes its unpublished draft. Neither the set nor its checksums are rewritten to correct its historical wording. Release 0.8.2 carries the same work with FIX-53, FIX-54 and corrected documentation, as 0.7.1 replaced withdrawn 0.7.0.

The [0.8.0 set](0.8.0/README.md) documents POLICY-01 through POLICY-04, DOCS-05,
CODE-02 through CODE-06, READ-01 through READ-04, FIX-23 through FIX-28, FIX-30, FIX-31, OPS-01 and
MERGE-01 after published 0.7.3: estate policies and recurring duties, the combined
release gate and explicit adoption proposals; cancellable clients and public API
ownership; readable companions and retained reference provenance; worker audit,
cleanup and state-publication corrections; exact local context originals; and
signed operator actions and checked repository changes. It explains the upgrade
to record format 3 and the policy definitions, writing grant and declarations that
remain the operator's work after upgrading. The source version is `0.8.0-dev`.
Its references retain build commit `0d9cc5404308f4e73909074069629b05be5510f1`,
with 141 commands, 99 API operations, 42 record types and 31 required documents.
Its notes render the estate's records with `--from 0.7.3 --to 0.8.0`. The set was first frozen at
`462dd57`; after FIX-31 it was prepared again at that fix's merge commit and frozen again, replacing
only its own checksum entries, which no release asset had contained. It was frozen before publication,
so its conditional publication and NuGet wording remains historical; every file's checksum is in
`frozen-sha256.json`. The release also carries CI-02, which retries a failed test once in CI and the
release workflow and reports the retry, and FIX-33, which pins the release's SBOM tool at a specification
its components report reads; both followed the freeze and changed no build source, so the set and its
notes name neither. The estate's release record establishes publication and platform qualification.

The [0.7.3 set](0.7.3/README.md) documents FIX-19, UPDATE-01, FIX-20, FIX-21 and FIX-22 after published 0.7.2:
independent worker workspace repositories and sandboxed Codex commits; a disclosed, machine-local daily
check for newer releases; broader credential and write recognition in the command audit; safe concurrent
use of loaded and rotated runtime certificates with handshake diagnostics; and compact, current required
attention across surfaces. Its notes render the estate's records with `--from 0.7.2 --to 0.7.3`. The set was frozen for its release build before publication, so its conditional publication and NuGet wording remains historical; every file's checksum is in `frozen-sha256.json`.
The estate's release record establishes publication and platform qualification. Its source build retained
`0.7.3-dev`; the set and its checksums remain unchanged.

The [0.7.2 set](0.7.2/README.md) documents an earlier published release, published on October 17, 2026 at tag `v0.7.2`, commit `d1363d92f3cc5cae84a65787326897929582fce9` (estate release record `01M55S0Q6H5ZFNA4DG3JDBCEE3`), with FIX-13, FIX-14, FIX-15, FIX-16 and FIX-18 after published 0.7.1: ordered identifiers, exact-commit release document checks, grouped notes, settled worker attention, workflow policy checks and a bounded Workbench first screen; inventory-bound export restore (F-01); claimed release dispatch and bounded Git/gh processes; validation before record publication and visible unreadable journals; and the corrected Codex worker path at max effort. Its notes render the estate's records with `--from 0.7.1 --to 0.7.2 --since 2026-10-17T05:25:00Z`, with the operator's approved Security section on F-01 first. The estate's release record establishes publication and qualification; this set does not. Earlier sets and their checksums remain unchanged. The set is frozen for its release build, with every file's checksum in `frozen-sha256.json`.

Vericairn's documentation sets start at 0.2.0, one directory per version under `docs/releases/<version>/`; from 0.3.1, every published release also carries its set as a release asset. A set is written for the release it documents and then frozen: nothing in a released set is edited afterwards, and a correction goes into the next version's set with a note that says what it corrects. The maintained documents at `docs/` are the drafts for the next release; the frozen copies in a set record what was prepared for that version, including candidates withdrawn before publication.

`frozen-sha256.json`, outside the version directories, indexes every file of each frozen set by SHA-256. The test suite refuses changed, missing or added files in an indexed set. When a set freezes for its release build, add its complete file list and hashes to the index; keep those entries after withdrawal or publication. A current set under preparation is not indexed and remains editable until that freeze. Existing hashes are never regenerated to accommodate edits. FIX-09 restored only `0.6.0/cli-reference.md` to the bytes from commit `3d796f7`, undoing the accidental FIX-08 edit before recording its checksum. That restoration and the checksum guard are on main after the 0.6.1 tag; they do not change the published 0.6.1 set.

The [0.7.1 set](0.7.1/README.md) documents an earlier published release, published on October 17, 2026 at tag `v0.7.1`, commit `25e3bba824cf6b99fb43cc2c86f8937294331b44` (estate release record `01M54RPC299GWV2PY96PHD5J8N`). It follows published 0.6.1 and carries 0.7.0's work with FIX-12: a machine-local workspace root outside ancestors holding harness configuration, the current-holder check for every worker run, and credential scanning that excludes only validated public-key and signature encodings. It retains hand-over and resume, watched runs, personal communication settings, measured context, explicit execution, qualified inventories and human requalification, and the NuGet tool and SDK distribution. The 0.7.1 packages are available on nuget.org. The set was frozen before publication, so its conditional publication and NuGet wording remains historical; every file's checksum stays in `frozen-sha256.json`.

The [0.7.0 set](0.7.0/README.md) stays frozen and indexed in `frozen-sha256.json`. Its candidate was withdrawn before publication under decision `01M53S6DYFCPJMG0AQRSN8ZFSP`, recorded by withdrawal `01M53S6FN1GANBY5HSNDKE5N08`, following review `01M53R2Y38J97MNSEWNK1965XA`. It is not a published release or an upgrade target. Its draft remains unpublished; neither the set nor its checksums are rewritten to correct its historical wording. Release 0.7.1 carries the same work with FIX-12 and corrected documentation, as 0.6.1 replaced withdrawn 0.6.0. From the 0.7.0 set, `documents.json` also requires the communication adoption guide and qualification report.

The [0.6.1 set](0.6.1/README.md) documents an earlier published release, published on October 16, 2026 at tag `v0.6.1`, commit `6923d55dcdca184d33092aeda209561c4bbcb44d` (estate release record `01M51PADA7DHK0A0YS97ZVJNDT`). It follows published 0.5.2. It covers Community goals and evaluations, the worker and coding-agent launchers, roster routing and asks, the progress report, and pairing with a runtime over the local network, with FIX-08's corrections to settled run facts, committed-path auditing, loopback body reads, pairing-code revocation and release-note classification. Its notes are rendered by 0.6.1's own command line and begin where 0.5.2's notes ended. The set was frozen before the build, so its overview still describes acceptance and publication as future steps; the estate records their completion, and the frozen wording is retained.

The [0.6.0 set](0.6.0/README.md) stays frozen. Its candidate was withdrawn before publication after the Reviewer principal's independent review (withdrawal record `01M51CE4J8Q2XR92Z8M2EPZF13`, under decision `01M51CDST3GS2CDFXD22Z3NKJP`); it is not a published release. 0.6.1 carries the same work with FIX-08 and corrected documentation. Both sets keep the two record-format documents under their own names, as 0.5.2 did; from 0.6.0 `documents.json` explicitly requires both alongside `record-format.md`.

## NuGet publication setup

The 0.9.6 release event's Trusted Publishing run, [run 49117561845](https://github.com/Vericairn/vericairn/actions/runs/49117561845),
pushed all eight packages at 0.9.6, with the symbol packages of the seven that carry assemblies, after its approval in the protected `release` environment, and each lists that version on nuget.org. The 0.9.5 release event's Trusted Publishing run, [run 48800616547](https://github.com/Vericairn/vericairn/actions/runs/48800616547),
pushed all eight packages at 0.9.5, with the symbol packages of the seven that carry assemblies, after its approval in the protected `release` environment, and each lists that version on nuget.org. The 0.9.4 release event's Trusted Publishing run, [run 45303829744](https://github.com/Vericairn/vericairn/actions/runs/45303829744),
pushed all eight packages at 0.9.4, with the symbol packages of the seven that carry assemblies, after its approval in the protected `release` environment, and each lists that version on nuget.org. The 0.9.3 release event's Trusted Publishing run, [run 43604538081](https://github.com/Vericairn/vericairn/actions/runs/43604538081),
pushed all eight packages at 0.9.3, with the symbol packages of the seven that carry assemblies. The 0.9.2 release event's Trusted Publishing run, [run 43287217463](https://github.com/Vericairn/vericairn/actions/runs/43287217463),
pushed all eight packages at 0.9.2, with the symbol packages of the seven that carry assemblies. The 0.9.1 release event's Trusted Publishing run, [run 42326835491](https://github.com/Vericairn/vericairn/actions/runs/42326835491),
pushed all eight packages with their symbol packages at 0.9.1. The 0.9.0 release event's Trusted Publishing run, [run 41523809649](https://github.com/Vericairn/vericairn/actions/runs/41523809649),
pushed all eight packages with their symbol packages at 0.9.0. The 0.8.4 release event's Trusted Publishing run, [run 40733360890](https://github.com/Vericairn/vericairn/actions/runs/40733360890),
pushed all eight packages with their symbol packages at 0.8.4. The 0.8.3 release event's Trusted Publishing run, [run 40102325701](https://github.com/Vericairn/vericairn/actions/runs/40102325701),
pushed all eight packages with their symbol packages at 0.8.3. The 0.8.2 release event's Trusted Publishing run, [run 39770313785](https://github.com/Vericairn/vericairn/actions/runs/39770313785),
pushed all eight packages with their symbol packages, and each lists 0.8.2 on nuget.org:
`dotnet-vc`, `Vericairn`, `Vericairn.Daemon`, `Vericairn.Mcp`, `Vericairn.Protocol`, `Vericairn.Records`,
`Vericairn.Runtime` and `Vericairn.Sdk`. Installation of 0.8.2 is available. 0.8.0's own run,
[run 39415232377](https://github.com/Vericairn/vericairn/actions/runs/39415232377), published 0.8.0 the same way.
The recovery below belongs to 0.7.1's first publication, not to the 0.7.2, 0.7.3, 0.8.0, 0.8.2, 0.8.3, 0.8.4, 0.9.0, 0.9.1, 0.9.2, 0.9.3, 0.9.4, 0.9.5 or 0.9.6 events.

On October 17, 2026, [run 39028643979](https://github.com/Vericairn/vericairn/actions/runs/39028643979)
of `nuget.yml` pushed `dotnet-vc` and the seven Vericairn packages at 0.7.1, with their produced symbol packages,
to nuget.org through Trusted Publishing. Installation of 0.7.1 is available. The release event's own run could
not start because the organization allowed only GitHub's own actions. The operator allowed
`NuGet/login@8d196754b4036150537f80ac539e15c2f1028841` and ran the workflow by hand for the published,
immutable release. [Pull request 95](https://github.com/Vericairn/vericairn/pull/95) added that recovery path
after the release tag; it changed no release asset or frozen documentation set.

For 0.7.1 and later, before publishing the accepted draft, the operator configures nuget.org Trusted
Publishing with repository owner **Vericairn**, repository **vericairn**, workflow file **nuget.yml**, and
the **Vericairn** organization as package owner. Set the GitHub repository variable **NUGET_USER** to
Jason Furr's nuget.org user name, not the organization name. The organization's Actions policy must also allow
the pinned `NuGet/login` action. No stored API-key secret is needed or used.

The draft already holds the release's `.nupkg` and `.snupkg` assets under `SHA256SUMS`. Publishing the
release triggers `nuget.yml` to verify and push those exact files; it never rebuilds them. Check that run
and package availability after the first publication. If the release event could not run the workflow, for example because an
organization setting refused one of its actions, a person may run it by hand for that published, immutable
release, `gh workflow run nuget.yml -R Vericairn/vericairn -f release_id=<release id>`, which verifies and pushes
the same assets. A withdrawn candidate stays off NuGet while its draft remains unpublished. The workflow runs for any published release, including a prerelease, and verifies packages against that release's own `SHA256SUMS`; the operator binds the upload to estate acceptance by publishing exactly the accepted draft. Existing package versions are skipped, never replaced. Details are
in the [publication draft](../software.md#vericairns-nuget-publication); the [0.8.0 installation guide](0.8.0/install.md#9-nuget-command-line-and-sdk)
contains the tool and SDK package commands. The NuGet tool remains framework-dependent and includes neither
the macOS Secure Enclave helper nor Workbench.

## What a set holds

| Document | Written by | What it is |
|---|---|---|
| `README.md` | a person | The overview: what the release is, what the set holds, how to tell you are running it |
| `install.md` | a person | Installation and cold start on Linux, macOS and Windows: the estate bootstrap, verified direct download, and from 0.7.0 the NuGet tool and SDK |
| `operator-guide.md` | a person | The operator's journeys: create an estate, devices and admission, the work loop, review and acceptance, releases, upgrades, recovery, the daemon |
| `cli-reference.md` | the build tooling (`vericairn-docs generate`) | Every command and verb with its arguments and options, from the build's own command tree |
| `api-reference.md` | the build tooling (`vericairn-docs generate`) | Every API operation with parameters, bodies and responses, from the OpenAPI document the daemon serves |
| `record-reference.md` | the build tooling (`vericairn-docs generate`) | Every record type with its subject rule and body fields, from the record type registry |
| `record-format.md` | a person | The index relating the frozen format documents and the release's compatibility |
| `record-format-v1.md`, `record-format-v2.md` | a person, frozen copies | The base format and format 2's changes, both required by the declaration from 0.6.0 |
| `record-format-v3.md` | a person, frozen copy | From 0.8.0, policies, duties, generated collections, checked changes and the forward migration |
| `api.md`, `api-v1.md` | a person, frozen copies | The API document as released: transports, outcomes, problem codes; both names are required from 0.8.0 |
| `software.md` | a person, frozen copy | The software journey as released: the git adapter, checks, the release provider |
| `changes.md`, `operator-actions.md` | a person, frozen copies | From 0.8.0, checked repository changes and the operator's signed one-record journey |
| `workbench.md` | a person, frozen copy | Workbench as released: what exists, the keyboard, running it, the probe, limitations (declared from 0.4.0) |
| `mcp.md` | a person, frozen copy | The MCP server as released: protocol subset, tools, running it, qualification, limitations (declared from 0.4.0) |
| `required-attention.md` | a person, frozen copy | Included from 0.7.3 and required from 0.8.0: exact resolution rules, portable status and local worker observations, including unknown cases |
| `communication-adoption.md` | a person, frozen copy | The first-party operator's explicit personal-setting adoption procedure (declared from 0.7.0) |
| `communication-qualification.md` | a person, frozen copy | The tested communication/context surfaces and deferred qualifications (declared from 0.7.0) |
| `client-operations.md`, `api-compatibility-0.8.0.md`, `api-compatibility-0.8.2.md`, `api-compatibility-0.8.3.md`, `api-compatibility-0.8.4.md`, `api-compatibility-0.9.0.md`, `api-compatibility-0.9.1.md`, `api-compatibility-0.9.2.md`, `api-compatibility-0.9.3.md`, `api-compatibility-0.9.4.md`, `api-compatibility-0.9.5.md`, `api-compatibility-0.9.6.md` | a person, frozen copies | From 0.8.0, cancellation, deadlines, uncertain writes and source/binary compatibility changes; from 0.8.2, also that release's interface changes, which the withdrawn 0.8.1 set lists as `api-compatibility-0.8.1.md`; from 0.8.3, 0.8.4, 0.9.0, 0.9.1, 0.9.2, 0.9.3, 0.9.4, 0.9.5 and 0.9.6, each release's interface additions |
| `cli-client-outcomes.md` | the build | From 0.8.0, the generated interrupted-request excerpt with retained input provenance |
| `policies.md`, `policy-evaluator.md` | a person, frozen copies | From 0.8.0, declarations, writing exceptions, recurring duties, evaluation and release admission |
| `policy-adoption.md`, `policy-adoption-proposals.md` | a person, frozen copies | From 0.8.0, explicit adoption, exact proposed definitions and unresolved operator inputs |
| `readable-companions.md`, `reference-inventory.md` | a person, frozen copies | From 0.8.0, generator contracts, reading surfaces and the inventory/coverage contract |
| `reference-inventory.json`, `reference-index.md`, `inputs/` | the build | From 0.8.0, exact reference membership, explicit register mappings and retained generator inputs |
| `cli.md` | a person, frozen copy | From 0.8.4, the commands added since the release the generated reference first described, with the guides that cover them |
| `templates.md`, `presentation-templates.md` | a person, frozen copies | From 0.8.4, declarative document templates, their sections, states, reviews and cohesion, and the installed content forms |
| `prompts.md`, `prompt-record-reference.md` | a person, frozen copies; the second selected from the generated record reference | From 0.8.4, the saved-prompt library, its categories and favorites, and the prompt record |
| `operator-requests.md` | a person, frozen copy | From 0.8.4, durable requests made of the operator and their recorded outcomes |
| `people-only.md`, `people-and-agents.md`, `agents-only.md` | a person, frozen copies | From 0.9.0, running Vericairn with people only, with people and agents, and with agents only |
| `remote.md` | a person, frozen copy | From 0.9.0, Remote, the phone companion, as a developer build: pairing, attention, work, decisions, policy views, keys and limits |
| `agent-builders.md`, `frameworks/langgraph.md`, `frameworks/crewai.md`, `frameworks/autogen.md` | a person, frozen copies | From 0.9.0, building agents on Vericairn over MCP, with LangGraph, CrewAI and AutoGen |
| `efficiency-adapter.md` | a person, frozen copy | From 0.9.0, the opt-in local efficiency adapter's selection, representation, route and measurement, and its limits |
| `community-build-guides.md` | a person, frozen copy | From 0.9.0, community build guides and the catalog repository's local preparation |
| `large-artifacts.md` | a person, frozen copy | From 0.9.2, custody and cold recovery of a large private artifact with today's records |
| `enrollment-troubleshooting.md` | a person, frozen copy | From 0.9.3, telling an expired, refused or timed-out presence prompt apart during enrollment and reconciling it safely |
| `events-and-presence.md` | a person, frozen copy | From 0.9.4, events, presence leases, availability and quiet hours, and the displaced holder |
| `presence-session-qualification.md` | a person, frozen copy | From 0.9.4, qualifying a release candidate's signed helper for presence sessions |
| `observers.md` | a person, frozen copy | From 0.9.4, automated observers and the attention a silent one raises |
| `progress-targets.md` | a person, frozen copy | From 0.9.4, the estate's progress kept at a target, such as a GitHub discussion |
| `holds-reads-sends.md` | a person, frozen copy | From 0.9.5, what an agent run holds, reads and can send, previewing and acting on a refusal, choosing run tools and record reach, and reviewing a hand-off |
| `llms.txt`, `llms-full.txt` | the build tooling (`vericairn-docs llms`) | From 0.9.4, an index of the set's documents, and every document in one file, both in the manifest's order |
| `release-notes.md` | `vericairn docs notes` | What changed, from the estate's records since the previous set's notes ended (before 0.6.0, since the previous publication) |
| `limitations-and-platforms.md` | a person, from the release record | Remaining limits, signing and expected artifacts; the release record supplies authoritative hashes and platform qualification |
| `manifest.json` | the build tooling (`vericairn-docs generate`); its `notes` by `vericairn docs notes` | The set's version, commit, generator, the documents the product declares, commands, operations and record types; from 0.6.0 also the record formats the build reads and writes (`recordFormat`) and the window of records the notes cover (`notes`) |

## How a set is produced and checked

For 0.8.0, commit the version first, then reconcile and commit the maintained guides
and required-document declaration. Generate the references from that committed
Release build, retaining their source pin, complete inputs and generated bytes.
Copy the maintained guides byte for byte, add the release overview, and commit the
set before updating this index. The CLI client-outcome excerpt is generated with
the references; its maintained copy retains those same bytes. The builder renders
the notes from the estate's records, adds the notes window to the manifest, then
freezes the complete set by checksum before the release build. Publication and
qualification remain established by the release record and its evidence.

The 0.6.1 and 0.7.0 preparation sequence commits the version and index first, builds that commit, and generates references with `--no-build --configuration Release`. Maintained drafts are then made current and committed, followed by their byte-for-byte copies and the authored guides. The manifest's commit is the generated references' provenance, not the later documentation or final release commit. After FIX-11, the 0.7.0 references were regenerated with the same command from the Release build of merge commit `5dbc5022ae4878bc53e7818d4d788cd1a739aeff`, which includes main at `447ddc8`; the maintained and frozen drafts and guides were then reconciled with that code. For 0.7.0 the release builder rendered the notes from the estate's main after the final documentation round, then froze the set and indexed its checksums without changing any earlier entry.

For local suite validation, use a short temporary directory outside any Git checkout. Fixtures create their own repositories and instruction files; putting their temporary root inside the product checkout makes otherwise empty fixtures inherit that repository and its ancestor instructions. On macOS, a short `TMPDIR` also keeps daemon socket names within the platform limit. The runner and daemon tests need local IPC/socket access.

1. Before the release build, from the Release build of the version commit (or the subsequent correction merge described above): `dotnet run --no-build --configuration Release --project tools/Vericairn.DocsTool -- generate --out docs/releases/<version> --documents docs/releases/documents.json` writes the three references and the manifest from the build (from 0.4.0 the generator is build tooling, not part of the shipped command line, and the documents every set holds are declared in `docs/releases/documents.json`; 0.4.0 declares `workbench.md` and `mcp.md` beside the eleven of earlier sets; from 0.6.0 the manifest also states the record formats the build reads and writes, which `vericairn release observe` reads from the draft's documentation archive and records on the candidate as the release's own); `vericairn docs notes --estate <estate> --from <previous> --to <version> --out docs/releases/<version>` writes the release notes from the estate's records since the notes of the previous set, `docs/releases/<previous>`, ended, and records their window in the manifest as `notes: {from, to}`: the records dated after `from` and up to `to`. The next set begins at this one's `to`, so no record falls between two sets; before 0.6.0 the notes began at the previous publication, so the records between the previous set's notes and that publication fell into neither set (the 0.5.2 notes list by hand those between the 0.4.2 notes and the 0.4.2 publication). For a previous set that records no window (0.5.2 and earlier) the notes begin at the end its `release-notes.md` states, which is to the minute, so a record of that minute may be in both sets; with no previous set beside this one the notes begin at the previous publication; and `--since <timestamp>` may name an earlier beginning to include records the previous set missed. The manifest records that start and the introduction explains the overlap. A later start is refused, as is a previous set whose end cannot be read, since neither can guarantee a gap-free window. Before the build the version's own publication is not yet recorded, and the notes say so; they end at the second before they are generated, so a record of that second falls in the next set (the 0.2.0 notes were generated after the fact between two publications). A window holds the records dated inside it that the estate held when the notes were generated, so a record that reaches the estate later with an earlier date, from a clone merged after the notes, needs an explicitly widened next window. The 0.7.1 notes use `--from 0.6.1 --to 0.7.1 --since 2026-10-16T04:29:42Z` to include all nine records dated 04:29–04:34 UTC that 0.6.1's source clone lacked. The start is exclusive, so it is one second before the record dated exactly 04:29:43Z that 0.7.0's window missed; see the [software journey](../software.md). The authored documents are written and the frozen copies taken.
2. `vericairn docs check docs/releases/<version> --documents docs/releases/documents.json` refuses the set when a document the manifest or the declaration requires is missing or empty, when the manifest drops a declared document, when the command-line, API or record reference lacks a heading for anything the manifest lists, or when the overview does not name the version; `dotnet run --project tools/Vericairn.DocsTool -- compare docs/releases/<version>` refuses it when the manifest disagrees with the build's command tree, API document, record types or, from 0.6.0, record formats. Every gap is listed at once.
3. The release workflow runs both before it builds a draft, so an incomplete set refuses the release; it then packages the set as `vericairn-<version>-docs.zip` with the other assets, listed in the release record by hash.
4. The websites publish the sets once they exist (milestone M4); until then the set lives here and as the release asset.

The 0.2.0 set was written on October 13, 2026, after the release day, from the 0.2.0 binary and the estate's records; its overview says so. From 0.3.0 the set is produced before the build, and a set may carry further frozen copies beyond the required documents (0.3.0 adds `workbench.md` and `mcp.md`). Because the set is frozen before the build, its overview states the acceptance, the publication and the cold start as the steps that follow the freeze, never as past facts; the 0.3.0 overview put them in the past tense, which its release record notes as a limitation. Release 0.3.0 was withdrawn before publication (Workbench did not open an estate on a first launch); its set stays frozen as the record of what was built and reviewed, and 0.3.1, the corrective release built on the release/0.3 branch from the 0.3.0 commit and the fix, carries its own set with the release notes running from 0.2.0, the last published release. Release 0.4.0 was likewise withdrawn before publication, after its independent review found that the Workbench archives lacked the license texts of the fonts Workbench embeds; its set stays frozen, and 0.4.1 carries the same work with every bundled component's license texts and its own set, its notes running from 0.3.1. Release 0.4.1 was withdrawn in turn, after its review found the third-party notices of the ASP.NET Core shared framework missing from the archives; 0.4.2 carries them, its set frozen like the others and its notes running from 0.3.1. Release 0.5.0 is the first that writes record format 2, whose document describes only what differs from format 1: its set carries both documents as frozen copies under their own names, `record-format-v1.md` and `record-format-v2.md`, so that the links between them resolve, and its `record-format.md` says which rules apply to which records. Its notes run from 0.4.2. Release 0.5.0 was withdrawn before acceptance and publication, after its independent review found that the first-authority rule bound signed admissions only, so that while a charter left signatures optional an unsigned admission still admitted a device; 0.5.1 carries the same work with every admission of record format 2 signed, its set frozen like the others, carrying both record-format documents in the same way, and its notes running from 0.4.2. Release 0.5.1 was withdrawn in turn, after its review found that its correction rested on the format each record claims, so that an unsigned admission written in format 1, or dated before a required-signature policy, still counted; 0.5.2 rests it on a signature, an unsigned admission counting in an estate at format 2 only when the operator's signed move to format 2 lists it, and its set, frozen like the others, runs its notes from 0.4.2.
