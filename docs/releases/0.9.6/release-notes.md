# Release notes, Vericairn 0.9.6

Prepared by `vericairn docs notes` before the release build, from the estate's records since the end of the notes of 0.9.5 (2026-12-08 03:26 UTC) up to 2026-12-12 22:33 UTC; the records are the source and this page is a rendering. The publication of 0.9.6 is not yet recorded: its commit, workflow run, artifacts by hash and qualified platforms are in the release record the estate writes when the draft is observed and, once published, in the published revision; `limitations-and-platforms.md` of this set states what was known before the build.

## What 0.9.6 changes

0.9.6 is a patch release of 0.9.5 and changes three things: FIX-204, FIX-212 and FIX-213, described below. Eleven other items listed under "Work accepted" (FIX-162, FIX-197, FIX-198, MCP-04, FIX-199, DOCS-18, DOCS-79, OPS-52, OPS-53, TPL-13 and FIX-206) shipped in 0.9.5; they appear here because they were accepted after 0.9.5's notes were written, and the notes list records by time.

## What the release contains

The release record of 0.9.6 is written when its draft is observed; until then the accepted work below is what the release contains.

## Work accepted

### FIX-162: A held fix verified on a real Windows machine

Result 01M9BT370JW6G29G4QP8AARWYD (completed), recorded 2026-12-08 21:48 UTC. On 2026-12-08 the operator ran the signed FIX-162 kit on their Windows PC with Smart App Control on: OVERALL PASS, 19 cases passed and 1 precondition fact recorded, 0 failed, 0 inconclusive, no leftovers. The base 0.9.3 build showed each weakness the fixed 0.9.4 build no longer has; the fixed build met every behavior case (setup commands through .cmd, relative and absolute program paths, a bare name never found in the working directory). Each case is a verification on the 0.9.4 release.

Limitations recorded:
- The builds are 0.9.3 and 0.9.4 rebuilt from their release tags with the release workflow's publish settings and signed (with the bundled SQLite library) so that they run under Smart App Control; their code is the published source, their bytes differ from the published, unsigned builds.
- One machine, x64 only; win-arm64 was not run.
- Not covered by this kit: a harness launched through a .cmd to settlement (C7-launcher), the Workbench's runtime controls (C8-workbench) and the full test suites on Windows (C9).

Acceptance 01M9BWRXQ6C54SWHPMGBREQ3TQ pins this result.
Earlier results and attempts: `vericairn work observe FIX-162` (work order 01M9C055DK2YSWZHWDS4HRN7A0).

### FIX-197: ChatGPT's and Claude Code's connectors authorize with their client metadata documents

Result 01M9EKW3N6W1630JKYJ2NX413Z (completed), recorded 2026-12-09 23:57 UTC. Merged to release/0.9.5 by PR 519 (merge commit 87891d35de75d893c074ce91d54b5d6264a8aaa7) through the merge queue's full gate. A metadata document is accepted as a public client when its supported token-endpoint methods include none; loopback HTTP redirects (literal localhost, 127.0.0.1, [::1]) match on any port with the exchange requiring the exact redirect; declared grant and response types are honored; reserved callback fields and raw non-ASCII redirects are refused; no authorization error is redirected before consent has disclosed the client and its origins; Deny shows a declined page with an explicit return; approvals commit first and send the redirect last; client assertions are refused with invalid_client and each recognized scheme gets its own fixed challenge.

Limitations recorded:
- The Digest challenge's parameters, token revocation on code reuse, cold-start OAuth budgets and the relay's connection lifetime are MCP-09 in 0.9.6.

Acceptance 01M9G70QCMABE7KG4H93FNP9A9 pins this result.
Earlier results and attempts: `vericairn work observe FIX-197` (work order 01M9CC5VNWCVQ1TN45ECVRCDTW).

### FIX-198: Several clients can share an address on the public MCP endpoint

Result 01M9EM4861AC6Q9YR8W56BRV89 (completed), recorded 2026-12-10 00:02 UTC. Merged to release/0.9.5 by PR 521 (merge commit 7dc8d5f50da185b828e32a0c14457bc10539ac2f) through the merge queue's full gate. Serving limits of 48 connections per address and 128 in total with a separate reserve (hard 50 and 136); HTTP 429 or 503 with Retry-After on reserve connections and a graceful close so the reply survives an unread body; logged refusals naming the limit, pool and peer class without the address; a 30-second keep-alive idle timeout that keeps open streams; 256 responses per connection; OAuth capacity refusals logged with a retry hint; the relay gateway allows 50 streams per source and name, 64 per source, 136 per name, 8 incomplete handshakes per address, with ACME bounded per source.

Limitations recorded:
- MCP-09 (0.9.6) covers cold-start OAuth budgets behind one address and the relay connection lifetime.

Acceptance 01M9G70QCMABE7KG4H93FNP9AA pins this result.
Earlier results and attempts: `vericairn work observe FIX-198` (work order 01M9DH37DM5R001BGXX0BYBJWW).

### MCP-04: Token mode and the public endpoint

Result 01M9ES687VNZERCJTY6EAH9A72 (completed), recorded 2026-12-10 01:30 UTC. Token mode and the public endpoint work with real OAuth-only clients. The code merged in PR 501; the live runs on a disposable estate behind a temporary public endpoint (December 8 and 9) found three sign-in defects and a per-address connection limit, fixed by FIX-197 (PR 519) and FIX-198 (PR 521) in release/0.9.5. On the final combined build 89e35692, ChatGPT's connector, Claude Code 2.1.322 and Codex CLI 0.174.0-alpha.17 each authorized with an administrator's approval code and their client metadata documents, listed the read tools (estate_status present, work_attempt absent) and called estate_status; the product's OAuth smoke client passed on a private WireGuard overlay under both MCP revisions; revoking the device's tokens took effect at once in ChatGPT; the test estate's records hold no bearer secret.

Limitations recorded:
- The client matrix is observations on named versions and dates; it is rechecked on the release candidate.
- MCP-09 (0.9.6) covers code-reuse token revocation, the Digest challenge's parameters, cold-start OAuth budgets and the relay's connection lifetime.

Acceptance 01M9G70QCMABE7KG4H93FNP9AC pins this result.
Earlier results and attempts: `vericairn work observe MCP-04` (work order 01M7ASYGJCMNBE9DYWQ1001YWS).

### FIX-199: Build with SDK 10.0.405 and runtime 10.0.16

Result 01M9ETTZF8SW1NYGA9QKK28XDG (completed), recorded 2026-12-10 01:59 UTC. Merged to release/0.9.5 by PR 520 (merge commit ea252e3d) and its follow-up PR 522 (merge commit 63beacbaabb83ad0c071eedaa6d9c0f088bbd9fb), both through the merge queue's full gate on three platforms. global.json moves to SDK 10.0.405 with rollForward latestPatch kept; the distributable and phone-head lock files are regenerated the way CI restores them, with Microsoft.NET.ILLink.Tasks 10.0.15 to 10.0.16 the only package change; the maintained guides name the new SDK and runtimes; the 0.9.5 change note names the 23 CVEs the December 8, 2026 .NET security release fixes.

Limitations recorded:
- The phone heads' store builds on 10.0.16 are checked at the release candidate.

Acceptance 01M9G70QCMABE7KG4H93FNP9AB pins this result.
Earlier results and attempts: `vericairn work observe FIX-199` (work order 01M9E2JQJMJQB0V54P8QR8KCQK).

### DOCS-18: Network MCP guides

Result 01M9F6HVGA2SGEMD234KBMTFPM (completed), recorded 2026-12-10 05:24 UTC. The network MCP guides cover signed and token setups, a private overlay network, and the client compatibility matrix from MCP-04's live runs, as dated observations on named versions, with nothing unbuilt described as shipped. They live in 0.9.5's documentation set (mcp.md, operator-guide.md and the framework guides), Vericairn/vericairn, branch work/rel-095-docs-set (pushed, head 28bfe45e1e403c28892a603a3e2fac3365ec4502), merged into release/0.9.5 as the release commit at the docs-set step.

Limitations recorded:
- The matrix is observations on named versions and dates; it is rechecked on the release candidate.
- Direct OAuth runs of the framework recipes remain to be done and are stated as such in the guides.

Acceptance 01M9G70QCMABE7KG4H93FNP9A7 pins this result.
Earlier results and attempts: `vericairn work observe DOCS-18` (work order 01M7ASZCX36W0CN7MRSFKJT2A9).

### DOCS-79: 0.9.5's known limitations stated against the AAA bar

Result 01M9F6KBA0YXAAFD588D0P6XS5 (completed), recorded 2026-12-10 05:25 UTC. 0.9.5's documentation set states each known limitation once, plainly, where a user meets it, with what to do instead and when it is planned to change, in limitations-and-platforms.md with pointers from the guides; Vericairn/vericairn, branch work/rel-095-docs-set (pushed, head 28bfe45e1e403c28892a603a3e2fac3365ec4502), merged into release/0.9.5 as the release commit at the docs-set step.

Limitations recorded:
- The first-time user sessions (OPS-54) are the operator's; if they are held before the release, their findings change the stated limitation.

Acceptance 01M9G70QCMABE7KG4H93FNP9A8 pins this result.
Earlier results and attempts: `vericairn work observe DOCS-79` (work order 01M9E5Y8R05N1KH0BR4MGVHJGR).

### OPS-52: An independent walkthrough of 0.9.5's guides from a clean environment

Result 01M9F6MT5E7Z14JYC81QPKQYTX (completed), recorded 2026-12-10 05:26 UTC. An independent tester installed 0.9.5 from its guides alone on fresh Ubuntu 24.04 and Windows Server 2025 machines, in two rounds, and completed the common workflows; every gap became a fix to the documentation set or a stated limitation. The runs used a pre-candidate build of the release code with the documentation set (round 2: 0.9.5+aae7c503), so that the guides' gaps were fixed before the set is frozen; a short install-and-first-success check repeats on the candidate.

Limitations recorded:
- Run on a pre-candidate build; the short install check on the candidate is pending.
- Windows network MCP in a public-key OpenSSH logon is a stated limitation (FIX-200, 0.9.6).
- Windows-to-Linux pairing was not retested in round 2 (separate networks).

Acceptance 01M9G70QCMABE7KG4H93FNP9AD pins this result.
Earlier results and attempts: `vericairn work observe OPS-52` (work order 01M9E5WMAG492E1M1BKENEE7PP).

### OPS-53: A backup-and-restore drill on 0.9.5's candidate

Result 01M9F6P957CBVT3NPHW0FK1AZ1 (completed), recorded 2026-12-10 05:26 UTC. An independent tester backed up a test estate on 0.9.5 (the pre-candidate build 0.9.5+aae7c503) and restored it on a clean machine by following the recovery guides. The restored estate validated with the same 28 records, its runtime served, a new device admitted with the recovery key signed a work order, and its history checks passed against the source's head. The guide gaps the drill found were fixed in the documentation set.

Limitations recorded:
- Run on a pre-candidate build; the restore guide changes are verified by review, and the drill is not yet repeated on the candidate.

Acceptance 01M9G70QCMABE7KG4H93FNP9AE pins this result.
Earlier results and attempts: `vericairn work observe OPS-53` (work order 01M9E5XEBVA8GYPJYTJQNXV9RX).

### TPL-13: A non-comic starter flow: a service request becomes an approved appointment, qualified on a named build

Result 01M9G4K2QXB530J2J56WPM868W (completed), recorded 2026-12-10 14:09 UTC. The service-appointment starter flow was qualified on the named build, published Vericairn 0.9.4 (0.9.4+2b45bff0855eb454710e2ae70f1e084e325691a0), under the operator's decision 01M9G01AT6YVNCBNF52SG98YD9. On the operator's Mac (macOS 26.3, arm64): the template shipped with the build was installed; the operator's own Codex account ran the agent step, which drafted the appointment and signed its attempt and result with the agent's device; a test person's key in a throwaway estate approved the exact result, and the run reached an approved appointment; a revised result left the approval stale (goal show: approve stale; estate check: record.subject-stale), and the flow asks for a fresh approval only when goal step runs. The CLI showed the flow revision that ran and who approved which result revision. Workbench, inspected by the operator, showed the steps and who did them, and showed the first approval as superseded, naming the revision it approved. The estate's export was restored on an Azure VM in the operator's own subscription (Ubuntu 24.04, x64), where recover inspect and objects verify passed and goal show matched the Mac byte for byte.

Limitations recorded:
- Workbench 0.9.4 on macOS shows no flow id, version or hash on the Goals page, so the flow revision is read in the CLI; steps name assignments, not results or reviews; Ctrl+Shift+G does not switch to Goals; Cmd+G's record box is outside the window at the default width; no loading indicator beyond the status line.
- On 0.9.4 the starter's agent step needs a goal custody exception and a path-pattern scope the starter guide did not give, and the agent's appointment object was stored by the operator with objects put; the 0.9.5 guide states each.
- The approver held the operator role, because 0.9.4 records a person's review of another's work only from an operator; the result revision was a CLI revision signed by the agent's device, not a second agent run.
- doctor on the published release calls itself a development build; worker configure accepted a model the pinned harness could not use.

Acceptance 01M9G70QCMABE7KG4H93FNP9AF pins this result.
Earlier results and attempts: `vericairn work observe TPL-13` (work order 01M80VVQQQX97B3YJ6056D2Q8C).

### FIX-206: The Vericairn home never resolves to a relative path on Windows

Result 01M9H4MS6N8X7QZ1FAJSJWRBV4 (completed), recorded 2026-12-10 23:29 UTC. Merged to release/0.9.5 by PR 526 (merge commit e0cfc6ff38862a7d5d76675de8fcd369280384dd) through the merge queue's full gate on three platforms. The Vericairn home, the machine device inventory and the service installer now refuse an empty or relative application-data or OS profile path and never create a directory inside an estate: they use a valid absolute fallback (XDG paths on Linux and macOS) or refuse with a clear message. Regression tests force the profile lookup empty. The 0.9.5 change note is applied and the reviewed documentation set is frozen again at 087180e4, the new release commit.

Limitations recorded:
- A relative VERICAIRN_HOME set explicitly is still resolved against the current directory (review note); it is followed up in 0.9.6.

Acceptance 01M9H5R6NWRBCM2XDWG85YZWQ5 pins this result.
Earlier results and attempts: `vericairn work observe FIX-206` (work order 01M9GR39DKGWMYGGCASA38D25F).

### FIX-204: A checked push survives a stale remote-tracking ref and a slow presence prompt

Result 01M9NZDHBQBDEZWX4A8J0S4M4K (completed), recorded 2026-12-12 20:34 UTC. Merged to main by pull request 537 (merge commit `85823899cf33ec7324fd56e18651bad445696547`) and backported to release/0.9.5 for the 0.9.6 patch by pull request 543 (commit `36a4d280a108c5757efdc8c0a4ef8dd5a1fefd68`). Checked changes (push, open, merge, observe) and the operator actions that carry them check their deadline only at safe points before an effect is dispatched; a change that keeps reporting progress is never stopped, and one stopped before dispatch records its intent as a known failure that requested no effect and answers, in JSON too, with its operation and next step. Once an effect is dispatched, the provider call and its observation run to their own bounds and their outcome is recorded. An operation that may write no longer stops at a fixed six minutes: its client waits while it progresses; before its first write it stops waiting only after its deadline and then fifteen minutes without progress, saying that nothing was written and that the same command resumes; once it has written it waits up to a two-hour ceiling. The first presence prompt on a device names that device. A push whose registered clone lacks the remote's head of the target is refused with "Fetch first" before the push range is computed, so nothing is pushed on a stale range.

Limitations recorded:
- On 0.9.6 the fetch-first refusal names the target to fetch but not the exact `git -C <clone> fetch <remote> <target>` command, which main gives through CODE-97, for 0.9.7.
- In a long-lived process (Workbench, MCP), an operation abandoned before its first record write can still sign a draft, raising a presence prompt nobody waits for, and write the operator checkpoint outside the write lock (review round 3).
- No test delivers a real Windows console interrupt, and on main the printed fetch command is not exact for a path containing $ or a backtick in PowerShell or % in cmd (review round 3).
- An operation that keeps reporting progress but never commits is bounded neither by the stall limit nor by the ceiling; the review found no such operation in this family.
- A WritePresenceCommandTests fixture failure seen once was not reproduced, and its cause is not established.

Acceptance 01M9P4M9R2KAQF6ZQ8V16GJA49 pins this result.
Earlier results and attempts: `vericairn work observe FIX-204` (work order 01M9NJR95B2CSSAWYD00C0B4A8).

### FIX-212: Read each pinned commit's tree once: an estate check and a record write fit their deadlines

Result 01M9NZJ8VR643VDE1NKEH0YE8V (completed), recorded 2026-12-12 20:36 UTC. Merged to main by pull request 541 (merge commit `1fc34d59185f658a47a4fbd5d2ede9e1438cb7c7`) and backported to release/0.9.5 for the 0.9.6 patch by pull request 543 (commit `79f37407336ed3db26f8747d5c6f2ea7bc21a2b4`). One command, or one request a daemon serves, opens one temporary repository per registered clone, resolves each exact commit and lists its tree once, reads each blob once through one batch process, and keeps each answer for the rest of the operation, keyed by the clone and the commit or object; once the clone's references move during the operation, the next read makes a fresh copy, and nothing is kept past the operation. Every git process an operation starts has ended before its copy is removed; on Windows each joins a job object that ends it with the Vericairn process, and registering a home in the machine's device inventory no longer fails with "Access to the path is denied" when several processes open estates at once.

Limitations recorded:
- A presence-signed write was not measured: that it now leaves the person at least four of its six minutes is to be confirmed at the first signed write on 0.9.6.
- The Windows-only tests have not been shown to fail without the change on Windows, the only platform where they can (review round 4).
- That the home-registry refusal caused the one hung Windows test run is a hypothesis without the daemon's log; the job object is hardening, since the process that outlived that run was a Vericairn daemon, not git.

Acceptance 01M9P4QNGD9QA4ZX7ZMSMBEH1C pins this result.
Earlier results and attempts: `vericairn work observe FIX-212` (work order 01M9NJRQ4HYPXQ8K73PDSQ0HT0).

### FIX-213: bootstrap unpacks a release archive on Windows without unzip

Result 01M9NZMAED5P08P6KXBJCGFVDC (completed), recorded 2026-12-12 20:38 UTC. Merged to main by pull request 540 (merge commit `9d531fc389593464e8d4e77c22d98321133c2d97`) and backported to release/0.9.5 for the 0.9.6 patch by pull request 543 (commit `358bf9fa87daa2264d779e98a1dfe053a8a4d128`). In release mode on Windows, after the same hash check, bootstrap unpacks the release archive with unzip where it is present, otherwise with Windows' System32 tar.exe or Windows PowerShell's Expand-Archive, each resolved by absolute path and given the paths converted with cygpath -w; with no extractor it refuses with exit 2 and leaves no stamp.

Limitations recorded:
- The scope line "the estate's cold-start workflow passes on windows-latest" is not yet shown: it needs a release containing this script and the estate's committed bootstrap refreshed with `vericairn estate bootstrap --force`.
- The real Windows PowerShell Expand-Archive branch runs only as a stand-in in the tests.
- Under MSYS_NO_PATHCONV=1 the final exec still passes a POSIX --estate path; this predates FIX-213 and is outside its scope.
- An existing estate gets the fallback only after it upgrades and refreshes its committed bootstrap.

Acceptance 01M9P4WZXG07PDEF61MT1MNEQB pins this result.
Earlier results and attempts: `vericairn work observe FIX-213` (work order 01M9NJS4VBHHW6DSC5CEFJ30AX).

## Work recorded, not yet accepted

Current results of this period with neither an acceptance of their exact revision nor of their work order's current revision: claims to inspect, not part of what the release is known to contain.

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9GH4X15HW5T4GPY383W8CVC (completed), recorded 2026-12-10 17:48 UTC. 0.9.5's documentation set is assembled, frozen and indexed at Vericairn/vericairn branch work/rel-095-docs-set, head 3a61e127554c6bb2d3e5365fc8d23e3d52b5406e. vericairn-docs prepare kept the reviewed release notes byte for byte with their recorded window, regenerated the references from the Release build of 21289070, compared, froze and indexed all 72 files, added the release index entry and pointed the root llms.txt at the set, with zero warnings. There is no security section: no 0.9.5 work order is under a disclosure hold.

Limitations recorded:
- The set is merged into release/0.9.5 at the release-commit step.

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9H4P8HVCG0J4MAPRW0VEF42 (completed), recorded 2026-12-10 23:30 UTC. 0.9.5's documentation set is prepared and frozen again with FIX-206's change note and its paragraphs in the held guides docs/operator-guide.md and docs/limitations-and-platforms.md (written on work/fix-206; this step owns the held guides), and merged into release/0.9.5 by PR 526 at e0cfc6ff38862a7d5d76675de8fcd369280384dd (set commit 087180e4). vericairn-docs prepare kept the reviewed release notes with their recorded window plus the FIX-206 note, regenerated the references from a Release build of the fix, compared, froze and indexed the set with zero warnings. There is no security section: no 0.9.5 work order is under a disclosure hold. This result supersedes the first attempt's (01M9GH4X15HW5T4GPY383W8CVC), whose set at 3a61e127 no longer matches the release commit.

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9H518GXRCNCQAAWE6GYFMZ0 (completed), recorded 2026-12-10 23:36 UTC. 0.9.5's release commit is e0cfc6ff38862a7d5d76675de8fcd369280384dd on release/0.9.5: PR 526 merged FIX-206 and the frozen documentation set (set commit 087180e4) through the merge queue's full gate on three platforms. The frozen index docs/releases/frozen-sha256.json at that commit covers the 72 files of the 0.9.5 set, whose manifest is the docs-set step's output. The earlier commit ac807213 is superseded and was never released.

Limitations recorded:
- The manifest names build b36db3ce, a pre-rebase commit with the same tree as 35e1c09c that no ref reaches (Reviewer warning); the submission check decides whether it needs regenerating.

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9HEZ9R1TDH11MHJE65NJ41F (completed), recorded 2026-12-11 02:30 UTC. 0.9.5's documentation set is regenerated from a reachable build commit and merged into release/0.9.5 by PR 527 at 25d2771be33462777257db81debd61469dca0ad3 (set commit 842a4127), under decision 01M9HBK4DEW59SWY71A4ZKFZ9A. The second freeze retained build commit b36db3ce, which no ref reaches, and release run 48682333213 failed its documentation comparison. 0.9.5 was never released, so its frozen-index entry was removed and DocsTool prepare ran from a build of e0cfc6ff, the release branch's head: the references, companions and llms files name e0cfc6ff, which is reachable from 25d2771b; the release notes (unchanged, sha256:f9ba47b0) and every guide are byte for byte as the second freeze held them, including FIX-206's paragraphs in the held guides, which this step owns; compare passes with 0 errors and 0 warnings and 72 files are frozen. There is no security section. This result supersedes the second attempt's (01M9H4P8HVCG0J4MAPRW0VEF42).

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9HF2Y5T5WRV7WNQ2NH6PM73 (completed), recorded 2026-12-11 02:32 UTC. 0.9.5's release commit is 25d2771be33462777257db81debd61469dca0ad3 on release/0.9.5: PR 527 merged the regenerated documentation set through the merge queue's full gate on three platforms, on top of e0cfc6ff (FIX-206). The frozen index docs/releases/frozen-sha256.json at that commit covers the 72 files of the 0.9.5 set, whose manifest is the docs-set step's output and retains the reachable build commit e0cfc6ff. The earlier commits e0cfc6ff and ac807213 were never released; release run 48682333213 at e0cfc6ff failed packaging and produced no release.

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9HJZHNQZGHN8547CBXHX43J (completed), recorded 2026-12-11 03:40 UTC. 0.9.5's documentation set names one reachable build commit throughout and is merged into release/0.9.5 by PR 528 at b86e18b82d3ef0945f188fefdd9bafddf9c042d7 (set commit 00a67284), under decision 01M9HBK4DEW59SWY71A4ZKFZ9A. The Reviewer failed the third attempt (review 01M9HFRYG6RRENXFNE9QFVQW2K): the set's README, which preparation keeps, still named b36db3ce. The README now names 25d2771b, and the set was prepared again from a build of 25d2771b, the release branch's head at the time, so the manifest, references, companions, llms files and README all name 25d2771b, which is an ancestor of b86e18b8; a search of the set finds one other commit id outside public history: the maintained prompt-record-reference.md's descriptive "Source commit" line names 7551a873, unchanged since 0.9.4's published set, which no build reads (a limitation below; FIX-208 covers it). The release notes (sha256:f9ba47b0) and every guide are unchanged; compare passes with 0 errors and 0 warnings; 72 files are frozen. There is no security section. This result supersedes the third attempt's (01M9HEZ9R1TDH11MHJE65NJ41F).

Limitations recorded:
- prompt-record-reference.md (a maintained guide, copied byte for byte, and its llms-full.txt copy) names Source commit 7551a8734253f71be1d47f0e07fc002be0321bad, which no ref on GitHub reaches; the line has been the same since 0.9.4's published set and is descriptive provenance only. FIX-208 (0.9.6) makes such ids refused.
- The README's and manifest's generation date, December 10, 2026, is the provenance instant DocsTool retains from the first preparation; the references were last regenerated on December 11, 2026 UTC.

### REL-095: Release 0.9.5: Remote's intervention, notifications and relay, and network MCP, completing M3

Result 01M9HKBWHRZ0DME9CEQX9S2JX0 (completed), recorded 2026-12-11 03:46 UTC. 0.9.5's release commit is b86e18b82d3ef0945f188fefdd9bafddf9c042d7 on release/0.9.5: PR 528 merged the corrected documentation set through the merge queue's full gate on three platforms, on top of 25d2771b and e0cfc6ff (FIX-206). The frozen index docs/releases/frozen-sha256.json at that commit covers the 72 files of the 0.9.5 set, whose manifest is the docs-set step's output and retains the reachable build commit 25d2771b. The earlier commits 25d2771b, e0cfc6ff and ac807213 were never released; release run 48682333213 at e0cfc6ff failed packaging and produced no release.

### DESIGN-96: The first-party estate on Vericairn: the builder's loop on Server, then Cloud

Result 01M9JG6M3PR94NP8FQTGAM5J9C (completed), recorded 2026-12-11 12:10 UTC. DESIGN-96's design is design/first-party-on-vericairn.md in the estate, accepted by the operator's decision 01M99QQKEF7X7S38RRC9HKE9B9 with its proposed questions decided there; it passed its independent review (r3: pass, 4 note, 2 warning) before the decision.

### DESIGN-97: Estate-to-estate notices: one estate's role keeps another informed

Result 01M9JG8F40X3AD5SR5KYZ96AQ1 (completed), recorded 2026-12-11 12:11 UTC. DESIGN-97's design is design/estate-notices.md in the estate, accepted by the operator's decision 01M99QRHE3XA94VNAHVS2GVAXA with its proposed questions decided there; it passed its independent review (r3: pass, 3 note) before the decision.

### DESIGN-98: Release-aware merging: work placed in a later release waits for its line's release commit

Result 01M9JG9WMBRV316VMVPR80DG8W (completed), recorded 2026-12-11 12:12 UTC. DESIGN-98's design is design/release-aware-merging.md in the estate, accepted by the operator's decision 01M9AZ9P8E7D9HFYE9TDAB54PS with its proposed questions decided there; it passed its independent review (r3: pass, 4 note) before the decision.

### DESIGN-99: Vericairn 1.0: its definition, compatibility policy and stabilization cut

Result 01M9JGC2SKY808C5VE3PNN1KFK (completed), recorded 2026-12-11 12:13 UTC. DESIGN-99's design is design/version-1.md in the estate, accepted by the operator's decision 01M9AZA26WXSTJETCQEG3VNGVP with its proposed questions decided there; it passed its independent review (r3: pass, 6 note, 1 warning) before the decision.

### DESIGN-100: Screen-reader behavior for the new Remote and Workbench, screen by screen

Result 01M9JGDJTG1QN5MQSPTMRSDQ5G (completed), recorded 2026-12-11 12:14 UTC. DESIGN-100's design is design/screen-reader-behavior.md in the estate, accepted by the operator's decision 01M9B2N6JCE57JDT56PQXWN314 with its proposed questions decided there; it passed its independent review (r3: pass, 5 note) before the decision.

## Decisions

- **REMOTE-13's TalkBack checks move to 0.9.6 with the new design; DESIGN-100 specifies screen-reader behavior** (2026-12-08 04:22 UTC, decision 01M99Y71QNM38R255KQJ2DQ8K2): The operator took both recommendations: REMOTE-13 moves from REL-095 to REL-096, keeping its 0.9.5 evidence (Android presence signing on November 30, the iPhone pass on December 5, the December 7 pairing and drawer pass) and its remaining real-device and TalkBack checks for the new Remote design; 0.9.5's notes state the Attention-card TalkBack focus defect as a known limitation and claim no TalkBack support beyond the evidence; and DESIGN-100 is recorded in 0.9.6 to specify VoiceOver and TalkBack behavior screen by screen for DESIGN-94's design.
- **DESIGN-98's release-aware merging design is accepted with all five recommendations** (2026-12-08 14:00 UTC, decision 01M9AZ9P8E7D9HFYE9TDAB54PS): The operator accepted design/release-aware-merging.md with all five recommendations of its section 14: release targets bound in the product's record with exact verifications for finality and cut readback; main reopening when the operator signs routing after finality and cut readback; code due earlier than its placement carried by an exact earlier-duty route the operator signs; the host enforcing the gate through a source-bound verdict on heads and merge groups; and builder practices section 9 staying the rule until the controls qualify and the operator signs adoption.
- **DESIGN-99's Vericairn 1.0 design is accepted with all five recommendations** (2026-12-08 14:00 UTC, decision 01M9AZA26WXSTJETCQEG3VNGVP): The operator accepted design/version-1.md with all five recommendations of its section 14: 0.10.1 ships the bridge and carries package design before the cut; record format 3 closes at 1.0.0, later additions come through an opt-in format 4, and 0.9.4 stays the direct upgrade floor; the two standalone host packages retire after migration with the public contract at the process boundary; 1.0.0 requires sections 7 and 10 to 11 with a 90-day overlap for pre-cut estates; and section 3's names, section 13's work and key policy and the release work orders' placements are adopted.
- **DESIGN-100's screen-reader behavior design is accepted with all four recommendations** (2026-12-08 14:59 UTC, decision 01M9B2N6JCE57JDT56PQXWN314): The operator accepted design/screen-reader-behavior.md with all four recommendations of its section 13: the decision review enters on the question heading with the recommendation directly below and no answer selected; desktop reviews follow section 6's in-document path so complete evidence precedes the checkbox and Sign; focus stays put during live feedback with section 7's announcements; and REMOTE-19 and WB-05 are built within the accepted DESIGN-94 builds, which own placement, while REMOTE-13 keeps REL-096 and its checks.
- **The key-family revision body and the DESIGN-98, DESIGN-99 and DESIGN-100 placements are approved as recommended** (2026-12-08 15:32 UTC, decision 01M9B4JFRKDVQ7WF016VA2EW5H): The operator approved the prepared work-key-families revision for their own signature and the recommended placements.
- **The work-key-families policy gains three-digit DESIGN and four-digit REL keys** (2026-12-08 16:02 UTC, decision 01M9B68JYN2VTKM9CGT7M8QB33): The operator approves the exact revision of the work-key-families policy (01M7Y976MBVPG14NYXH48TS76J) that adds a three-digit DESIGN family and a four-digit REL family with the empty, DOCS and LIVING suffixes, as DESIGN-99's accepted design adopts in design/version-1.md §§ 13–14.
- **FIX-162 moves to 0.9.6 until the signed Windows kit is ready** (2026-12-08 17:39 UTC, decision 01M9BBVAAEY5BR5KEHP57F0V7S): The operator deferred FIX-162's real-machine Windows verification to 0.9.6 until the signed kit is done.
- **FIX-162 moves back to 0.9.5** (2026-12-08 23:34 UTC, decision 01M9C04SJ2H94JGQEVZWZFPNSK): The operator moved FIX-162 back into 0.9.5 now that its signed Windows verification passed and was accepted.
- **A 0.9.5 fix lets ChatGPT's connector authorize** (2026-12-09 02:54 UTC, decision 01M9CBJ0NYA3ED9MPQJ3BCVE02): The operator placed a fix in 0.9.5 for the Client ID Metadata Document rule that turns ChatGPT away, and a rerun of the ChatGPT case on the fixed build.
- **FIX-197 widens to Claude Code's loopback redirects** (2026-12-09 03:04 UTC, decision 01M9CC5GDKTVRAHRT3VF3NVCS0): The operator asked the builder to handle the run end to end; the builder widened FIX-197 to the second failure the same run found.
- **A 0.9.5 fix lets several clients share an address on the public MCP endpoint** (2026-12-09 05:19 UTC, decision 01M9CKVDJQGR5TKM40Y39Z89TW): The operator took the recommendation: FIX-198 in 0.9.5 revises the public listener's connection limits and how excess load is refused.
- **FIX-198's scope includes the relay gateway's connection limits** (2026-12-09 13:50 UTC, decision 01M9DH2WWD6QR7ZD2QS6KCEJQP): The operator asked the builder to use its recommendations; FIX-198's path scope adds the standalone relay for its gateway limits and refusal diagnostics.
- **Public MCP endpoint hardening follow-ups go to 0.9.6** (2026-12-09 14:51 UTC, decision 01M9DMKQNQB62DGPHFN4D5Q8WK): The operator asked the builder to use its recommendations; the review follow-ups become MCP-09 in 0.9.6.
- **0.9.5 builds with SDK 10.0.405 and the 10.0.16 runtimes** (2026-12-09 18:48 UTC, decision 01M9E250QDTGCPKKEQP5H78RD7): The operator asked the builder to use its recommendations; FIX-199 moves the build to the December .NET security release.
- **Three continuously running example estates are designed in 0.9.6, built with 0.10.0** (2026-12-09 19:19 UTC, decision 01M9E3YDB2HAF3PXW264EN2TQ0): The operator asked for examples of estates that run continually on Vericairn and took the builder's recommendations: a weekly newsletter first, a self-improving software estate and a monthly reporting digest, simulated in journey tests and guides, live publication optional later.
- **Paper Ruckus is DESIGN-102's intended live case study** (2026-12-09 19:28 UTC, decision 01M9E4EM5YHDEEYX5ESK3ZGH7S): The operator suggested PaperRuckus.com as the live example and took the builder's terms: its own estate runs it, the operator approves every publication, the repository examples stay fictional.
- **The AAA bar is the estate's quality standard; 0.9.5's gate adds three checks** (2026-12-09 19:52 UTC, decision 01M9E5V1CKXM33ERAK9X44WNN0): The operator set the project's AAA quality bar and took the builder's recommendations for applying it, starting with 0.9.5.
- **An estate creation wizard is designed in 0.9.6 as a product capability Cloud presents** (2026-12-09 20:05 UTC, decision 01M9E6JE40E6Z8RJ0TYDTQAMCS): The operator asked for an AI estate setup wizard on Vericairn Cloud and took the builder's recommendations: a product capability Cloud presents first, drafting a plan the person signs.
- **DESIGN-83 includes Cloud's estate services** (2026-12-09 20:45 UTC, decision 01M9E8W60ZESPYY4X312Q6FP49): The operator took the builder's recommendations: Cloud provides what a hosted estate needs (git remote, agent and service key custody, secrets backend, object storage, backups), not general-purpose competing services, and an agent researches what a AAA platform offers.
- **Cloud subscriptions, metering and billing are designed in 0.9.6** (2026-12-09 20:54 UTC, decision 01M9E9CPF4K4WZ2T9QXZ9V9YVR): The operator asked for billable options like Azure's billing and subscriptions and took the builder's recommendations.
- **A living game world is DESIGN-102's second live case study** (2026-12-09 20:55 UTC, decision 01M9E9EE9SNQYCEN5109BQ9KN1): The operator suggested a small online game's AI-enabled living world as a live example and took the builder's terms.
- **Cloud has multiple subscriptions per account and enterprise organizations, with estate authority kept in the estate** (2026-12-09 21:23 UTC, decision 01M9EB17TAGXH0QNXBWKET09JG): The operator asked for multiple subscriptions with billing profiles, budgets, dashboards and resources, and enterprise organizations with users, roles and rights, reviewed by agents; the builder answered with the hierarchy and the boundary between Cloud roles and estate authority.
- **An operator-signed exception to the checked push's secret scan is designed in 0.9.6** (2026-12-10 04:05 UTC, decision 01M9F215GY5F0PCG88XVEB5WG4): The operator asked about an ignore list for the secret scan and agreed to the builder's proposal of an operator-signed, exact, expiring exception record instead.
- **0.9.5 states the Windows public-key logon limit; its errors are fixed in 0.9.6** (2026-12-10 04:10 UTC, decision 01M9F2ACMR3T22QY398EHQFQZQ): The operator took the builder's recommendation: 0.9.5 documents the limit and its workarounds; FIX-200 in 0.9.6 makes the failures diagnosable.
- **Release candidate and publication evidence are bound to the selected destination in 0.9.6** (2026-12-10 04:21 UTC, decision 01M9F2YXQ9MJBT4N9GMJGA1HC9): The operator approved FIX-201 and the reply to issue 524.
- **0.9.5's release runs on its flow, TPL-13 qualifies on an operator-controlled VM, and the builder submits under a release-manager grant** (2026-12-10 12:49 UTC, decision 01M9G01AT6YVNCBNF52SG98YD9): The operator agreed to all five proposals for running 0.9.5's release.
- **Milestone M3 moves to 0.9.6 beside REMOTE-13** (2026-12-10 16:07 UTC, decision 01M9GBAFW2MFB3KJ8Y548PEYBD): The operator chose the builder's recommendation: M3 is re-placed in REL-096 unchanged.
- **Failures met in Vericairn's own operator acts are fixed in 0.9.6** (2026-12-10 16:28 UTC, decision 01M9GCJGEW16P1KNNQYDB22HMY): The operator directed that mistakes made with Vericairn itself be traced to their cause and prevented by changes or documentation.
- **Estate-hosted views for Web, Workbench and Remote are designed in 0.9.6** (2026-12-10 16:55 UTC, decision 01M9GE3RFH7Y1N05QYQJAZCG71): The operator took the builder's recommendations: DESIGN-106 designs estate-hosted views with the lyric caption and alignment editor as its reference case.
- **FIX-201 adds the retired-edition regression case** (2026-12-10 19:24 UTC, decision 01M9GPMKTQHJQMVQPEQY0TRDJQ): The operator took the builder's recommendation: FIX-201's scope adds the retired-edition case from issue 524, and the reply was posted.
- **The Windows home-path regression is fixed in 0.9.5 before its candidate** (2026-12-10 19:49 UTC, decision 01M9GR2K6KJ12B7C40AHXEA8HN): The operator chose to fix the RUN-06 Windows regression in 0.9.5, re-preparing the documentation set and the release commit.
- **The portfolio recreation's eleven missing capabilities are planned in Vericairn** (2026-12-10 21:05 UTC, decision 01M9GWCEHJA10GMJ9NKFGMAFX6): The operator agreed that the eleven needs the portfolio recreation plan found are covered by Vericairn work orders, placed as the plan suggests.
- **Server on the operator's Mac runs as designed, with a runner in the operator's account and Remote for the operator's acts** (2026-12-10 21:36 UTC, decision 01M9GY6A25G9CBJHB776N2RNFA): The operator chose the arrangement: Vericairn Server as designed (its own login-less account, a system service); a runner in the operator's macOS account that uses the desktop resources; Workbench or Web on that Mac when needed; and Remote on the operator's iPhone to monitor, approve and sign.
- **A second Mac joins the plan as a second runner and the restore target** (2026-12-10 21:54 UTC, decision 01M9GZ7FRFEGDSDWXX2RX675G6): The operator has a second Mac (a 2018 Intel Mac mini on macOS Sequoia); it is planned as a second runner and the restore and standby machine.
- **Vericairn's own estate runs on the Mac Server beside the portfolio, with runners shared across estates** (2026-12-10 22:12 UTC, decision 01M9H07F7KPAKDH95C3SK2PTDE): The operator chose to run Vericairn's first-party estate on the same Server and setup as the portfolio, each runner attached to several estates with its resources shared by lease.
- **The first-party estate's host stays undecided; every case is supported** (2026-12-10 22:30 UTC, decision 01M9H18SW5TP9JYC3C30898BD9): The operator chose to keep the first-party estate's host undecided, with the ability to handle hosting on the Mac Server, on a dedicated Linux host the operator owns, or on an Azure Linux VM.
- **The Mozilla Foundation Fellowship letter of intent is cancelled** (2026-12-10 22:57 UTC, decision 01M9H2SPFC4Z6ZBQFR1E3GAZX2): The operator cancelled the Mozilla Foundation Fellowship 2027-28 letter of intent; it is removed from OPS-34 and nothing is submitted.
- **0.9.5's submission reads release/0.9.5 as the product clone's default branch** (2026-12-11 00:11 UTC, decision 01M9H72EKY3829FZBKAR5YBMXK): For 0.9.5's check and submission only, the release manager's registered product clone records origin/release/0.9.5 as its default branch (git remote set-head), so release.default-head compares the release commit with the release line's head; GitHub's default branch stays main, and the clone is restored after the submission.
- **0.9.5's documentation set is regenerated from a reachable build commit** (2026-12-11 01:30 UTC, decision 01M9HBK4DEW59SWY71A4ZKFZ9A): The operator chose to regenerate 0.9.5's documentation set from a build commit on release/0.9.5's history rather than pin the unreachable b36db3ce with a tag; the regenerated set becomes a new release commit, and the docs-set and release-commit steps, their reviews, the document reviews and the submission check run again before 0.9.5 is resubmitted with the failed run reconciled.
- **Release-branch submissions: the self-checkpoint fix joins OPS-36, and 0.9.6 is submitted with its own build** (2026-12-11 01:31 UTC, decision 01M9HBMN7J4F8G1QHQ3V15W2JG): OPS-36 also makes release submit's own release history checkpoint never count against release.clone-dirty, and 0.9.6 is submitted with a command line built from its release commit, so its corrected default-head check covers its own submission.
- **FIX-207 and FIX-208: rerunning a stale step under review, and sets that name only reachable commits** (2026-12-11 02:51 UTC, decision 01M9HG6BX635KDWJ7VBM9FV1M1): Two 0.9.6 fixes from 0.9.5's release flow: FIX-207 lets a step whose input changed be reassigned with its input repinned while a Reviewer assignment names an earlier result; FIX-208 makes preparation, compare and docs check refuse a documentation set that names a commit outside the repository's reachable history, including in hand-kept files.
- **Vericairn as the forge, with estate-native storage and git optional** (2026-12-11 12:28 UTC, decision 01M9JH7SPRY4WX3JDNB2AEQA3R): The operator agreed that Vericairn Server and Cloud should eventually be the forge for software work (repositories, CI/CD, issues, project management, discussions, releases), with GitHub and other hosts optional providers, and that an estate's own state should live in Vericairn-native storage with checkpoints and branches, git becoming an optional replica; one design, DESIGN-112, works this out, placed in 1.1.0.
- **DESIGN-112 keeps the forge modular: a domain-neutral core with the software pack and its providers** (2026-12-11 12:33 UTC, decision 01M9JHFGE9YR8FXJR9HWJY8PAW): DESIGN-112 is revised: the forge is delivered as the software production Domain Pack and its providers over a domain-neutral core, with the shared parts (records, storage, checkpoints and branches, runner leases, conversations, work tracking) usable by every domain's pack.
- **DESIGN-112: forge capabilities are shared across packs where several domains use them** (2026-12-11 12:38 UTC, decision 01M9JHTACJ7WK5FWWT1J0YH7S2): DESIGN-112 is revised again: a capability several domains use, such as git hosting, belongs to no single domain pack; the design gives each capability its home (core, a shared pack or capability, a domain pack, or a provider) and the packs that use it, and recommends how packs share one.
- **Memory-backed ephemeral workspaces become a machine resource in DESIGN-108** (2026-12-11 14:32 UTC, decision 01M9JR98Z795EG8MTQ5PJBHCDA): DESIGN-108 also designs an ephemeral, memory-backed workspace storage class for the worker and Server's runners, created and removed by the runtime per platform within a per-machine memory budget, holding only disposable run state; signed records and unlanded state stay on durable storage.
- **Uncertain checked changes: FIX-204 revised, FIX-209 recorded, CODE-90 revised** (2026-12-11 14:42 UTC, decision 01M9JRWET1HRMXKNP3FBAGZBDE): From the investigation of uncertain pushes: FIX-204 is revised so a deadline never abandons an operation mid-flight and every expiry returns a recorded outcome; FIX-209 settles an intent whose attempt ended before dispatch by observation; CODE-90 bounds a checked change's estate re-reads; the builder fixes builder-tools' flow.
- **The Cloud designs' core questions: private results split by domain, verifier-anchored enrollment, free exit, bounded services, recovery-key loss, independent scan checks, view review** (2026-12-11 15:20 UTC, decision 01M9JV2256EDE4810CVRX6XPB5): The operator chose option A for each of the seven questions: private Cloud results on a Vericairn.net console and the commercial account on Vericairn.com, so closing Cloud touches neither Vericairn.com nor Vericairn.org; the activation verifier runs the payer's own enrollment; exit stays free while the wizard's start record needs a presence device; the root operator declares and bounds each service, credential changes needing the root's presence signature; the trust key signs a recovery-key loss notice; scan exceptions wait for checks independent of the reporter; contributed views keep the remind binding and independent review. Cloud's addresses move to Vericairn.net.
- **FIX-210 (publication observed only by the act's holder) and FIX-211 (a relative Vericairn home is refused)** (2026-12-11 15:20 UTC, decision 01M9JV2VH6KNE4M03KNT2K1BVF): Two 0.9.6 fixes: FIX-210, release observe records a publication only for the holder of the reserved act publish where a flow reserves it, and tells anyone else who must run it; FIX-211, a relative VERICAIRN_HOME is refused before anything is written, so no state folder or key lands inside a checkout. 0.9.5's publish step is closed with a reason at the goal's acceptance.
- **American English wherever the estate controls the spelling** (2026-12-11 15:47 UTC, decision 01M9JWKYYJJ99A9X3NN5V3SFGM): Everything the estate and its builder write uses American English from December 11, 2026: records, designs, guides, product strings, comments, commit messages and site copy. DOCS-91 sweeps the maintained text the estate controls and adds the checks; frozen published sets, signed records, quotations, others' names and external protocol values keep their spelling, and published names change only behind an alias.
- **DESIGN-116: the estate change wizard, the change entry of the estate wizard** (2026-12-11 15:49 UTC, decision 01M9JWPJ6RS9XSKF3943EBZT8M): The operator agreed to design an estate change wizard: the change entry of the estate wizard, which turns a person's or the advisor's intent to reshape a running estate into an exact, reviewed plan of record changes, applied after a checkpoint and reversible, with Domain Packs contributing their own change steps.
- **vericairn.net shows a holding page that promises nothing** (2026-12-11 15:59 UTC, decision 01M9JX8XWBTR84FCYY4MT7CYRS): Revising decision 01M8N5Q8GR1MS3B1JM6XT3962B: vericairn.net serves a holding page with the approved exact text, on the other sites' template and headers, deployed by the builder to a free Static Web App with the zone's apex alias and www CNAME; the page states only that Vericairn Cloud is planned and not available yet. The stray mcp-test record is removed by the operator, who holds the zone's delete lock.
- **The vericairn.net holding page is excepted from the earlier vericairn.net limits** (2026-12-11 16:03 UTC, decision 01M9JXHHV2230CXK2W3VM6DWGE): The operator's approval of the holding page (decision 01M9JX8XWBTR84FCYY4MT7CYRS) also lifts, for that holding page and its exact approved text only, decision 01M8N1C4XZ6M6P25A9JK2D2ZFD's 'any site on vericairn.net before DESIGN-77 confirms it' and its operator-deployment rule, and extends decision 01M8N645DPD0XMM7YFERYFGV6Y's builder deployment to it; any other site or text on vericairn.net still waits for DESIGN-77 and the operator.
- **A Mac's own Secure Enclave key does not sign a wizard start; Mac owners use another admitted presence device** (2026-12-11 18:02 UTC, decision 01M9K4ADRGMHYNM6QQ9VAN4QCM): A macOS owner whose only presence device is the Mac also signs DESIGN-103's wizard start on another admitted presence device: a phone with Remote, or later a qualified hardware key. The Mac's Secure Enclave key does not qualify, because it sits on the machine the start must be proved outside of.
- **0.9.5's announcement, X post and case-study chapter approved as written** (2026-12-11 18:04 UTC, decision 01M9K4EMFMNNM1ESNJ95C34JRA): The operator approved the exact text of 0.9.5's Discussions announcement, X post and public chapter as written (hashes: discussion.md sha256:6341fd4f81a96da242d559d0a5c057311d353a74458c221b16dbf8bbc2b5091c;x-post.md sha256:7d84bd86cdf4e89bcb1ba67d70bba3806f2c7a2c1b7b9986abbeec11c9a103ef;public-edition.md sha256:7aaf2f8d36455be069303e41c577910b181bc8d82613e872a8f68a5875c62446;chapter.md sha256:3265d249a4e6b4ec41269868c04787937b1b5167b259d1a48b7051e585ca52db), kept the coding-agent harness names in both chapters and kept full decision titles in the private chapter.
- **iPhone-only owners hold and Q1 stays; a qualified hardware presence key becomes the route for both** (2026-12-11 18:19 UTC, decision 01M9K595DGF7PET71WK9NEE38Q): At launch an owner whose only phone is an iPhone holds for wizard starts and for post-claim setup acts on hosted and Server routes, and a one-computer Cloud owner needs a separately controlled device beyond the phone holding Remote's keys, as Q1 says. Qualifying a hardware presence key, attested as signing from a separate device, becomes placed work: it gives iPhone-only owners a route and frees the phone to serve as Q1's separately controlled device.
- **Land records/close-095 outside the checked flow; FIX-212, caching the runtime's tree reads, is 0.9.6's top priority** (2026-12-11 19:21 UTC, decision 01M9K8V4JBH0Z1NEAJE6VV89NT): Because a presence-signed write cannot finish inside 0.9.5's six-minute effect deadline on this estate, the operator reviews and pushes the batch records/close-095 outside the checked flow, past the exposure stop, with the estate's CI passing before it merges; the stopped push intent 01M9K5C1NT8QQCD4K33SR153RK and its request stay recorded and are canceled with a reason once a fixed build signs reliably. FIX-212 starts now, ahead of the queued builds: the runtime reads each pinned commit's tree once and caches it, so a check and a write on an estate of this size finish well inside their deadlines.
- **Every mistake becomes a lesson in its strongest form; DESIGN-117 designs lessons surfaced at the moment of action and the path to an operated, unmanned estate** (2026-12-11 22:04 UTC, decision 01M9KJ6P7DH2BZP13X6Z2A13B2): Every mistake the estate makes is entered in the lessons register (data/vericairn/working/0.9.6/build/lessons-register.md until DESIGN-117's builds) with its trigger, rule, current form and target form, in the strongest form it can take: a guard in the product, a guard in the builder's tools, a lesson record surfaced at the moment of action, or prose. The goal is never the same mistake twice. builder-tools gains a wait helper and an intent-order check (pull request 29). DESIGN-117 designs lessons as records surfaced at the moment of action, and the builder's path to operating the estate under delegated grants and running unmanned.
- **The patch ships as 0.9.6 from release/0.9.5 with FIX-204, FIX-212 and FIX-213; the feature release becomes 0.9.7** (2026-12-12 16:35 UTC, decision 01M9NHQC17GF4SXEE0AD4YERQV): Vericairn 0.9.6 is a patch release cut from release/0.9.5 carrying FIX-204, FIX-212 and FIX-213, through a small release flow and the estate's upgrade; the feature release planned as 0.9.6 becomes 0.9.7.
- **Land the operator's rendered reviews and acceptances of FIX-204, FIX-212 and FIX-213 outside the checked flow** (2026-12-12 22:11 UTC, decision 01M9P4ZYRRCMHWX5ASCPKGE7W0): The operator's three rendered reviews and three acceptances of the 0.9.6 patch's fixes land on main by the operator's own push outside the checked flow, as the grant did under decision 01M9K8V4JBH0Z1NEAJE6VV89NT.

## Work orders opened or revised

- **PROC-24** (ordinary): First-party builder flow (work order 01M99YZ4RTN4DM2WH3KJXBK84K) (revised; replaces 01M99YYT6TAZ0JTJVTSSX8N60M).
- **TPL-15** (ordinary): Person steps and outside exchange (work order 01M99YZWQBCCPFW61BADVBY3AE) (revised; replaces 01M99YZJFE3EDSAWHDV5QXQB86).
- **CI-16** (ordinary): Carry dependency changes (work order 01M99Z0KGFE2ZZNHZ7JSDGV68H) (revised; replaces 01M99Z095XP9TMD6XQFMEBH3P1).
- **CRED-02** (ordinary): First-party account custody and admission (work order 01M99Z1E5KY25HGQ4EHSV8JV4J) (revised; replaces 01M99Z0ZY7HTRG96AZRTJ7982B).
- **ID-21** (ordinary): Internal Pro evidence (work order 01M99Z2CNM6Q7X0A8KH8ZCG488) (revised; replaces 01M99Z22BJQXT33GVH9JW9TRZ7).
- **OPS-42** (ordinary): Qualify and move the first-party estate (work order 01M99Z33VEQB772VVZBE4AKGGT) (revised; replaces 01M99Z2S29W98KEX5W8EF18ZHQ).
- **WATCH-08** (ordinary): First-party status while away (work order 01M99Z3TSGT44DAR8XA7MMFY50) (revised; replaces 01M99Z3GCFD79KGVV569P63SDT).
- **ID-20** (ordinary): Relationship and trust (work order 01M9AVYPKQ1CJB8RFBYY3X0FDF) (revised; replaces 01M9AVYCQYQ7PWNHPGYZH1VKJY).
- **CODE-125** (ordinary): Verified notices and Server polling (work order 01M9AVZD7JXPPVPPAKK1E714A6) (revised; replaces 01M9AVZ3CW25JRSRB6J12HD78P).
- **CODE-126** (ordinary): Intake and local work (work order 01M9AW02WXBX1VSN83NQSTC7BP) (revised; replaces 01M9AVZS38QBD1PS286BB2CZJ4).
- **REMOTE-18** (ordinary): Separate runtimes (work order 01M9AW0RXSESD9Y9Y43JEEM7MK) (revised; replaces 01M9AW0ERJX5C4GVY2T5X34H33).
- **OPS-43** (ordinary): Cloud and move-out (work order 01M9AW1F1R737XEQQS1MANFKBV) (revised; replaces 01M9AW14ZB7TG0F2CATZ1VW2KT).
- **DOCS-67** (ordinary): Notice design and operator guides (work order 01M9AW24YCBTGRH14G40NA27ST) (revised; replaces 01M9AW1V2GXZMBQ9YNV2YEJBWY).
- **REL-0100** (ordinary): Release 0.10.0: continuous operation and M4 (work order 01M9B6DM8EJCVRPW0B2D4XAEC2) (revised; replaces 01M9B6D986VG32QRSTCCVTAD2P).
- **REL-0101** (ordinary): Release 0.10.1: the migration bridge before stabilization (work order 01M9B6ECWWHCSAAXB70TWYARJA) (revised; replaces 01M9B6E1WX2YTWEZNAX6FFVCYH).
- **REL-1000** (ordinary): Release 1.0.0: the first stable cut (work order 01M9B6F5HRWQRQTEX0DKAT4TM6) (revised; replaces 01M9B6ETFHBY64BMEZ5KPCSA1F).
- **REL-1010** (ordinary): Release 1.1.0: opt-in format 4 and the first creator packages (work order 01M9B6FY35PQ4K7YGB95QX9M6Y) (revised; replaces 01M9B6FJT62989ARW3T9QMMZGT).
- **REL-1020** (ordinary): Release 1.2.0: music, shared media and the second Foundry and web groups (work order 01M9B6GPET3F5EWYZ5N1MZ5CJP) (revised; replaces 01M9B6GB9KBTZCC6425Y89D3NE).
- **REL-1030** (ordinary): Release 1.3.0: creator merchandise and comics (work order 01M9B6HF78X409GG7H45AWP1M8) (revised; replaces 01M9B6H40W9NAY724222WCG7PW).
- **REL-1040** (ordinary): Release 1.4.0: books and dependent music and merchandise slices (work order 01M9B6J866EWTM65H66MS86YPK) (revised; replaces 01M9B6HWYEN7EEKW352QXA72PW).
- **REL-1050** (ordinary): Release 1.5.0: books and comics slice 2 and M5 (work order 01M9B6K0D0EZDVBVCRMGCKED2X) (revised; replaces 01M9B6JNDDVWKB188S3FJMGJEM).
- **DOCS-69** (ordinary): Align the stabilization plan (work order 01M9B6KDTSB69T999520E5NZ1H) (revised; replaces 01M9B3PCXT84CX4TAQKCABACTX, 01M9B3PS0Q6EB9N5SC5JGVPEZ2).
- **CODE-130** (ordinary): Isolate the Server host and build the bridge (work order 01M9B6KV7THGVCAB0J1G7RH0T4) (revised; replaces 01M9B3SQZVC7GSQGPQB36SDD5T, 01M9B3T4AP8ANHG8QCK8WMM8H9).
- **DIST-29** (ordinary): Qualify packages (work order 01M9B6M8F7N6A88QWPYQ7XHT62) (revised; replaces 01M9B3Q7J0HXF6BWCXPP7GVKGS, 01M9B3QKQKJ3N0JWCSE173A6DJ).
- **CI-18** (ordinary): Enforce the compatibility baseline (work order 01M9B6MNY9PR53AZF7PWHQK142) (revised; replaces 01M9B3R29Q7FEGE0YCH6C10V42, 01M9B3REK9725Y3YQH35CRDAF7).
- **CODE-129** (ordinary): Split the estate service (work order 01M9B6N37GH1CB9MA01VN8NF67) (revised; replaces 01M9B3RX4YNJR50B7YZDCYTN40, 01M9B3S9BR3N51KMA9H3D6MV2A).
- **CODE-131** (ordinary): Retire pre-stable paths (work order 01M9B6NGC7RHYH97HYS6RDSPMK) (revised; replaces 01M9B3TJXJH6HEHD77CAT9ZXN6, 01M9B3TZEF26698J7PBRCB5DV4).
- **OPS-45** (ordinary): Rehearse the cut (work order 01M9B6NXHT4R1K3PSBK0JBVZ77) (revised; replaces 01M9B3VE0H1T4M39NWZ3FARJ8R, 01M9B3VT76JF86C895F5HFE4SB).
- **DOCS-70** (ordinary): Prepare release guides (work order 01M9B6PB29YAF0ECZ2C0YGKX30) (revised; replaces 01M9B3W8P1JW7V3ZFTMPVYKKQN, 01M9B3WN3MMTDNE32QKFWSZ2GS).
- **DESIGN-101** (ordinary): Design opt-in format 4 (work order 01M9B6PRRRKKXJ283PMH2P3RQ7) (revised; replaces 01M9B3X3N6SJZAPQJJVQDQZE8X, 01M9B3XFWHASBVCCVNDZ1PYDSX).
- **FIX-162** (ordinary): A held fix verified on a real Windows machine (work order 01M9C055DK2YSWZHWDS4HRN7A0) (revised; replaces 01M80WQV7DG8DPG5Z0TE43FJ17, 01M80WRDFFS99M54780FQFTEGE, 01M9BBVVWZDH6H7BH63RRNAF9Z).
- **FIX-197** (ordinary): ChatGPT's and Claude Code's connectors authorize with their client metadata documents (work order 01M9CC5VNWCVQ1TN45ECVRCDTW) (revised; replaces 01M9CBJHFF52WF93BYQER99AVW, 01M9CBK28106K90P7RWGSBWYG8).
- **FIX-198** (ordinary): Several clients can share an address on the public MCP endpoint (work order 01M9DH37DM5R001BGXX0BYBJWW) (revised; replaces 01M9CKYKWBFPP8WSHBY7CJJY6S, 01M9CM0WM4FCBD8KC1ZDBEQGR9).
- **FIX-199** (ordinary): Build with SDK 10.0.405 and runtime 10.0.16 (work order 01M9E2JQJMJQB0V54P8QR8KCQK) (revised; replaces 01M9E25AKGKYD8S65DCYHACYGE, 01M9E25MCHQZW59PN5RGAHX3M6).
- **OPS-52** (ordinary): An independent walkthrough of 0.9.5's guides from a clean environment (work order 01M9E5WMAG492E1M1BKENEE7PP) (revised; replaces 01M9E5W8K7HQ8BX1HN0AQYXV7D).
- **OPS-53** (ordinary): A backup-and-restore drill on 0.9.5's candidate (work order 01M9E5XEBVA8GYPJYTJQNXV9RX) (revised; replaces 01M9E5X2DYGRQFR6BCWPV8XA50).
- **DOCS-79** (ordinary): 0.9.5's known limitations stated against the AAA bar (work order 01M9E5Y8R05N1KH0BR4MGVHJGR) (revised; replaces 01M9E5XWNRF875B44RGBCT6MB7).
- **FIX-206** (ordinary): The Vericairn home never resolves to a relative path on Windows (work order 01M9GR39DKGWMYGGCASA38D25F) (revised; replaces 01M9GR2YA26ATWATSGKJ8MRCJN).
- **CODE-173** (ordinary): Adoption build: a pinned source inventory, an identity map and a resumable plan (work order 01M9GWNBSADZDYP54PY1XHHKQJ) (revised; replaces 01M9GWGQV9XZGDCW9HHJD3WJ9M).
- **DESIGN-107** (ordinary): Platform routes for a venture portfolio's destinations (work order 01M9GWXXXEV90C26A751691Z4Y) (revised; replaces 01M9GWV5ETDWVQC1120QNZC09J).
- **DESIGN-109** (ordinary): Coverage for the rights holder's own venture estates before `M8` (work order 01M9GX09A5267QNJMZX5TCCE0M) (revised; replaces 01M9GWZXYE7TWE4FEZ0NTVPFZF).
- **DESIGN-111** (ordinary): Requests and receipts between paired estates (work order 01M9GX1THHJW79664T260W002W) (revised; replaces 01M9GX1FCS923ENZQ04QA8864F).
- **CODE-174** (ordinary): The portfolio view's build (work order 01M9GX2KHE03AD8AWF7AH0J44E) (revised; replaces 01M9GX283R39T7R5C9N5WP7YVY).
- **TPL-20** (ordinary): A mobile game estate starter (work order 01M9GX3D6TY90XTR52G7VR2T6B) (revised; replaces 01M9GX31R63XSW6EPH7WGJ5KQP).
- **DIST-33** (ordinary): Store destinations as observed publications (work order 01M9GX46T1QK67H99GEDSCKN94) (revised; replaces 01M9GX3V6BX5DXJGN0YG914WCQ).
- **REMOTE-20** (ordinary): Media in decisions on Remote (work order 01M9GX50582J3YJB6SXV9X847E) (revised; replaces 01M9GX4MVJRQJGTSR0KECWDW2D).
- **DESIGN-110** (ordinary): One operating session for several hosted estates (work order 01M9H09FHXPRXDM4P000JFGHSX) (revised; replaces 01M9GX0PT2T82C5R61HERZAWQB, 01M9GX11XC9K7062MQADRYT8CQ).
- **OPS-60** (ordinary): Server on a personal Mac, with runs in the owner's desktop session (work order 01M9H19B8GRQTRWKP8Q0N6RX1H) (revised; replaces 01M9GWYD42TGXH50PKDSFGPNCF, 01M9GWYRAD7EC8XBXK67EFJ61V, 01M9GY6NC8ZKC3SGQFQH6WQC5G, 01M9GZ81EREHCGAPER7V1EJR2H, 01M9H07WT9VCTTZEWNCDZYGF3E).
- **DESIGN-112** (ordinary): Vericairn as the forge: the software pack and its providers over a domain-neutral core, on Server and Cloud, with estate-native storage and git optional (work order 01M9JHTQ19XJ9ZYWPVQ0KBMMY8) (revised; replaces 01M9JHC9PQ4JJ85KKB45ZYMNB5, 01M9JHD7VH50K7KG8THHNZYAHT, 01M9JHGHMRKQ7Y949CFTNGAGYT).
- **DESIGN-108** (ordinary): Exclusive machine resources across estates on one Server (work order 01M9JRETM4GDZWVNJ0G3VYR82E) (revised; replaces 01M9GWZ5CR5D3YWZNVMV2RVGKM, 01M9GWZGGCT9RSPFYPPN93VGVT, 01M9GZ8KSC8PDHKVDDJRH6Z4DH, 01M9H08WHD7YSQSRZ5APCBND2A, 01M9H19Z2ZVXZQZGH6K3VKTM21).
- **DESIGN-116** (ordinary): The estate change wizard: reshaping a running estate as a reviewed, reversible plan (work order 01M9JWQE0XCTSN48B8SBE8NQPN) (revised; replaces 01M9JWQ13S9425RTWZKXY9S3JK).
- **REL-097** (ordinary): Release 0.9.7: conversation intake, advisories, outbound reports and the server host (work order 01M9NJKF2V47R3VYK3G1KA43QZ) (revised; replaces 01M9NJHA36DJZG449X5DRGTH2P).
- **CODE-25** (ordinary): Conversation contract, subscriptions and observations (work order 01M9NJNXXR57HTWGMDPSWZAG8J) (revised; replaces 01M6CTAM4DXV9XQGB5JTBT0RMM, 01M6CTGY62TF21DAGTK34EQXWE, 01M7AT0QHZ0QQZXP83CQFM87TR).
- **CODE-26** (ordinary): The GitHub provider reads conversations (work order 01M9NJNXXR57HTWGMDPSWZAG8K) (revised; replaces 01M6CTB332WV28NY3VZ0GQ4F1D, 01M6CTHF5ZEMSDEY25GTFGB9RR, 01M7AT15WPBBZ275VFK1490NKV).
- **ID-10** (ordinary): The estate's GitHub App (work order 01M9NJNXXR57HTWGMDPSWZAG8M) (revised; replaces 01M6CTAVMGJP51QPEM6RJYV3AC, 01M6CTH6S02WAE4PCBZKYBSR2C, 01M7AT229NCP22B3PZB6E7ZQ2V).
- **DOCS-19** (ordinary): Conversation intake guides (work order 01M9NJNXXR57HTWGMDPSWZAG8N) (revised; replaces 01M6CTBSN19X0XGQN26B6G9ASD, 01M6CTJ8EX5SFJTRHYZWASV1J8, 01M7AT2YTQQHKNPN0D3X70ZKJK).
- **CODE-67** (ordinary): Advisory drafts (work order 01M9NJNXXR57HTWGMDPSWZAG8P) (revised; replaces 01M6T9R24EN78MYRT1P6N5VTDY, 01M6T9VJ7VYDB5M0Z5WFEEK70T, 01M7AT3CYKFV9PEZ25B85A99WB).
- **CODE-69** (ordinary): Advisory sources and the bill-of-materials check (work order 01M9NJNXXR57HTWGMDPSWZAG8Q) (revised; replaces 01M6T9RKG78AMEPJPQA5VW19WP, 01M6T9W6KECG5V594D5MMDMMA5, 01M7AT494WY4DAZXWB74Z5JJRA).
- **PROC-17** (ordinary): The advisory flow (work order 01M9NJNXXR57HTWGMDPSWZAG8R) (revised; replaces 01M6T9RW6G71WYCFGKBQ4JQHDH, 01M6T9WGR32PHHGBXE2Y1NCA6S, 01M7AT4QJ8GAGZWQGXHFPBWACA).
- **POLICY-07** (ordinary): The bom-advisories policy kind (work order 01M9NJNXXR57HTWGMDPSWZAG8S) (revised; replaces 01M6T9SDM0JJ6480QQ68GA4P0W, 01M6T9X53HZ9MPJTZ5D3V6X5S5, 01M7AT5MCVS7JBZNEPA72ZDG2G).
- **DOCS-31** (ordinary): Advisory guides (work order 01M9NJNXXR57HTWGMDPSWZAG8T) (revised; replaces 01M6T9SPAPP2M380K1TQ4Y4R21, 01M6T9XFCC88JRRFEQHXZQ6265, 01M7AT62JZ32ZW0BJBPCRWE73R).
- **CODE-48** (ordinary): Outbound reports and follows (work order 01M9NJNXXR57HTWGMDPSWZAG8V) (revised; replaces 01M6HD1RHGQDJQ3QMDY3WB9QBZ, 01M6HD3H0KBSZANGSZXY3E1ZPY, 01M7AT6GRED6GVT3V052ZMTS12).
- **CODE-49** (ordinary): The carrying release (work order 01M9NJNXXR57HTWGMDPSWZAG8W) (revised; replaces 01M6HD20R470J7KC959ZK4BH78, 01M6HD3SCNHRJPFG62X73A90YH, 01M7AT6Z47PNNY2J7Q4MK78FZ9).
- **OPS-12** (ordinary): Filing and embargoes under recorded authority (work order 01M9NJNXXR57HTWGMDPSWZAG8X) (revised; replaces 01M6HD2GHX45QJ92QYNVEJ3639, 01M6HD4AC1BWW3XCG2YCEA722J, 01M7AT7VPRQJGZ366ZX87NE8WY).
- **POLICY-06** (ordinary): Staleness version 3: a fix awaiting verification (work order 01M9NJNXXR57HTWGMDPSWZAG8Y) (revised; replaces 01M6HD2RRGP6MHXJNJ0RESAQ8X, 01M6HD4KC01VTCMP5VW4EKRFP2, 01M7AT89VAT3TFCWZ3DF9YC3M1).
- **DOCS-24** (ordinary): Outbound report guides (work order 01M9NJNXXR57HTWGMDPSWZAG8Z) (revised; replaces 01M6HD30MK9PWSYBPN090TGXBF, 01M6HD4VSK093DNH4JBKH178CJ, 01M7AT8R5Y2PW9KFMKH02KR43A).
- **CODE-54** (ordinary): The server host (work order 01M9NJNXXR57HTWGMDPSWZAG90) (revised; replaces 01M6HWC0HDW7D53P92QK01PW6Y, 01M6HWQ3ZA11HFA03QRNRSRVEV, 01M7AT96C8ZJT6QESHCF2ZEK7F).
- **CODE-55** (ordinary): Clients of a server (work order 01M9NJNXXR57HTWGMDPSWZAG91) (revised; replaces 01M6HWCFXW65EHCTBTM648BWS1, 01M6HXTWJFPS6C3JQ85K2MSATW, 01M7AT9MQBPY91ZKM7H26ZCBNF).
- **ID-08** (ordinary): Writes without a human key on the host (work order 01M9NJNXXR57HTWGMDPSWZAG92) (revised; replaces 01M6C93TCK2QBX9J0C4JD3KJS8, 01M6C95YD3V01WXEQK90G6VZH5, 01M6HYHQVDBJSE77SFTXRCDWYN, 01M7ATA2P3H1XWWQ1GA6EYQ7EH).
- **ID-12** (ordinary): Authority on a server (work order 01M9NJNXXR57HTWGMDPSWZAG93) (revised; replaces 01M6HWC5PPCSPK14D0K4P2MRH7, 01M6HX1ACMGHP7BP2VB0877F3G, 01M7ATAGYEY6EC6Z0DKJVWS13M).
- **ESTATE-04** (ordinary): Hosting and sync (work order 01M9NJNXXR57HTWGMDPSWZAG94) (revised; replaces 01M6HWCASJ1FV4J9WX2A5VCWPY, 01M6HXEM7YT8HP5VT2DJ6EJ6J5, 01M7ATAZ9DM4FGQ3AP9QYYAWDM).
- **DESIGN-51** (ordinary): Reporting clocks on security reports under the EU Cyber Resilience Act (work order 01M9NJNXXR57HTWGMDPSWZAG95) (revised; replaces 01M7BG3P5524S37AJEWEYVNCQ3, 01M7BG4YA868CG01H3FMTSR8V2).
- **CODE-83** (ordinary): Dependency changes in a result are judged before acceptance (work order 01M9NJNXXR57HTWGMDPSWZAG96) (revised; replaces 01M7DGZ75Q152JP9C8WC5WGBDS, 01M7DGZM5BXT1XT81351E6R11W).
- **OPS-10** (ordinary): Replies under recorded authority (work order 01M9NJNXXR57HTWGMDPSWZAG97) (revised; replaces 01M6CTBJ2SBCDE83K8G5724BT4, 01M6CTJ07F6MJED5CHXMY3FBV2, 01M7AT2GJJ8K6TGP4R8TVVM6EM, 01M7J9QQ4VWCDQCN97176KAR3P).
- **CODE-68** (ordinary): The GitHub provider's advisory operations (work order 01M9NJNXXR57HTWGMDPSWZAG98) (revised; replaces 01M6T9RATZ246NK1RV88Y1F266, 01M6T9VWFEKV7M6HP4BJFGN01M, 01M7AT3TZX1XE70WPWVEK2GY6V, 01M7J9R82PWYBKDQ813BWBJRC6).
- **OPS-15** (ordinary): Advisories under recorded authority and embargo (work order 01M9NJNXXR57HTWGMDPSWZAG99) (revised; replaces 01M6T9S502S9Q4AFZWKF46PA2P, 01M6T9WTTWASECAPQPJYF3MQXQ, 01M7AT5639H0KE99H8F4NN6ZKV, 01M7J9RRVNFSPND21DTRCW797N).
- **PROC-13** (ordinary): The outbound report flow (work order 01M9NJNXXR57HTWGMDPSWZAG9A) (revised; replaces 01M6HD28NC4HZNXHW1KHYVNBDA, 01M6HD41VAK5B8S8WCNJKWY0A9, 01M7AT7DDKM2E9H8C34SVSHWB8, 01M7J9S9P1XGD4Z573DBMVWM3P).
- **CODE-27** (ordinary): Triage (work order 01M9NJNXXR57HTWGMDPSWZAG9B) (revised; replaces 01M6CTBAJJQY87QWZVW002JNH5, 01M6CTHQQD2WRN9H5WCTWDKHR4, 01M76DTSJ7VH46603BW56T8TJV, 01M7AT1KZQVM0QCE30WKCWYXZM, 01M7J9WEPKF3K2HVXRPZKAW0KB).
- **ID-18** (ordinary): Read-only tokens for triage runs (work order 01M9NJNXXR57HTWGMDPSWZAG9C) (revised; replaces 01M7J9JV7Y74JGKTB4RHEH4K66, 01M7J9K8XVP76FTJR32P1701G8, 01M7JCA2X4PR75E2ASABZWTC2Y).
- **CODE-95** (ordinary): A warm runtime on first use, behind a setting (work order 01M9NJNXXR57HTWGMDPSWZAG9D) (revised; replaces 01M7NCB55Y29QHMEAACQRNDVRV, 01M7NCBPDBSDE9KJ1SB31P18XB).
- **DESIGN-68** (ordinary): The orchestration graph: every flow and run as a navigable graph (work order 01M9NJNXXR57HTWGMDPSWZAG9E) (revised; replaces 01M7ZQC7YX9WX43Q000964JKCV, 01M7ZQCS0RHA5HR05GM3Z9K985).
- **DESIGN-70** (ordinary): Typed hand-off data with pack-defined viewers and editors on every surface (work order 01M9NJNXXR57HTWGMDPSWZAG9F) (revised; replaces 01M7ZTS9NBP7KBN820VPNEDJ49, 01M7ZTSYY1F2SVBNZK76F4PB3Q).
- **DESIGN-73** (ordinary): The web client: Vericairn in the browser (work order 01M9NJNXXR57HTWGMDPSWZAG9G) (revised; replaces 01M7ZXC7MD10R834B4NSSFG8RK, 01M7ZXCWH7C92KBF9KJ8CFX1QJ, 01M82YQEM3VYZKN7R3SFZ2F3Z5).
- **OPS-31** (ordinary): The first-party release flow requires each example's live run and records its upgrade, and the live leg runs (work order 01M9NJNXXR57HTWGMDPSWZAG9H) (revised; replaces 01M8327AH3ARV0C84FNHEQTFZE, 01M8327Y4T4EMREBVQCVF8ENQ9).
- **OPS-32** (ordinary): The examples' runner, presence keys, repositories and push check (work order 01M9NJNXXR57HTWGMDPSWZAG9J) (revised; replaces 01M8328R0CS0ZMHEE0KS4RWCN3, 01M8329BEJ9T67QARMHMZK5RM2).
- **DOCS-50** (ordinary): E2's journey and guide (work order 01M9NJNXXR57HTWGMDPSWZAG9K) (revised; replaces 01M832A5A637V4CY0YBJ9888V5, 01M832ARJNPBB0JJAYT996FV7H).
- **DOCS-52** (ordinary): E4's journey and guide, people-only (work order 01M9NJNXXR57HTWGMDPSWZAG9M) (revised; replaces 01M832BJJ7RQG0MY08VD2700S1, 01M832C5SGY2B5E6FYMNHZ4RJ6).
- **DOCS-57** (ordinary): The publication run of E4: Remote pairing, people-only (work order 01M9NJNXXR57HTWGMDPSWZAG9N) (revised; replaces 01M832CZN7WA8VV61SEEP26C77, 01M832DJZV39Y9PDFD98K54362).
- **DIST-21** (ordinary): Signed, notarized installers and a Workbench application (work order 01M9NJNXXR57HTWGMDPSWZAG9P) (revised; replaces 01M6J3DBJYFZDCPA9MJQGFAT1Q, 01M6J4C2073DA8EVRXMFV243BN, 01M75W1XWCATMDR1HWCV7ED9XJ, 01M7ASTG9JREWPPRZ09G681C3C, 01M7GWG6ETEPY3HYQCFHZWJB9E, 01M7H0H523M4HS3Q874EQF8JER, 01M7K6NYD0EV2X2AEEXFW6N34V, 01M8D5WZ8BSV3BD8A1QBSWXF6S, 01M8D5X9Y0HSV26P9Q1TGZQPQ5).
- **FIX-176** (ordinary): A flow's review step can be handed to any reviewer the roster names, agents included (work order 01M9NJNXXR57HTWGMDPSWZAG9Q) (revised; replaces 01M8D6D21A9QZWHKX7Q13G9D24, 01M8D6DB48D5FWETZ2WQVEDB7X).
- **CODE-113** (ordinary): A waiting reserved act shows its holder as away until their return (work order 01M9NJNXXR57HTWGMDPSWZAG9R) (revised; replaces 01M8D6DNWJK8JMB9M2B1C9YAAC, 01M8D6DZ2HD462Z2TABR0MC9HP).
- **CODE-114** (ordinary): A standing agent's proposal preview lists each grant or operator request it needs (work order 01M9NJNXXR57HTWGMDPSWZAG9S) (revised; replaces 01M8D6E9ZHNHPZ6XDKP8JNH416, 01M8D6EJX90DN6411YKSAB3WE8).
- **DIST-26** (ordinary): Server packaging around the same distributable: a container image and Linux packages (work order 01M9NJNXXR57HTWGMDPSWZAG9T) (revised; replaces 01M7854S5ZCBRZV5GR21Q3WH7G, 01M78552332KCNXBX4ND4FXCFZ, 01M8D6FHJAEN2R2RYVKC29KDHF, 01M8D6FWWFA3VDK9MVMR2093KS).
- **OPS-14** (ordinary): Server backups (work order 01M9NJNXXR57HTWGMDPSWZAG9V) (revised; replaces 01M6HWCT51G2E5Q1NA0KTK46HF, 01M6HYW33JK74H95G06XEY321N, 01M8D78WGTVXRJ6WD9V8MK04ZE, 01M8D796X2WY2XW0AFGX48BJX5).
- **DESIGN-55** (ordinary): Machine-local settings per principal and machine (work order 01M9NJNXXR57HTWGMDPSWZAG9W) (revised; replaces 01M7DG73VJQA2MAABPYHN5V503, 01M7DG8FNXS3DA99XNTVAG6A19, 01M8DAH14GDMRYAEJA1AAYJ8AA).
- **DESIGN-57** (ordinary): Shared contexts for roles and functions (work order 01M9NJNXXR57HTWGMDPSWZAG9X) (revised; replaces 01M7GYB7WC2HXHBHHN6206N7C0, 01M7GYBMTYJ949TZMGTYTJ5WME, 01M7H0FAAVJRMD3Z2PSZFEJWNW, 01M7N1W4KJ1KZDKHM46C2KYPMW, 01M8DAHBK7QNN75PD9KJ1SXYGX).
- **DESIGN-58** (ordinary): Campaigns and posts across domains (work order 01M9NJNXXR57HTWGMDPSWZAG9Y) (revised; replaces 01M7GY9E1PN1K18RQ8RNRY9YF5, 01M7GY9V28XNBD95X71H31F92T, 01M7JM4484YYP240JN635FYZY0, 01M7X7RJQZMK5V48QJZYHA9PP9, 01M7ZHH8XY35G4H4T9ZRDA0358, 01M8DAHP1ZCEQJ8WAA24M9HYGQ).
- **DESIGN-71** (ordinary): Agent conversations viewed, steered and queued from every surface (work order 01M9NJNXXR57HTWGMDPSWZAG9Z) (revised; replaces 01M7ZWCEYB9GS14GF52GS81R4R, 01M7ZWD3D7PM1MAZQ6GBGDWM1X, 01M8DAJ0DH3ZZRBG4RNDWJ48MV).
- **DESIGN-72** (ordinary): Surface parity: every capability on every surface (work order 01M9NJNXXR57HTWGMDPSWZAGA0) (revised; replaces 01M7ZXAQ8B6HGVH26PC2RYP6N6, 01M7ZXBCTB0XN0XF5D25PW20MG, 01M8DAJAPK172XACVKW6FBTV0T).
- **DESIGN-74** (ordinary): Nothing that grows with an estate is one object: a checkpoint-anchored release basis, incremental inventories, scale guardrails and fewer receipts (work order 01M9NJNXXR57HTWGMDPSWZAGA1) (revised; replaces 01M82QPWFWNA63R2HMQYRRRT7Q, 01M82QQFAYQB1G5MS0ZGW1ZBNG, 01M8DAJN186HQ8JEJVNKA6025B).
- **PROMPT-02** (ordinary): Quick send of saved prompts to running agents from Workbench and Remote, as recorded steering (work order 01M9NJNXXR57HTWGMDPSWZAGA2) (revised; replaces 01M5CSR9DPQS2SH819ZZ1X7P2G, 01M5CTZ8DCJ2FQ82FNVA3NTFQZ, 01M5CY0Z5M1EJ1KZG0Z718W1T3, 01M6AYSM9MKKX96EW296G05ZR2, 01M6AYVHBSHXM8VPMQFTJ1G8H1, 01M6HPR5F15JFDQGDEPTCK5621, 01M6T2Q8A16NC36GC2MSA1WRKW, 01M7ASXM34MDYGCJVYF0EX0W8E, 01M7ZWDYB4W2PN1NPS0YASDWE8, 01M8DAJZDX51PWH7N781XSK47J).
- **CODE-110** (ordinary): A surface coverage inventory, checked in CI (work order 01M9NJNXXR57HTWGMDPSWZAGA3) (revised; replaces 01M7ZX94M84DFGV72V3B5RF3RJ, 01M7ZX9TTWVSZ3171NHYBEX0DS, 01M8DAK9XQDDZ0ZP978HK1P8HC).
- **CODE-98** (ordinary): The guard for pushes outside checked changes (work order 01M9NJNXXR57HTWGMDPSWZAGA4) (revised; replaces 01M7XFTSM8P1A2X2KWC09QM5NT, 01M7XG2D2XTTTBQ4QBN9GFYZQT, 01M8DAKYH4966VM6F5FRG75DKJ).
- **CODE-99** (ordinary): Per-repository settings, trailer alternatives and recorded relaxations (work order 01M9NJNXXR57HTWGMDPSWZAGA5) (revised; replaces 01M7XFVCQ2FHVN8KCSEVF91SM0, 01M7XG353XY4BZADAY0Y0Z851Z, 01M8DAM94E4ZP5254YYJ30RBAJ).
- **CODE-100** (ordinary): A whole-history scan before a repository becomes public, and the host's visibility (work order 01M9NJNXXR57HTWGMDPSWZAGA6) (revised; replaces 01M7XFVZG7BJMX1J1K7ZJZ9TZP, 01M7XG3VB1SF3QV261B8FBM0SX, 01M8DAMKCYXGQPHP2CJNQVWSSJ).
- **CODE-101** (ordinary): A workflow policy check before a push that triggers CI (work order 01M9NJNXXR57HTWGMDPSWZAGA7) (revised; replaces 01M7XFWJ78XTKGZX532QMTY0NP, 01M7XG4K814F15E29HHVY4Q8BP, 01M8DAMXPZVMQMP6WCTNVXFXXQ).
- **CODE-102** (ordinary): The checked merge reads the merge queue group's run (work order 01M9NJNXXR57HTWGMDPSWZAGA8) (revised; replaces 01M7XFX4SEE0YMDXVB3ZC6NZ78, 01M7XG5B56WSRY2KVJBVENHRMY, 01M8DAN7ZPPGB75FFY6FBQ0GN1).
- **CODE-103** (ordinary): The host status and the target audit (work order 01M9NJNXXR57HTWGMDPSWZAGA9) (revised; replaces 01M7XFXQ9BHSPPDWEFD30YDPSS, 01M7XG6305HB231130QJRVSABJ, 01M8DANJCYHDRRJZZQ869K9AWV).
- **OPS-30** (ordinary): The first-party repositories under checked changes (work order 01M9NJNXXR57HTWGMDPSWZAGAA) (revised; replaces 01M7XFYWKG42F9YX9EQPQ7HV54, 01M7XG6T86ECGJVMPHWKKK06J1, 01M8DANWXS3QFJX0W0Q2E9J63E).
- **DOCS-47** (ordinary): Checked-changes guides (work order 01M9NJNXXR57HTWGMDPSWZAGAB) (revised; replaces 01M7XFZFKW1HDNV24YE4DRK3X3, 01M7XG7GN2DQFH8705YZ28X8EP, 01M8DAP7E050VDC773J2BH8HZX).
- **CODE-91** (ordinary): One kept judgment for each state of the records, in the daemon, the MCP server and every long-lived host (work order 01M9NJNXXR57HTWGMDPSWZAGAC) (revised; replaces 01M7NC69B22TV9WEDH1DJG2NRA, 01M7NC6TKVRYR8NTQ0YHANSG1A, 01M8DAPWX97FMKRA47CXHHNNP2).
- **CODE-92** (ordinary): The repository checks scan a record's text once per change of its bytes (work order 01M9NJNXXR57HTWGMDPSWZAGAD) (revised; replaces 01M7NC7GHTGYJDCKF7764WDDRJ, 01M7NC81H5F2MFRZCZ1138NPCG, 01M8DAQ7D0H1Z873YMHG0J59Z1).
- **CODE-93** (ordinary): Small per-command costs: tiered PGO off for the command line, a run index per model, and loads that write nothing (work order 01M9NJNXXR57HTWGMDPSWZAGAE) (revised; replaces 01M7NC8QSMAVB80HRK2RWYD7ZV, 01M7NC98KBV6H14CKWVNJ5CVH6, 01M8DAQHVPXZPBCJPXJWX7NKC6).
- **CODE-94** (ordinary): The runtime tests run in parallel where they share no home (work order 01M9NJNXXR57HTWGMDPSWZAGAF) (revised; replaces 01M7NC9Y2RQQHCV6JN2NHDPE1E, 01M7NCAF06C25XZ6XE41Y1SK9R, 01M8DAQW8HJ9TT620NKZ6KSSWC).
- **CI-10** (ordinary): CI's critical path shortened: cost tests in their own job, the iOS head interpreted, shares balanced by measured weights (work order 01M9NJNXXR57HTWGMDPSWZAGAG) (revised; replaces 01M7NCDKN2JS1EFGK2KNBFEH48, 01M7NCE456EGYEGVQ64BX649C8, 01M8DAR6MMENSBJQHVC4YRXJRN).
- **CI-11** (ordinary): macOS, Windows and the iOS head run once per change, in the merge queue (work order 01M9NJNXXR57HTWGMDPSWZAGAH) (revised; replaces 01M7NCESFQXV3W8M0PDWTGX9XP, 01M7NCF9W5JWV15RGY883BS4SG, 01M8DARHDD6FRPFTXHM8NB6ZG3).
- **FIX-153** (ordinary): The most-retried tests settled at their cause, cost tests asserting counts, and the macOS exit-137 failures followed (work order 01M9NJNXXR57HTWGMDPSWZAGAJ) (revised; replaces 01M7NCFYVBFMJAMC8D7WN6N1JC, 01M7NCGF4PZ5WBYTV56DJ27YBK, 01M8DARXQ2D3NMEVX30Z5H1ZZK).
- **DOCS-59** (ordinary): The terminology at the bar: one term per concept on every surface (work order 01M9NJNXXR57HTWGMDPSWZAGAK) (revised; replaces 01M877ZS8G89WZWPCFQH78SWRP, 01M878014XEAXGXG08PPAWY5G3, 01M8DASFJTR9R3W6S1DE4Z6ZTK).
- **BRAND-03** (ordinary): Public launch with 0.9.0: the recording, the launch post, Show HN and r/dotnet (work order 01M9NJNXXR57HTWGMDPSWZAGAM) (revised; replaces 01M5D34TR72F7P2NZ9RJV1XW12, 01M5D3546TPNJXSAQFRN2DS10E, 01M5DEYJD3DVECJS19HXJNEWDN, 01M5J3V6GX80HZ7AA87YDMYM7W, 01M5J4E7QS8KXTMWES2S7EVEAY, 01M6F5GPMJPBSK32C1QW60RRJK, 01M6HSRD38NDAQA1X4VQ6YHPKY, 01M6W2HTJCB4D0ZEVBTV39AJGB, 01M7AT0998KW80CH354FDW9DSX, 01M84EBVN834R5G50S5S93QG1X, 01M84FDEEA0CT050VNH80G1T2J, 01M8DASZ7GA3AP9WM75ARTDXTQ).
- **BRAND-05** (ordinary): Both holding pages refreshed when 0.9.4 is published (work order 01M9NJNXXR57HTWGMDPSWZAGAN) (revised; replaces 01M8362E2K061VRJ6G4D9110ND, 01M83630W9RGQ1C033VZ123949, 01M84ECKF57E3N8FNS6SVAJ7AD, 01M8DATCCH1R1KBB7ZY1QSVH98).
- **BRAND-06** (ordinary): Vericairn's YouTube channel and its videos (work order 01M9NJNXXR57HTWGMDPSWZAGAP) (revised; replaces 01M84EE3CYJKVP5T4XEVBWDZSS, 01M84EEP7XJFHAXAPAA9S1RVT2, 01M84FCP49ZC10EZFHR36J224N, 01M84GNXXSP3BVCKVXJPV2H0VF, 01M84JFS74W5RTTA5N4WN02598, 01M84QC30AMRSWEXTBJ2ANETXD, 01M84QX3796YED3T1JQYKW59TH, 01M8DATS2RQYM87EEYYWVGVX13).
- **DIST-28** (ordinary): Vericairn listed where developers find MCP servers and coding-agent tools (work order 01M9NJNXXR57HTWGMDPSWZAGAQ) (revised; replaces 01M84EFFED5DJ4C7VMQ0W1AX9Z, 01M84EG2ECNZK6ZKXHY33WFST7, 01M8DAV4WZ037G1WY9DDGB01SK).
- **OPS-33** (ordinary): Sponsorship: tiers, a goal and the Sponsor link wherever people meet Vericairn (work order 01M9NJNXXR57HTWGMDPSWZAGAR) (revised; replaces 01M84EGVV67J6PQ9PF274ERHAY, 01M84EHEZ0PQCKXQPN7G1RQF48, 01M84GKNBAXNX5EWZW8YJPTAKK, 01M8DAVG218PGRK56E641B0R9D).
- **OPS-08** (ordinary): First-party adoption of standing agents (work order 01M9NJNXXR57HTWGMDPSWZAGAS) (revised; replaces 01M6CKFKGB415T0QQQDF0XTRKD, 01M6CKM52MRMEREWRH5PZEVGC1, 01M7AX1NJGDTWH11ZF1GBFZECC, 01M86YRW3HZ2JNQX01157CFWWB, 01M86YS651SY7N08P041X9V8C1, 01M8DAVV359E7EF1WP127P3X79).
- **CODE-116** (ordinary): Progress for dashboards: filtered sections, tables, metrics and a file or webhook target (work order 01M9NJNXXR57HTWGMDPSWZAGAT) (revised; replaces 01M8DFWWZ2X9TNTZZJK2DPNVYA, 01M8DFX7GBNXGMBZKVA2Z5B22Z).
- **CODE-117** (ordinary): Every remaining git read goes through the runtime-owned view (work order 01M9NJNXXR57HTWGMDPSWZAGAV) (revised; replaces 01M8F9BKC0F76YBQSFDZT1WG2A, 01M8F9BYRR35KPHNWF5RQF9KX4).
- **DESIGN-67** (ordinary): Configurable autonomy: how far an estate's agents publish and reply on their own (work order 01M9NJNXXR57HTWGMDPSWZAGAW) (revised; replaces 01M7ZHHZ5TPDCVWH79APX7ZE88, 01M7ZHJH6PPPRT9K9P7F5TWN6K, 01M7ZJ59CK26Q7JF6MKE6TA4MJ, 01M8JB96HZBT49X8XD093AAM94).
- **DESIGN-80** (ordinary): Role design: one definition of a role, designed per estate (work order 01M9NJNXXR57HTWGMDPSWZAGAX) (revised; replaces 01M877Z7Z1X349TWMA5M26S7FF, 01M877ZFVH1ZM3GXFNJ1ZDH5EY, 01M8D787TPN00BC9NE3F4XTJ8T, 01M8JB9XM3MKQY7YS1GX4SM7DZ).
- **DESIGN-82** (ordinary): Workbench and Remote: the experience pass (work order 01M9NJNXXR57HTWGMDPSWZAGAY) (revised; replaces 01M8D5WBQM4B7MQT10CPXYMA19, 01M8D5WMKF8Z7H4RB7WA30X1HQ, 01M8JBA947FNMVBVVA7CCR6RDG).
- **DESIGN-78** (ordinary): Execution over synthesis in every flow and journey (work order 01M9NJNXXR57HTWGMDPSWZAGAZ) (revised; replaces 01M85A74TF4DDPHD4A5A5GFFEP, 01M85A7RW1WPTVT1SRTHT04YTN, 01M8JB9J5SM7FN05HRMMKBS1M2, 01M8JBAZSJPWPJ2K4PMX0ZBDC3).
- **DESIGN-88** (ordinary): The journey audit: every step executed, an agent's judgment or a person's act (work order 01M9NJNXXR57HTWGMDPSWZAGB0) (revised; replaces 01M8JBBAR70F9V73SR5NQW6SYF, 01M8JBBKX64EWBZHJGWYNHJ92P).
- **CODE-118** (ordinary): Bounded check-ins and answers (work order 01M9NJNXXR57HTWGMDPSWZAGB1) (revised; replaces 01M8JW9RMZRTE1MDPEWJ3GYQDD, 01M8JWA27135BA83387CZENX2Y).
- **WATCH-07** (ordinary): Deliver a check-in once (work order 01M9NJNXXR57HTWGMDPSWZAGB2) (revised; replaces 01M8JWADZ45QWM9FX5P7TT20Q0, 01M8JWAQN3M769DHDWGQX19FXF).
- **CODE-119** (ordinary): Offer readiness before local custody (work order 01M9NJNXXR57HTWGMDPSWZAGB3) (revised; replaces 01M8JWB3058CYG1Q18ZTY2R6HA, 01M8JWBCMS0AQTRCKBMCPY1T7H).
- **REMOTE-15** (ordinary): Answer and start presence on Remote (work order 01M9NJNXXR57HTWGMDPSWZAGB4) (revised; replaces 01M8JWBQXGYY8V7E8CGW39W74Z, 01M8JWC1QPFE84W6V0Q186WJEX).
- **RUN-11** (ordinary): Settle and account for agent stops (work order 01M9NJNXXR57HTWGMDPSWZAGB5) (revised; replaces 01M8JWTKB56JA8S45M61BWVCKB, 01M8JWTXTCRK01XTMY03VBRG12).
- **RUN-13** (ordinary): Record the attempt before work can write (work order 01M9NJNXXR57HTWGMDPSWZAGB6) (revised; replaces 01M8JWVA2BSZWHTE8A72JWJHK6, 01M8JWVM9ZNJD7WGS4MN5J8AP5).
- **RUN-14** (ordinary): Qualify each worker launcher version (work order 01M9NJNXXR57HTWGMDPSWZAGB7) (revised; replaces 01M8JWW0HMZCEXCKXQZMTVAM7W, 01M8JWWAR0RFBEQ50D1GSWCZ0P).
- **PROC-23** (ordinary): Continue held agent work by estate rule or decision (work order 01M9NJNXXR57HTWGMDPSWZAGB8) (revised; replaces 01M8JWWPQPMSKMTZ4W2DN778GT, 01M8JWX133VCGG9PZKWYADYGJH).
- **GOAL-17** (ordinary): Carry recorded usage moves (work order 01M9NJNXXR57HTWGMDPSWZAGB9) (revised; replaces 01M8JWY31RH3A788QBV7YX9A1J, 01M8JWYD47Q95BW7Y3K845RN10).
- **GOAL-10** (ordinary): The carrier: flows carried forward automatically for Standard and Pro (work order 01M9NJNXXR57HTWGMDPSWZAGBA) (revised; replaces 01M6H3PN91V943P88HNSGCKAVV, 01M6H3RQGWANKFQHMEK72CFB4G, 01M6HEN1FQH2GB17JA7QHFDGC3, 01M75X4H5KBSZZA1R47ZHD8QGM, 01M75YZDWX0Q63QNZK83AXMEK4, 01M76DV47J8S00MMHMBQYP7WC0, 01M7ASNFN2CQDMAWA3DK9DF1MP, 01M7B9B55WESFQ27ZYH1WA4J2E, 01M7GWXKAEPER902WW9ZWTDZG0, 01M7GWY34Z19K3EAMTZYNBJH2F, 01M7H0KDKXNQSD0JDFB317KS5G, 01M7J9TWDF6JVS681F4N70PKKK, 01M8DAFCXJ8H81MTNJPZ601E1C, 01M8JWZFNJP57FHW2CQ2W99438).
- **REMOTE-08** (ordinary): Notification wakes (work order 01M9NJNXXR57HTWGMDPSWZAGBB) (revised; replaces 01M6BYFF3G26Y4E9APKTZ032VE, 01M6BYKD6VEYKASYYK686SGBK1, 01M6HEMD7QM27C63DEG52WWHTH, 01M8MBZAVHJWQXTJ4RGRN1ETDX).
- **DOCS-61** (ordinary): Case blueprints: Vericairn Server and Vericairn Cloud (work order 01M9NJNXXR57HTWGMDPSWZAGBC) (revised; replaces 01M8MC1EK9QM6MCSJCBF83V7DY, 01M8MC1VY9MNPFV41A7Y27MJ5Y).
- **OPS-19** (ordinary): Presence sessions in the first-party estate (work order 01M9NJNXXR57HTWGMDPSWZAGBD) (revised; replaces 01M7B8NGZWMECNN1NXF6FGW3JH, 01M7B8ZZQH0V08PWG9PX49BVPQ, 01M7K6QH2X0JZZ05BH98Z4ZZ5E, 01M8MCT952CNVSSCZ5JBZ1C8HS, 01M8MCTNHD5YZSX0PF4FWKAX3R).
- **DIST-20** (ordinary): Install with one command: a Homebrew tap, a winget manifest and checked install scripts (work order 01M9NJNXXR57HTWGMDPSWZAGBE) (revised; replaces 01M6J3D6DFJ332PXMEN6G1Q22J, 01M6J3QJ9WCYY8DQ2XEG0RPM0Z, 01M6W2JE2TYQKWDMVPC6SQKP9B, 01M75W2A2AA7GQY51Z7P95CFNB, 01M7AST1XBS9839P8XK6XG3M7Q, 01M7K6PQYH2J9CFKPTC15AWHY3, 01M8MCVPP9FNFKR2VR1WW1XBYZ).
- **FIX-192** (ordinary): A document revision is recorded after a revision identifier past the DateTimeOffset range (work order 01M9NJNXXR57HTWGMDPSWZAGBF) (revised; replaces 01M8N81X1K87QK79QX4EBKJ54V, 01M8N82BNNY0RZZMGHCW1MZDNP).
- **DESIGN-92** (ordinary): Estate checkpoints: pause, capture, branch and resume (work order 01M9NJNXXR57HTWGMDPSWZAGBG) (revised; replaces 01M8VZXTBZQF051F9PH2JADWAJ, 01M8VZY71WZY0SG2CNS2QNQNP3).
- **FIX-195** (ordinary): changes observe recognises a merge the provider completed after an uncertain outcome (work order 01M9NJNXXR57HTWGMDPSWZAGBH) (revised; replaces 01M92TDKDMSXMRWM5CATB9MJA9, 01M92TDY5HS7VJAJ1BPFV7KQK0).
- **DESIGN-69** (ordinary): Stepping through and debugging an orchestration (work order 01M9NJNXXR57HTWGMDPSWZAGBJ) (revised; replaces 01M7ZSK73NG4JPG9CME2CHS7BQ, 01M7ZSKRXS7A6MTRRVQBESJ64X, 01M8DAERA1D3NSXPYCHGFT8508, 01M92W5Q1X0MNFAD82CYQYMWVP).
- **DESIGN-93** (ordinary): Proposed work orders: an agent or person proposes, an authorized principal adopts or declines (work order 01M9NJNXXR57HTWGMDPSWZAGBK) (revised; replaces 01M92WF86JP7VAECDM2J5JQRT7, 01M92WFN9C5Q68VNB6EDY6KS7R).
- **FIX-196** (ordinary): Login-service installation is refused while the estate's runtime is already serving, and reports success only when the managed runtime serves (work order 01M9NJNXXR57HTWGMDPSWZAGBM) (revised; replaces 01M93QZY52GQHYYDP0E8A3SDN7, 01M93R14NKWJ9JVGB4141EQ36S).
- **DESIGN-94** (ordinary): Remote's and Workbench's selection flow, screen-reader model and visual design (work order 01M9NJNXXR57HTWGMDPSWZAGBN) (revised; replaces 01M93W8Q76AJN7VGZ5C9V5KTKR, 01M93W92NT048G1X2SSYZVVT54, 01M94J55KXH566SCHK7540N0BF).
- **FIX-193** (ordinary): changes merge always emits a JSON outcome, and an earlier intent names its operation (work order 01M9NJNXXR57HTWGMDPSWZAGBP) (revised; replaces 01M8NMXHT970EDQ04DJW2N75ZN, 01M8NMXVYV6QY4BB6VZ8DMZ2C9, 01M92TECKBGCN6MX864WRVS89M, 01M94PDNTCV27MVY0WXJKXA1W0).
- **DESIGN-95** (ordinary): Resume over transports, offered commands and retained diagnostic text in changes outcomes (work order 01M9NJNXXR57HTWGMDPSWZAGBQ) (revised; replaces 01M94PE6XK8PR6QQRTWWRFBTYR, 01M94PEKXRRQPZE0T0QW5AF84P).
- **REMOTE-17** (ordinary): REMOTE-16's deferred refinements: route rows, reading order, notification focus and outcome wording (work order 01M9NJNXXR57HTWGMDPSWZAGBR) (revised; replaces 01M94ZXP7G5V6HFE97RR881ZFK, 01M94ZZCVC58HS2HKRTCCD335P).
- **CODE-124** (ordinary): CODE-97's deferred upgrade recovery: doubled and interrupted pin moves, recovery order and previews (work order 01M9NJNXXR57HTWGMDPSWZAGBS) (revised; replaces 01M97KEA5MK7EGQ0A3N19THJSE, 01M97KF9S2XXS3Z9Z7TB35JWAK).
- **DESIGN-96** (ordinary): The first-party estate on Vericairn: the builder's loop on Server, then Cloud (work order 01M9NJNXXR57HTWGMDPSWZAGBT) (revised; replaces 01M98QWS6SWVEBVHPYRM8PE8WA, 01M98QX6TB69RZFXG2ZBR7JSE3).
- **DESIGN-97** (ordinary): Estate-to-estate notices: one estate's role keeps another informed (work order 01M9NJNXXR57HTWGMDPSWZAGBV) (revised; replaces 01M98SPB91EM15YTCJCX0B901X, 01M98SPRN81M9JRRCJW4ZCAHM5).
- **BRAND-07** (ordinary): vericairn.com built from the approved copy on Trezo's patterns (work order 01M9NJNXXR57HTWGMDPSWZAGBW) (revised; replaces 01M8N1CF3S9QDAXPMGQ2ZPB68M, 01M8N1CS4F8J53GPAKA62ASPDK, 01M8N64FGKAJ7Z9CHG2DVBFRHM, 01M99J9MNTNPDY3YYGB38EGF6C).
- **BRAND-08** (ordinary): vericairn.org's first site: an honest community home on Trezo's patterns (work order 01M9NJNXXR57HTWGMDPSWZAGBX) (revised; replaces 01M8N5QPD7W43VJ3GQTCW64CCW, 01M8N5R4EZT5M8478G3746W437, 01M8N64X1GT9BCY7S6AH8Q68PS, 01M99JA4740B13E75G2JMW02FG).
- **OPS-25** (ordinary): The first-party estate under the rule (work order 01M9NJNXXR57HTWGMDPSWZAGBY) (revised; replaces 01M7J9MR97A10AXT6M3CM5PJW0, 01M7J9N67EE549M7THDRD2E2KD, 01M99JAHY2N52GZXSPQV614810).
- **OPS-27** (ordinary): The first-party estate's own attention cleared (work order 01M9NJNXXR57HTWGMDPSWZAGBZ) (revised; replaces 01M7MZQPBDF5RFYG12G1RS4MGR, 01M7MZT1TRNQ7GFZZM6TG61SXX, 01M80VY020JAJBYFK27WRYPWW0, 01M99JB00WVQ28ZVEFZ3D00D6B).
- **OPS-38** (ordinary): The example pair matches the published release (work order 01M9NJNXXR57HTWGMDPSWZAGC0) (revised; replaces 01M8DA86ZB3VSNJA3A6PKWTR9S, 01M8DA8MRMYV4SJHV0109YGHBY, 01M99JBDTRCWZ1DKG3KW6XKNBC).
- **DESIGN-98** (ordinary): Release-aware merging: work placed in a later release waits for its line's release commit (work order 01M9NJNXXR57HTWGMDPSWZAGC1) (revised; replaces 01M99GXJ1BEGYB0FEPDQP24QVV, 01M99GXXPN5JJ99PSJ0KAWR1M1, 01M99JC9J6XTHDFQP3JX1FK8RM).
- **DESIGN-99** (ordinary): Vericairn 1.0: its definition, compatibility policy and stabilization cut (work order 01M9NJNXXR57HTWGMDPSWZAGC2) (revised; replaces 01M99JDE12ZDRSMPKRS78XCEC5, 01M99JDSF32NNV4NNNKP7WYNKN).
- **REMOTE-13** (ordinary): Remote qualified on real devices: the operator's Android phone, then iPhone (work order 01M9NJNXXR57HTWGMDPSWZAGC3) (revised; replaces 01M7H8E0D2Y2ABXY1ACA5GKQ3R, 01M7H8EENNSCHAKBNHXYG4PRR9, 01M80VWFWZ2T0NWQZ06GR2M5Y3, 01M99Y7BSK4PQ8Q4M9XSPXXRY8).
- **DESIGN-100** (ordinary): Screen-reader behavior for the new Remote and Workbench, screen by screen (work order 01M9NJNXXR57HTWGMDPSWZAGC4) (revised; replaces 01M99Y7RZP6GNSBSRWZNYBSW8Q, 01M99Y836RHQYGEJPFYEF1FAR1).
- **DOCS-66** (ordinary): First-party adoption revisions (work order 01M9NJNXXR57HTWGMDPSWZAGC5) (revised; replaces 01M99Z47C0V6XSE1NJC9VPQ7C3, 01M99Z4HVTFVXHX5WP8MJWMJW9).
- **CODE-127** (ordinary): Release targets and checked admission (work order 01M9NJNXXR57HTWGMDPSWZAGC6) (revised; replaces 01M9B1CPWMENY69JAZR9Q3W95N, 01M9B1D1TE4PC46Q64D9SC6B1H, 01M9B4JV5J4CDW5YNCZTXZT9QD).
- **CODE-128** (ordinary): Release placement receipts and audit (work order 01M9NJNXXR57HTWGMDPSWZAGC7) (revised; replaces 01M9B1DG6NR7RVX3WJM2ZT1HPX, 01M9B1DV66CFY7HZF110GKGJHC, 01M9B4K9JCKMBTCJ8R53K5QPFN).
- **PROC-25** (ordinary): Final release commit and protected branch cut (work order 01M9NJNXXR57HTWGMDPSWZAGC8) (revised; replaces 01M9B1E8BFTJ275VSAGARV1DNQ, 01M9B1EKAXNS4396JAFAES19WT, 01M9B4KPXKRH6V639FRF6N5N09).
- **CI-17** (ordinary): Release-aware host and merge queue (work order 01M9NJNXXR57HTWGMDPSWZAGC9) (revised; replaces 01M9B1F0KCC0SPZ0583FKWXCRP, 01M9B1FBHHGYF34GEPT8KF0SBB, 01M9B4M4CM2ZV4RC7SH43P7SZE).
- **OPS-44** (ordinary): Adopt the first-party release targets (work order 01M9NJNXXR57HTWGMDPSWZAGCA) (revised; replaces 01M9B1FRMEZSNZR2GPF070M8MP, 01M9B1G41P4GXNFYAQ4CEBMMDZ, 01M9B4MHK2PH1AJEAGCTT3866N).
- **DOCS-68** (ordinary): Release-aware merging guides (work order 01M9NJNXXR57HTWGMDPSWZAGCB) (revised; replaces 01M9B1GRGG43YP6YFBAWC0TNR6, 01M9B1HN5CN1J4M8WVJN35Q2G9, 01M9B4MYS96823MK2CFEKDD514).
- **REMOTE-19** (ordinary): Remote's screen-reader routes, built and tested (work order 01M9NJNXXR57HTWGMDPSWZAGCC) (revised; replaces 01M9B2TT8CT3T7E11KRTYD75R8, 01M9B2V51541KSK342V4H9E23C, 01M9B4NC3GXFG4TZJMN4W4JT8R).
- **WB-05** (ordinary): Workbench's screen-reader routes, built and qualified (work order 01M9NJNXXR57HTWGMDPSWZAGCD) (revised; replaces 01M9B2VKDNQ9F72CNYHWYJ277R, 01M9B2VYDYT2DJ4YZ8Y77BF2P0, 01M9B4NS9SQ5W5B3W001PWFE0T).
- **DOCS-71** (ordinary): Screen-reader qualification recorded in the guides and scopes (work order 01M9NJNXXR57HTWGMDPSWZAGCE) (revised; replaces 01M9B2WBJ14WCZC4GTXTVQFXNA, 01M9B2WPGKD70R5M4PJAQZ5R4H, 01M9B4P6BJ7YF70B42P5KV6R6T).
- **MCP-09** (ordinary): Public MCP endpoint hardening from the 0.9.5 reviews (work order 01M9NJNXXR57HTWGMDPSWZAGCF) (revised; replaces 01M9DMM26BPN4V3WX2118VZE70, 01M9DMMCJP38H621CBE342S5QF).
- **PROC-26** (ordinary): Adopt the AAA quality bar (work order 01M9NJNXXR57HTWGMDPSWZAGCG) (revised; replaces 01M9E5VD93GM577X0TBPARZR7G, 01M9E5VS64TPZZRTHM0ZDFMCDY).
- **OPS-54** (ordinary): First-time user sessions (work order 01M9NJNXXR57HTWGMDPSWZAGCH) (revised; replaces 01M9E5YQ0KZT6TK9BV2EZRJZBX, 01M9E5Z2VZNXGV3SZXRT5REE8B).
- **DESIGN-83** (ordinary): Vericairn Cloud's architecture: Azure first, portable to Google Cloud (work order 01M9NJNXXR57HTWGMDPSWZAGCJ) (revised; replaces 01M8D6EXXF11E66WPH9NSYGVS1, 01M8D6F7483T645QX76V2PX5AP, 01M8D78J9F2A8JEXX8MRAZS3MF, 01M9E8WGZSF0DNYXWVT334TJ7D).
- **DESIGN-102** (ordinary): Example estates that run continuously (work order 01M9NJNXXR57HTWGMDPSWZAGCK) (revised; replaces 01M9E3YRTHRD73RM8MK8EV0874, 01M9E3Z4R5MX4HH16XXRS0EY6Y, 01M9E4EZ2DWAJS4BK834T3MMKE, 01M9E9ESFSSVE5ZMYNGEW755FH).
- **DESIGN-103** (ordinary): The estate creation wizard (work order 01M9NJNXXR57HTWGMDPSWZAGCM) (revised; replaces 01M9E6JT0F6Y4SFWRNCQ3T451V, 01M9E6K5KNE4Q75C0N1E9FJMVC, 01M9E9F7BKQHWNEZ9XSK64XGW1).
- **DESIGN-104** (ordinary): Cloud subscriptions, metering and billing (work order 01M9NJNXXR57HTWGMDPSWZAGCN) (revised; replaces 01M9E9D2JC9QXAAF6WZJ2DSDX6, 01M9E9DGEBPKYC3NBP0QDD3EFG, 01M9EB1K53NJVGV42N44V81W3M).
- **DESIGN-77** (ordinary): The account, Vericairn Cloud and organization command surface: one CLI, an optional extension (work order 01M9NJNXXR57HTWGMDPSWZAGCP) (revised; replaces 01M82WZMPJ8DKSJDDWZDW1XBKQ, 01M82X0DAM5EW715VDK63H7SCJ, 01M82YPN2NQ42RNDCRVTGE97JJ, 01M8363T4C5WHZ5Y5EYCFHV9PW, 01M837Y4E3A0AZYG964M35B6G1, 01M9EB21QN6VTE6ZBHZAC493E1, 01M9EB2FC3YT90AW8GTSX7BEK0).
- **DESIGN-105** (ordinary): Operator-signed exceptions to the checked push's secret scan (work order 01M9NJNXXR57HTWGMDPSWZAGCQ) (revised; replaces 01M9F21GKCB04K8GHQ5HHHA2M7, 01M9F21VEAPW3G9YSESVQM08PQ).
- **FIX-200** (ordinary): Windows key-store failures in a public-key logon are reported clearly (work order 01M9NJNXXR57HTWGMDPSWZAGCR) (revised; replaces 01M9F2ASK4DR3AA2Y9Q2QEVFX2, 01M9F2B6W9HK3V6JW5CY7Z6Y6X).
- **M3** (milestone): Identity and Remote: identity in 0.5.2 and 0.6.1, Remote in 0.9.0 and 0.9.5 (work order 01M9NJNXXR57HTWGMDPSWZAGCS) (revised; replaces 01M4TRNF0RR14FGTB8PH7R7DC0, 01M4VHQVS0AJ8FR13KVGKZG9DY, 01M4VSZ0NRN7CTQRPJSKPPQQTB, 01M4Y13FBGWF5X1GSP9B7Q5YSD, 01M4YBR6NRS4QKCDN5WNEA2QSH, 01M4YSWJ8G4H2K4T8H2S3Q9VC0, 01M54ZG55WRBCWA9JAR6B2P4T8, 01M5CY0RSB31KF7V89WN3AYJYJ, 01M6AYTRFT71TMRMRMB9M3PD4E, 01M6AYV0RHNEEXQF0GWY137NF8, 01M6HQ4TW2B7KXJ66GAYQ0JFTX, 01M6HVDWNN96BDCTTHYGZ61K3F, 01M6T2QHMKQCFRJ5ASFGSC99DY, 01M6T2R4N7AZT1WHMWPRXNWDZ3, 01M7ASK4WK1Z7DQP03CYMW7R15, 01M7ASZV40VGYZW8WK2ZXTAB0F, 01M9GBCRSX0V3NJWMHGHGPCY7J).
- **FIX-202** (ordinary): operator act and close say what is ready, what is held and why, with exact commands (work order 01M9NJNXXR57HTWGMDPSWZAGCT) (revised; replaces 01M9GCR9VXAYT39ZD3JH3HWJSV, 01M9GCSWRYHX1MST9EA81EDJ7V).
- **FIX-203** (ordinary): Operator actions land the same way, and clean-tree refusals name the files (work order 01M9NJNXXR57HTWGMDPSWZAGCV) (revised; replaces 01M9GCTG4SJWDRR6TNNVXS2WWM, 01M9GCTXWD2PHAZ10X62JG4NGR).
- **FIX-205** (ordinary): Workbench on macOS: the record box in view, closable tabs, the flow revision and step evidence (work order 01M9NJNXXR57HTWGMDPSWZAGCW) (revised; replaces 01M9GCW71VBE97JNC4W4K3SB43, 01M9GCWK88BYBBG9ZPW7XNXTZ7).
- **DESIGN-106** (ordinary): Estate-hosted views and editors in Web, Workbench and Remote (work order 01M9NJNXXR57HTWGMDPSWZAGCX) (revised; replaces 01M9GE4M1C2Y72T40MXZR5CZ93, 01M9GE54NP7ENYB67JSMB0FRCM).
- **FIX-201** (ordinary): Release candidate and publication evidence bound to the selected destination (work order 01M9NJNXXR57HTWGMDPSWZAGCY) (revised; replaces 01M9F2Z90NX5RQF4YG5J54MZX8, 01M9F2ZMDV1NG3DHG6R00QX07P, 01M9GPNE04KJKVKGTR7J564FD5).
- **OPS-34** (ordinary): Open-source grant applications (work order 01M9NJNXXR57HTWGMDPSWZAGCZ) (revised; replaces 01M84EJ8B5X975G0J16KH01G45, 01M84EJVRT2MKQ1NY645A3PJF4, 01M84GMDEAM66JGJ91Z9KXRDA0, 01M8PJZMZFNFCA624K1AC8X6QW, 01M9H2XAP01EV6P0B87KREEXG0).
- **OPS-36** (ordinary): 0.9.5's release runs through the release flow end to end (work order 01M9NJNXXR57HTWGMDPSWZAGD0) (revised; replaces 01M85A8JMWHFCN92W1SGW2SBM7, 01M85A96NR21F9643ZREHREEQY, 01M8N65W18ZFHENGTTY970Q096, 01M99JBVQZFYTPGXHQ16YQEDAY, 01M9H72SE8HYPAD6M3N2VK98AQ, 01M9HBN6WCEXP56SW7GPAJKPAK).
- **FIX-207** (ordinary): A stale step can be reassigned with its input repinned while a review of an earlier result is assigned (work order 01M9NJNXXR57HTWGMDPSWZAGD1) (revised; replaces 01M9HG6PMMRH7QYBRRCHZXD3Y6, 01M9HG71GWBXV3VGV53NB5D2W7).
- **FIX-208** (ordinary): A documentation set names only commits in the repository's reachable history (work order 01M9NJNXXR57HTWGMDPSWZAGD2) (revised; replaces 01M9HG7FS2BNH8QB9K7E8YRMJM, 01M9HG7TNPCAXR82WA7CBDGBH1).
- **FIX-209** (ordinary): An intent whose attempt ended before dispatch is settled by observation, without the operator (work order 01M9NJNXXR57HTWGMDPSWZAGD4) (revised; replaces 01M9JRXD0C06HBFZ5265NZ001G, 01M9JRXSRBQZ15D9DRQXZXA3GS).
- **CODE-90** (ordinary): A write judges the current estate once and the proposed estate once, and walks no repository (work order 01M9NJNXXR57HTWGMDPSWZAGD5) (revised; replaces 01M7NC51ES1SM334YVTJF2W9HT, 01M7NC5JFE66QZ8H8Y040CWC57, 01M8DAPJ8085RHPBGABTQ3DZEK, 01M9JRYGBPJ54EA9QKYPMKNY2H).
- **FIX-210** (ordinary): A publication is observed only by the holder of the reserved act publish (work order 01M9NJNXXR57HTWGMDPSWZAGD6) (revised; replaces 01M9JV37TVH6ZN3GJD0Y5Q3CQ7, 01M9JV3M6MNRCM27H1A6GPKJTP).
- **FIX-211** (ordinary): A relative Vericairn home is refused before anything is written (work order 01M9NJNXXR57HTWGMDPSWZAGD7) (revised; replaces 01M9JV45VQJCDMESCZ32HY1WPB, 01M9JV4J4GFR7A4X6K5HMSXV9F).
- **DOCS-91** (ordinary): American English wherever Vericairn controls the spelling, kept by checks (work order 01M9NJNXXR57HTWGMDPSWZAGD8) (revised; replaces 01M9JWMGQZXKRAX16T03YEEWDV, 01M9JWN0C7D1AK61HP7TGZVWCF).
- **DESIGN-117** (ordinary): Lessons as records, surfaced at the moment of action (work order 01M9NJNXXR57HTWGMDPSWZAGDA) (revised; replaces 01M9KJECDP34VA9YJEA4DH6T01, 01M9KJQN81Q1CJWKMBZ7N9144S).
- **CODE-97** (ordinary): Checked-change declarations for every repository a product uses (work order 01M9NJPXVXEFJHK5FK01DTH73A) (revised; replaces 01M7XFT3APY3DQH3WZ23B0Z69A, 01M7XG1MW4J41PZ74B3T298XHP, 01M8DAKM8SDNFXESG7MSPJACEX).
- **DOCS-27** (ordinary): Server guides (work order 01M9NJQC7X6HF0ZWHCE2HKKG82) (revised; replaces 01M6HWCN0ZNF4NCTE9A8KGR9K4, 01M6HY6QAT43R1EDVZQ0TZBEMG, 01M7ATBDNP04CTTRPJ5AAHAHHZ).
- **REL-096** (ordinary): Release 0.9.6: a patch from release/0.9.5 with FIX-204, FIX-212 and FIX-213 (work order 01M9NJQTW03JF3RRKBVDZK7F37) (revised; replaces 01M7ASG3NS1NAAV71XQJGWGB83, 01M7ASHQCYNK5NGRRFTA21ME4V, 01M9NJNXXR57HTWGMDPSWZAG8H).
- **FIX-204** (ordinary): A checked push survives a stale remote-tracking ref and a slow presence prompt (work order 01M9NJR95B2CSSAWYD00C0B4A8) (revised; replaces 01M9GCVBFKMFFR8B3D672D9FZH, 01M9GCVQH56WS4SVH1XAH6Z2HB, 01M9JRWVSWMP9EB16Q9ND2QFT1, 01M9NJNXXR57HTWGMDPSWZAGD3).
- **FIX-212** (ordinary): Read each pinned commit's tree once: an estate check and a record write fit their deadlines (work order 01M9NJRQ4HYPXQ8K73PDSQ0HT0) (revised; replaces 01M9K8XASDGPQDM3X4X8HG95SS, 01M9K8ZH7MN9M71RCXABSS0NJP, 01M9NJNXXR57HTWGMDPSWZAGD9).
- **FIX-213** (ordinary): bootstrap unpacks a release archive on Windows without unzip (work order 01M9NJS4VBHHW6DSC5CEFJ30AX) (revised; replaces 01M9NHW86K64BS7BCJCFJV3T5W, 01M9NHZBG4TSYZJWQMPCYW76DD, 01M9NJNXXR57HTWGMDPSWZAGDB).

## Milestone and release acceptances

- 01M9BT370JW6G29G4QP8AARWYD: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9BWRXQ6C54SWHPMGBREQ3TQ, 2026-12-08 22:35 UTC, signed)
- 01M9F6HVGA2SGEMD234KBMTFPM: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9A7, 2026-12-10 14:51 UTC, signed)
- 01M9F6KBA0YXAAFD588D0P6XS5: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9A8, 2026-12-10 14:51 UTC, signed)
- 01M9EKW3N6W1630JKYJ2NX413Z: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9A9, 2026-12-10 14:51 UTC, signed)
- 01M9EM4861AC6Q9YR8W56BRV89: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9AA, 2026-12-10 14:51 UTC, signed)
- 01M9ETTZF8SW1NYGA9QKK28XDG: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9AB, 2026-12-10 14:51 UTC, signed)
- 01M9ES687VNZERCJTY6EAH9A72: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9AC, 2026-12-10 14:51 UTC, signed)
- 01M9F6MT5E7Z14JYC81QPKQYTX: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9AD, 2026-12-10 14:51 UTC, signed)
- 01M9F6P957CBVT3NPHW0FK1AZ1: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9AE, 2026-12-10 14:51 UTC, signed)
- 01M9G4K2QXB530J2J56WPM868W: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9G70QCMABE7KG4H93FNP9AF, 2026-12-10 14:51 UTC, signed)
- 01M9H4MS6N8X7QZ1FAJSJWRBV4: "Accepted with operator act after inspecting the exact result and its passing reviews." (acceptance 01M9H5R6NWRBCM2XDWG85YZWQ5, 2026-12-10 23:48 UTC, signed)
- release 0.9.5: "I accept release 0.9.5, candidate 01M9HT9W00D5RQFBRN748GXR2J at commit b86e18b82d3ef0945f188fefdd9bafddf9c042d7, on the basis of the Reviewer's candidate review. I confirm that it was submitted with the published 0.9.4 command line rather than its own, a departure from authority 01M9G91QBEQM3HX584Z8MT809X's wording that decision 01M9H72EKY3829FZBKAR5YBMXK records, and that the review's warnings (the limitations guide's iPhone signing text, the relative VERICAIRN_HOME case, the upgrade step after publication) are carried into 0.9.6." (acceptance 01M9JKVVWHNHR7YMX8XTJ4ZC86, 2026-12-11 13:14 UTC, signed)
- 01M9NZDHBQBDEZWX4A8J0S4M4K: "I accept FIX-204's result for the 0.9.6 patch, on the basis of my own rendered review 01M9P2KX44AXZQTF71SXKX4SY9 of this exact result." (acceptance 01M9P4M9R2KAQF6ZQ8V16GJA49, 2026-12-12 22:05 UTC, signed)
- 01M9NZJ8VR643VDE1NKEH0YE8V: "I accept FIX-212's result for the 0.9.6 patch, on the basis of my own rendered review 01M9P2PZJ5EJWVCGD49TCK71FK of this exact result." (acceptance 01M9P4QNGD9QA4ZX7ZMSMBEH1C, 2026-12-12 22:07 UTC, signed)
- 01M9NZMAED5P08P6KXBJCGFVDC: "I accept FIX-213's result for the 0.9.6 patch, on the basis of my own rendered review 01M9P2SV8N7651PWV373WK4DGX of this exact result." (acceptance 01M9P4WZXG07PDEF61MT1MNEQB, 2026-12-12 22:10 UTC, signed)

## Identity and policy

- Device "Run reconciliation" recorded (01M9P11SE6ZAJQC92RKE5CPJE2).
- Device admitted to author records (01M9P14H312AV225ZWY16EJ24C).

## Design documents revised

- Architecture revision 24 (`design/architecture.md`): Revision 24: carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: puts scheduled Server backups, the restore drill and Server packaging alongside hosting in `0.9.6`.
- checked-changes revision 4 (`design/checked-changes.md`): Links first-party integration and dependency changes to the accepted first-party estate design, decision 01M99QQKEF7X7S38RRC9HKE9B9 (the text's Revision 6).
- editions revision 14 (`design/editions.md`): Revision 14: carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: aligns first-party service custody, offline Pro verification, self-hosted wakes and Cloud exit with the accepted plan.
- events-and-presence revision 13 (`design/events-and-presence.md`): Revision 13: carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: ties first-party catch-up, wake privacy, missed reminders and operator attention to the checked event journal.
- examples revision 3 (`design/examples.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: updates the Mac prompt assumptions to reflect conditional `0.9.6` signing and candidate qualification (the text's Revision 8).
- flow revision 25 (`design/flow.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: links first-party routing, dated person checks, signed decisions and person-carried exchanges to the flow contract.
- Goals: objectives an estate carries out with agents and people revision 37 (`design/goals.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: sets the first-party stage 3 start gates and the Community fallback pending offline Pro verification.
- Identity and connectivity revision 27 (`design/identity-and-connectivity.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: updates conditional signing and real-device conformance and brings offline entitlement verification ahead of first-party stage 3.
- Journeys revision 30 (`design/journeys.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: updates D41 and D49 placements and adds the five first-party adoption journeys.
- Maintenance schedules: recurring duties with evidence of completion revision 14 (`design/maintenance-schedules.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: aligns the on-demand `OPS-08` start and scheduled qualification with the first-party evidence plan.
- Vericairn: master design revision 75 (`design/master-design.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: links the first-party portfolio to planned Server and Cloud adoption and the conditional signed-helper gate.
- milestones revision 5 (`design/milestones.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: places Server backups and packaging in `0.9.6`, updates conditional signing and qualification, and distinguishes the approved M4 venture evidence from the first-party pilot and early entitlement verification.
- Open product decisions revision 41 (`design/open-decisions.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: updates decision 15 with conditional `0.9.6` signing and presence qualification.
- operating-modes revision 21 (`design/operating-modes.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: aligns first-party duty adoption and the stage 3 charter gate with the `ESTATE-02` target.
- Platform obligations revision 25 (`design/platforms.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: keeps the published `0.9.4` observations and updates the forward reference to conditional signing and qualification.
- presence-sessions revision 12 (`design/presence-sessions.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: updates the conditional `0.9.6` placement of signed distribution and real-Mac qualification.
- Published release pins revision 8 (`design/published-release-pins.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: records the conditional `0.9.6` target for signed release manifests.
- relay revision 10 (`design/relay.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: updates wake placement and records the first-party self-hosted relay and refresh-on-open choice.
- release-procedure revision 20 (`design/release-procedure.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: sets the conditional `0.9.6` gate for signing and candidate presence qualification.
- Remote revision 16 (`design/remote.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: aligns Notifications and Offline and background with the first-party wake path and cursor catch-up.
- Vericairn roadmap revision 205 (`design/roadmap.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: reconciles Server and conditional signing placements, adds the two designs and DOCS-66 to `0.9.6`, and targets first-party build and qualification work for `0.10.0`.
- standing-agents revision 13 (`design/standing-agents.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: aligns `OPS-08` with its `0.9.6` placement and the first-party duty evidence plan.
- Storage profiles and participation modes revision 12 (`design/storage-profiles.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: places Server backups and packaging in `0.9.6` and links hosted moves to the first-party authority and restore gates.
- vericairn-server revision 10 (`design/vericairn-server.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: places backups and server packaging in `0.9.6` and states the first-party host, upgrade and Cloud gates.
- Builder practices revision 38 (`docs/builder-practices.md`): Carries decision `01M99QQKEF7X7S38RRC9HKE9B9`: tracks the planned first-party move from hand-run work through Server and Cloud and records the release template and presence gates.
- advisories revision 5 (`design/advisories.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: requires observed public publication and an ended disclosure hold before the planned advisory notice can be issued.
- CLI and SDK revision 61 (`design/cli-and-sdk.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds planned notice operations, checked review and signed actions to the command and SDK designs.
- Communication, agent runs and the context package revision 36 (`design/communication-and-context.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: treats planned notice carrier text as untrusted originals and specifies scoped reporting of omitted and erased material.
- conversation-intake revision 14 (`design/conversation-intake.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: specifies the planned 0.9.6 custody and polling changes for notices, and the later GitHub verification and App posting route.
- editions revision 15 (`design/editions.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds planned notice coverage and the same trust and move-out checks on every qualified host.
- Estate model revision 27 (`design/estate-model.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned recovery, bilateral trust and disclosure rules for estate-to-estate notices.
- events-and-presence revision 14 (`design/events-and-presence.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned audience, event, transport and receipt rules for estate-to-estate notices.
- flow revision 26 (`design/flow.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: specifies the planned typed notice hand-off and its checks before local work.
- holds-reads-sends revision 5 (`design/holds-reads-sends.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: specifies planned exposure, typed hand-off and review rules for estate notices.
- Identity and connectivity revision 28 (`design/identity-and-connectivity.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned trust, custody, routing, recovery and qualification rules for estate notices.
- Journeys revision 31 (`design/journeys.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: registers `D97-A` through `D97-D` for the planned estate notice builds after `0.9.6`.
- mcp-network revision 12 (`design/mcp-network.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned MCP boundaries for inspecting and preparing estate-notice actions.
- Open product decisions revision 42 (`design/open-decisions.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: distinguishes notice relationships from account linking and records the intake move and the separate notice route in the DESIGN-32 entry.
- operating-modes revision 22 (`design/operating-modes.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: specifies the planned notice roles, operator approvals, local authority and dispatch checks in each mode.
- outbound-reports revision 8 (`design/outbound-reports.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: distinguishes the planned filed-report follow from the later signed notice route and notes the move of intake and reports to 0.9.6.
- Published release pins revision 9 (`design/published-release-pins.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: distinguishes the planned estate notice receipt from the evidence required to pin a published release.
- relay revision 11 (`design/relay.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned separate relay path and scope for estate-notice polling and wakes.
- release-procedure revision 21 (`design/release-procedure.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: specifies when the planned estate notice service can issue release notices, how it polls for revised notes and what evidence a receiver checks.
- Remote revision 17 (`design/remote.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds planned estate notice inbox and attention, signed review, pause and desktop handoff.
- Vericairn roadmap revision 206 (`design/roadmap.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds DESIGN-97 as design only in 0.9.6 and places the notice builds after that release.
- standing-agents revision 14 (`design/standing-agents.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: specifies the planned verified notice trigger, its stable occurrence key, local authority and dispatch stops.
- vericairn-server revision 11 (`design/vericairn-server.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned qualified estate-notice routes, authority and owner-held recovery.
- Vocabulary: the single register of the estate's terms revision 44 (`design/vocabulary.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds the planned estate notice relationship, evidence, position and recovery terms.
- Workbench revision 12 (`design/workbench.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: adds planned estate notice review, inbox and recovery controls.
- Builder practices revision 39 (`docs/builder-practices.md`): Carries decision `01M99QRHE3XA94VNAHVS2GVAXA`: plans declared notices alongside GitHub coordination after qualification and specifies the peer evidence the estate may hold.
- release-aware-merging revision 1 (`design/release-aware-merging.md`): Revision 1: the proposed design for DESIGN-98, after three rounds of the Reviewer principal's independent review.
- version-1 revision 1 (`design/version-1.md`): Revision 1: the proposed design for DESIGN-99, after three rounds of the Reviewer principal's independent review.
- release-aware-merging revision 2 (`design/release-aware-merging.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: accepted with all five recommendations of § 14; the revisions and work orders it names follow.
- version-1 revision 2 (`design/version-1.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: accepted with all five recommendations of § 14; the revisions and work orders it names follow.
- checked-changes revision 5 (`design/checked-changes.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: describes planned release-target selection, admission, source-bound verdicts, audit and reader compatibility (the text's Revision 7).
- CLI and SDK revision 62 (`design/cli-and-sdk.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: adds planned typed release placement refusals, actionable hold output and original-operation reconciliation.
- estate-notices revision 3 (`design/estate-notices.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: distinguishes planned release branch and routing evidence from the observed publication that can trigger a notice.
- Estate policies: rules an estate declares for its own work revision 25 (`design/estate-policies.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: describes the planned built-in release placement rule and its signed route for a known mismatch.
- first-party-on-vericairn revision 3 (`design/first-party-on-vericairn.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: links checked carry and dependency updates to the planned release routes and their adoption.
- holds-reads-sends revision 6 (`design/holds-reads-sends.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: describes planned release verdict sends, exact person review and the stop in every mode.
- Journeys revision 32 (`design/journeys.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: registers `D98-A` through `D98-F` for the planned release-aware merging builds.
- milestones revision 6 (`design/milestones.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: links release carriers to planned exact targets and earlier-release duties.
- operating-modes revision 23 (`design/operating-modes.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: specifies planned operator-only release acts, admission checks and attention in every mode.
- presence-sessions revision 13 (`design/presence-sessions.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: adds planned exact release decisions to local operator act and accounts for placement signatures and prompts.
- Published release pins revision 10 (`design/published-release-pins.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: distinguishes planned finality, cut and routing evidence from the evidence required to pin a published release.
- Release lines and channels revision 18 (`design/release-lines.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: describes planned release targets, corrective releases, checked merge-backs and held-ref checks.
- release-procedure revision 22 (`design/release-procedure.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: describes the planned finality, protected branch cut, signed routing and candidate evidence steps.
- Remote revision 18 (`design/remote.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: adds planned release decision signing, typed holds, recovery status and exact desktop handoff.
- Vericairn roadmap revision 207 (`design/roadmap.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: lists DESIGN-98 as design only in 0.9.6 and leaves its implementation for later placement.
- Vocabulary: the single register of the estate's terms revision 45 (`design/vocabulary.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: registers the planned release target, final commit, branch cut, routing decision and integrator terms.
- Workbench revision 13 (`design/workbench.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: adds planned release action review, target and candidate status, and reconciliation for refused or uncertain landings.
- Builder practices revision 40 (`docs/builder-practices.md`): Carries decision `01M9AZ9P8E7D9HFYE9TDAB54PS`: keeps the current release rule and describes planned checked enforcement, adoption and recovery.
- screen-reader-behavior revision 1 (`design/screen-reader-behavior.md`): Revision 1: the proposed design for DESIGN-100, after three rounds of the Reviewer principal's independent review.
- screen-reader-behavior revision 2 (`design/screen-reader-behavior.md`): Carries decision `01M9B2N6JCE57JDT56PQXWN314`: accepted with all four recommendations of § 13; its work orders follow, and the revisions in § 11 go to their named owners.
- agent-stops revision 2 (`design/agent-stops.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: aligns the planned bridge work with the adopted release order and preserves the first-party shared-holds deadline (the text's Revision 9).
- Architecture revision 25 (`design/architecture.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: describes the planned estate service and Server boundaries, package custody and stabilization of signed history.
- books-domain revision 8 (`design/books-domain.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans Books packages from `1.4.0`, keeps shared media with Music slice 1, and moves post-cut signed additions to opt-in format `4`.
- Catalog revision 51 (`design/catalog.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: aligns the core capability areas, published Community scope and planned package additions with the stable cut and later creator releases.
- CLI and SDK revision 63 (`design/cli-and-sdk.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: states the planned 1.x CLI and SDK compatibility, process bridge and publication contracts.
- Cohesion contract revision 13 (`design/cohesion-contract.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: adds the planned candidate freeze and cross-surface compatibility evidence.
- comics-domain revision 4 (`design/comics-domain.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans Comics packages for `1.3.0`, `1.5.0` and the first `M6` group, and moves post-cut signed additions to opt-in format `4`.
- creator-merchandise revision 5 (`design/creator-merchandise.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans Merchandise packages for `1.3.0` and `1.4.0` and places the post-cut signed additions in opt-in format `4`.
- editions revision 16 (`design/editions.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: preserves the planned early format `3` entitlement evidence and assigns later signed additions to opt-in format `4`.
- estate-notices revision 4 (`design/estate-notices.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans the initial Server notices for `1.1.0` after their prerequisites and places signed notice additions in opt-in format `4`.
- estate-setup revision 3 (`design/estate-setup.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: keeps the planned templates in `0.10.1`, places the Foundry and setup sequence in `1.1.0`, and moves their post-cut signed additions to opt-in format `4` (the text's Revision 7).
- first-party-on-vericairn revision 4 (`design/first-party-on-vericairn.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: adds the planned first-party stable-cut qualification to Server adoption and applies the signed-schema cutoff to later fields.
- foundry-contract revision 9 (`design/foundry-contract.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans the first two Foundry groups for `1.1.0` and `1.2.0` as qualified packages, keeps remaining qualification in the first `M6` group, and moves post-cut signed additions to opt-in format `4`.
- Journeys revision 33 (`design/journeys.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: adds planned stabilization, upgrade, compatibility and package qualification to the milestone, Server and first-party adoption journeys.
- Living documents revision 18 (`design/living-documents.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: states the planned retirement of legacy live comparison after a checked migration with historical pins preserved.
- Vericairn: master design revision 76 (`design/master-design.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: aligns the core and extension scope with the accepted stabilization plan and describes its planned engineering boundaries.
- mcp-network revision 13 (`design/mcp-network.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: states the planned qualified protocol retirements and the stable MCP definition and hash contract.
- milestones revision 7 (`design/milestones.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: places the planned stable cut after `M4`, moves the creator releases to `1.1.0` through `1.5.0`, and aligns the release keys and record cutoff.
- music-domain revision 7 (`design/music-domain.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans the Music slices as packages from `1.2.0`, moves shared media with slice 1, and assigns post-cut signed additions to opt-in format `4`.
- Packages, Providers and Foundries revision 31 (`design/packages-providers-foundries.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: defines the planned isolated package lifecycle and first-party index before creator packages ship.
- Release lines and channels revision 19 (`design/release-lines.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: sets the planned stable-line support, pre-cut security overlap and upgrade floor.
- release-procedure revision 23 (`design/release-procedure.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: adds the planned 1.0 cut, upgrade rehearsal and pre-cut security patch procedure.
- Revision lines revision 4 (`design/revision-lines.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: describes the planned live legacy conversion and retirement with historical revision histories preserved.
- Vericairn roadmap revision 208 (`design/roadmap.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: inserts the stabilization cut after `M4`, assigns the bridge and creator releases their adopted order, and sets the public roadmap wording.
- vericairn-server revision 12 (`design/vericairn-server.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: adds the planned isolation of the Server host and pinned process migration before the stable cut.
- Vocabulary: the single register of the estate's terms revision 46 (`design/vocabulary.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: adopts carrier, estate service, authority evaluator, estate daemon, the command name, release work order and freeze list for the stabilization plan.
- web-domain revision 10 (`design/web-domain.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: moves the planned Web packages to `1.1.0` and later slices, and assigns post-cut deployment fields and kinds to opt-in format `4`.
- work-beyond-git revision 5 (`design/work-beyond-git.md`): Carries decision `01M9AZA26WXSTJETCQEG3VNGVP`: plans folder bindings and snapshots for `0.10.0`, applies and custody for `1.1.0`, and later signed additions for opt-in format `4`.
- Vericairn.com and Vericairn.org revision 23 (`design/websites.md`): Revision 23: vericairn.net serves a holding page with the operator's approved exact text, deployed by the builder; any other page or text there still waits for DESIGN-77 (decisions 01M9JX8XWBTR84FCYY4MT7CYRS and 01M9JXHHV2230CXK2W3VM6DWGE).

## The release itself

None in this window.

## Other releases recorded in this window

- 0.9.5 candidate (01M9HT9W00D5RQFBRN748GXR2J, 2026-12-11 05:48 UTC); signing: unsigned developer build; qualified: linux-x64, osx-arm64, win-x64.
- 0.9.5 published (01M9JQG9WKBBEZDJ9F747ZMRWK, 2026-12-11 14:18 UTC); signing: unsigned developer build; qualified: linux-x64, osx-arm64, win-x64.

## Upgrading

- Migration 01M9JZQCSPH8TZNQ26XN72J3YA: from release 0.9.4 to release 0.9.5, record format 3 to 3; migrations applied: none; changes: estate/manifest.json pinned to release 0.9.5 with the artifact hashes of release 01M9JQG9WKBBEZDJ9F747ZMRWK; restore point 01M9JZQCS2YHNKTG0SKNT224H1: estate commit 43940b470a6021aca477b3c7d0fbefc3ec78ea56 with uncommitted changes beside it and this machine's local state, inventory sha256:2d61d4df31c4ea810278dcffa9b6e2cfad3871a0dd97e37c39b8d94cd3478481, kept on the machine that applied the upgrade; readability by release 0.9.4: readable.

An estate on 0.9.5 upgrades with `vericairn estate upgrade --to 0.9.6 --by <principal>` run with the 0.9.6 binary once the published release record is in the estate; `--check` shows the plan first.
