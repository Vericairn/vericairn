# CODE-179: Operator recovery for a held release

## docs/operator-guide.md

### In "Presence prompts, announced and counted (0.9.3)", replace the row beginning "| `release observe` of a finished build (`candidate`) |"

> | `release observe` of a finished build (`candidate`) | 2 when recording the successful operation revision and its candidate. An exact receipt for a failed run records only the failed outcome. Under the general GitHub proof, a successful later attempt of that same run with a proven draft adds the uncertainty revision, the success revision and the candidate (three records). An ordinary intent without a receipt that is still `not-started` records uncertainty after the provider read and before recording a checked outcome. A verified non-dispatch stop stays held with no new record. Reconciliation of a possible handoff on a stop can add an uncertainty revision after the exact run and draft are verified. | 1 where the runtime signs two or more records under a session. A single signature keeps its own check. |

### In "Presence prompts, announced and counted (0.9.3)", replace the row beginning "| `release observe` of the publication (`publish`) |"

> | `release observe` of the publication (`publish`) | 1 for the published revision. If observation followed redirects in a format-3 estate, 1 additional signature records the sanitized hops in a release observation pinned to that exact publication. | The publication has its own check. When the companion observation is required, its signature uses a separately announced check. |

### In the software release procedure, before submitting the build

> Before submitting, the operator approves the exact commit and creates a GitHub tag at it that is dedicated to dispatch. Read it back with its active repository tag ruleset. The ruleset must explicitly include the full tag ref, forbid updates and deletion, and have no exclusions or bypass actors. Give the full `refs/tags/<name>` as the release's ref and the reviewed commit as its commit. The current operator submits and observes the release. The dispatch tag can differ from the version tag the workflow uses for its draft.
>
> Immediately before submitting the workflow call, the runtime reads the selected tag, its protection and its commit from GitHub. Use credentials whose ruleset readback includes the bypass list. A missing or unreadable tag, unverified protection, or a commit mismatch holds dispatch and reports what to repair in both human and JSON output. The runtime uses the full tag ref for the workflow call. The operator creates and manages the tag and its protection.

### In "Release procedure", replace the paragraph beginning "A release of a software product is recorded"

> A release of a software product is recorded as intent before effect through a release provider. From 0.9.7, the GitHub Releases provider (`github-releases`) dispatches and observes through the GitHub REST API. The provider uses your existing GitHub CLI login in process for each authenticated API request and keeps no copy of its own afterward. It never logs, stores, or records the login. .NET's HTTP and TLS buffers can retain the login's bytes until .NET reuses them. Cross-host HTTPS redirects are limited to job log and release asset downloads and the hosts signed for their respective routes. Observation records the source authority, destination authority, and HTTP status of each followed hop. The operator publishes by hand. `vericairn release providers` lists the settings, requirements, defaults, and destination for each provider and adapter. GitHub release dispatch requires an explicit protected `refs/tags/<name>`.
>
> The process that sends the GitHub requests must start with .NET diagnostic attachment and startup EventPipe file tracing off. The detached daemon and installed launchd and systemd services set both off. For a foreground runtime, an embedded host, or direct CLI use of the provider, the launch environment needs `DOTNET_EnableDiagnostics=0` (or `COMPlus_EnableDiagnostics=0` if `DOTNET_EnableDiagnostics` is absent). Startup file tracing must be left unset or disabled with `DOTNET_EnableEventPipe=0`. The Windows logon task inherits the settings from the environment that starts it. A client contacting an already running daemon uses that daemon's provider for release operations. `check observe` through `github-releases` sends the provider request from the CLI process itself.

### In "Release procedure", replace the paragraph beginning "A release goes through the provider its request names"

> A release uses the provider named by `--provider` or the product's `release` declaration. The declaration can fix the destination and its settings, the checksum asset, and the required artifacts. Artifact declarations name a role (`distributable`, `sbom`, `notices`, `documentation` or `other`) and platforms. Their names can include `{version}` and `{platform}`. Without declared artifacts, the runtime classifies the draft's assets by name. A complete draft attaches every file its checksum manifest names. Candidate recording also requires the provider evidence described below. See [Software](software.md#release-providers-and-the-products-release-profile) for the declaration. Estates can use a release declaration once every writer runs 0.4.2 or later.

### In "Release procedure", replace the shell block beginning "vericairn release providers"

> ```sh
> vericairn release providers
> vericairn release submit --check --product <product-id> --version <version> --commit <exact-commit> --expected <product-hash> --by <principal-id>
> vericairn release submit --product <product-id> --version <version> --commit <exact-commit> --expected <product-hash> --by <operator-id> [--provider github-releases] [--repository owner/name] [--ref refs/tags/<dispatch-tag>] [--workflow release.yml] [--setting name=value]
> vericairn release observe --version <version> --product <product-id> --by <operator-id> --qualified linux-x64 --qualified osx-arm64 --qualified win-x64
> ```

### In "Release procedure", replace the paragraph beginning "`release submit` resolves the provider and settings"

> From 0.9.7, the current operator submits a live release or resumes an approved stop on the runtime's machine. The current operator also observes the build and publication. `release submit --check` remains a read-only admission preview and shows the selected GitHub proof. The GitHub preview at the exact commit makes no API or storage requests and can run before you supply the protected dispatch tag or configure diagnostic-safe startup. Live submission resolves the provider and settings, checks the exact product, commit, living documents and applicable policies, and records the intent before dispatch. Observation uses the original provider and destination. A release candidate requires a complete draft and the provider evidence for that dispatch. The GitHub provider verifies the exact run, draft and artifact evidence for a candidate even when the dispatch returned a direct run receipt. Ordinary observation can record a completed failed run from an exact dispatch receipt. If the same run is repeated on GitHub under the general proof, observe again. A successful latest attempt with a proven draft can produce a candidate. The checked path allows only one dispatch of a version, even after a failed build. The strict proof for Vericairn's own repository accepts only the first attempt of the run. Acceptance and publication remain separate operator decisions. `release observe --withdrawal` follows the deletion intent's record authority after the operator records the draft deletion dispatch or its uncertainty.

### In "Release procedure", replace the two paragraphs beginning "FIX-15 claims" and "A gh refusal before workflow-command launch"

> A release stop with verified non-dispatch stays held for the current request. Use `release observe --check --device <device-id> --version <version> --product <product-id> --by <operator-id>` on the runtime's machine to open the exact material over its local daemon. Use the admitted device of the addressed operator. The runtime checks the request's audience and retained material before returning a complete rendering. The preview records and dispatches nothing. When the rendering is available, review the product, version, workflow, inputs, provider, destination, ref, commit and carried evidence. Approve the current request with `vericairn --embedded operator done <request-id> --expected <request-hash> --by <operator-id>` and verified presence. Run `vericairn release observe --version <version> --by <operator-id> --resume <operation-id>` to request a checked resume. The dispatching runtime rechecks current admission, the exact approval and local proof of non-dispatch, then claims the release once. It preserves the original stop in signed history. If the last check before the provider call refuses the resumption, nothing was started and the stop stays. Correct the cause that the answer names and run the same command again: the approval still counts. If the product was revised, the release is held again for a fresh approval of its current revision.
>
> If a dispatch may have occurred, keep the original provider, destination and version fenced and observe that identity. Use `release observe --reconcile` when external dispatch may have occurred despite a verified local hold. It fences local resumption before the lookup. A receipt with no run ID or an interruption during provider handoff requires reconciliation. For GitHub's general proof, a receipt without a run number cannot establish a candidate, and no observation records its build. Look at GitHub for a run of the submitted commit: if there is one, finish the release by hand with the guide's fallback, and if there is none, use the next version number. An active provider call must return before cancellation or reconciliation can proceed. When the computer stops in the short time between a resumption's record and its claim, that release can be neither resumed nor canceled: observe it, and use the next version number if there is no build. The version is also over when the computer stops between the cancellation that the last check signs for a changed product or changed evidence and its entry in the release journal: nothing was started, and the next version number goes on. A record by hand cannot say in the runtime's own words that the last check refused a release. Nor can a cancellation by hand name an approved stop that the record before it does not name, or another revision by hand leave out or change the one that it names: the release could go on after it. What a person records by hand of a held release counts: a cancellation of the release's own operation or of any of its stops, also of an earlier one that another stop followed, ends the release, and the version needs the next number. `release observe --cancel` of a held release ends it in the same way, also in a copy of the records where a later stop holds it. A start recorded on the release's own operation, with or without its run, is the version's one build, so the release is neither resumed nor canceled and the observation looks for that run. A failure recorded there without a start changes nothing. All of this counts whatever the time of the record: in a home that was put back as a whole and then gets the newest records, a start or a cancellation that is older than the held stop counts too. A stop names the record of the release that it came after, and accounts for no other. A stop that an unfinished build of 0.9.7 held after a refusal names only the first record of the release: if more than one submission came before it, or if that record was followed by a cancellation, it is not resumed, and the version needs the next number. A release whose records name a run is never canceled. A version that a release record calls published or withdrawn at its destination is not submitted again. When the release journal or the list of release claims in the Vericairn home cannot be read, do not delete the file and do not put back a backup from before the last submission, resumption or cancellation of any release of the estate: a release that has a build could then be started again. Cancellation records a disposition after verified non-dispatch. GitHub HTTP 401, 403, 404 or 422 counts as verified non-dispatch when GitHub's list of dispatched runs at the exact release commit shows no run of the release's own workflow file. Fix the cause before submitting the same version again, with other settings if needed. Only the signed release commit and address list cannot be taken away. A run of that workflow at that commit, a list that cannot be read in full, or any other dispatch response after a possible handoff keeps the original identity held, and the answer says whether the runs could be read. If an older copy of the records is put back, this computer's release journal refuses every submission, cancellation and resumption from a step that a later one has followed. Put the newest copy of the records back. While a submission may have started a build, another clone or a restored folder on that computer submits and cancels nothing of its version, and the operator's answer names the folder that holds it. If the list of these claims cannot be read, every version stays held, and the answer names the file and what to do. The proof of one build belongs to one Vericairn home: a second home, on the same computer or on another one, knows nothing of it. A cancellation is signed only in the folder and home that held the release. Anywhere else the answer says where to settle it.
>
> When checked observation cannot finish a release, reconcile its original identity and hold for the operator's own release-specific decision. With a verified run, exact draft and artifact hashes, the operator writes the successful operation revision, which keeps every signed fact of the revision before it, and records a candidate whose evidence pins that revision as `release-build-operation:<id>` with its hash. The operator then checks the candidate's own files: each name, size and SHA-256 against the draft and its checksum file, an installation on every platform named as qualified, and the product's main tasks on a copy of real data. After these checks the operator accepts the candidate by its exact ID and hash and publishes by hand, and observation records the publication. [Software](software.md#release-providers-and-the-products-release-profile) shows the commands and both files. This fallback uses the original run. Verified non-dispatch and fencing of the previous dispatch path can support a separate decision for one out-of-band first dispatch.
>
> Workbench and Remote keep the exact release recovery action visible while provider proof or candidate recording is pending. Workbench offers the available action on the dispatching runtime. Remote can hand the exact operation and request to the desktop.

### In "Release procedure", replace the acceptance and publication instructions before the paragraph beginning "The published revision is refused"

> Before publishing, the operator accepts the exact candidate and observes its draft again.
>
> ```sh
> vericairn records new acceptance --by <operator-id> --subject release:<candidate-id>:<candidate-hash> --body accept-release.json
> vericairn release observe --version <version> --product <product-id> --by <operator-id>
> ```
>
> From 0.9.7, the runtime repeats the original draft proof for providers that require it and checks the tag, commit, artifact names, hashes, and sizes against the candidate. For other providers it compares the recorded run and the reported draft evidence. A symbolic target relies on the recorded run's commit, and checksum names that were never reported are optional. The command appears only while the operator's acceptance of that exact candidate stands and the draft can be proven to match it. For GitHub, the checksum manifest must list exactly the recorded artifacts. A manifest with the same valid lines in a different order still matches. If the draft names a branch and the tag does not exist, the command sets the accepted commit as the target.
>
> Run the command returned by that observation by hand. The draft can change after the comparison, so observe again immediately before running the command. If you can restore the accepted draft at its recorded destination, observe it again. For another build, use the corrective release procedure for a new version.
>
> While a check is still finishing in Workbench, asking for another check does nothing. The release page keeps its answer. In Workbench, the footer can show the estate summary during refresh, and the first answer returns when refresh finishes. The footer refers to the publish command under Publish by hand. It shows the command itself when the page listed no destination at the time of the check, and in an estate on record format 1 or 2. Observe again after the check has finished, and use the command that the release page shows.
>
> A release provider that does not put the accepted commit into its publish command can publish a newer commit when the draft names a branch that has moved. Vericairn checks the commit after publication, and the answer says so when the provider reports a branch as the draft's target. Before you run such a command, check at the provider that the branch still points to the candidate's commit. If the provider reports another commit after publication, observation refuses and records nothing. The GitHub provider sets the accepted commit when the draft names a branch and the release tag does not exist.
>
> After publishing, observe again to record the publication.
>
> ```sh
> vericairn release observe --version <version> --product <product-id> --by <operator-id>
> vericairn release list
> ```

### In "9. Upgrading an estate", before the paragraph beginning "Install the target release"

> **Before you upgrade to 0.9.7, finish your open releases in 0.9.6.** Run `vericairn status` and look for release operations that are `known-failure`, `uncertain`, `not-started` or `canceled`. That list does not show build numbers. Run `vericairn records show <operation-id>` for each: the build number stands as `run` in the operation's `target`. Submit a version without one again in 0.9.6 and let it get its build, or leave it and use the next version number after the upgrade. 0.9.6 kept no proof that nothing was started, so 0.9.7 neither submits nor cancels a version that 0.9.6 left refused or without a build number.
>
> A version that 0.9.6 held for review was never sent. 0.9.6 refuses to submit it again, and 0.9.7 cannot submit it either. Use the next version number.
>
> A release that has a build number or a publication goes on in 0.9.7. So does a candidate with a build number. A candidate that 0.9.6 recorded without one does not go on while it is a draft: 0.9.7 cannot prove which build made the draft and gives no publish command. Accept the candidate, compare the draft's files with it, publish the draft by hand at the provider, and observe. The observation compares the published files with the candidate and records the publication.

### In "The software release and upgrade flows (0.9.2)", replace the guidance beginning "The shipped flow's publish request"

> The shipped flow's publish request renders that command from its template without comparing it with the current draft. Before publishing, run `vericairn release observe --version <version> --product <product-id> --by <operator-id>` and use the command it returns after the draft comparison.

## docs/limitations-and-platforms.md

### In "Release dispatch and bounded commands", replace the paragraph beginning "FIX-15 claims"

> From 0.9.7, the release runtime reserves the exact provider, destination and version before handing off dispatch. A stop with verified non-dispatch stays held for the operator's rendered approval and explicit resume. The dispatching runtime is responsible for the proof of non-dispatch and the one-use claim. A missing receipt, unavailable local proof, or a call that may have reached the provider keeps that identity fenced across process restart. Observe the original provider and reconcile its evidence. Cancellation records a disposition. Another dispatch requires verified non-dispatch for the original identity. An active provider call must return before cancellation or reconciliation can proceed.

### In "Release dispatch and bounded commands", replace the paragraph beginning "A gh refusal before workflow-command launch"

> A provider refusal that verifies that no dispatch occurred can be recorded as a known refusal. Interruption once the request may have been sent leaves the provider outcome uncertain. Qualify the dispatching runtime and fence former dispatch authority before relying on its local proof. Reconcile a possible handoff under its original provider identity.

### In "Other limitations and artifacts", replace the first three sentences of the paragraph beginning "The GitHub Releases provider runs"

> The GitHub Releases provider uses the runtime user's `gh` login on `github.com`. The `Vericairn/vericairn` repository always requires `vericairn-release-v1`. For `release.yml`, that proof checks `package.yml`, the versioned run artifact, the successful `package / package` job's `Checksums and notes` step, and the draft's notes. It compares the run's checksums to the draft's checksum file and GitHub's asset digests. Other repositories may select that same proof. Their default is `github-release-v1`, which requires the exact run number from the dispatch receipt. The declared workflow must run on the declared ref and submitted commit, succeed on its latest attempt, and leave a draft for the release tag. Attach the configured checksum file and list every other draft attachment exactly once with a SHA-256 matching GitHub's reported digest. The workflow can use its own notes, jobs and packaging. The general proof establishes the run, its commit, its successful finish and the draft's matching checksums. It does not establish that the run produced the files. Someone who can write to the repository can replace the files and their checksum manifest before the first observation. Missing, unreadable or ambiguous evidence leaves the candidate pending. Without the receipt's run number, the general proof leaves the original release held for the existing disposition. Unknown profiles are refused before dispatch and the refusal lists both supported names.
>
> While the build runs, the observation gives its state and run address. Candidate evidence and the answer preserve the draft's hosted address. For operations begun before 0.9.7 whose first signed record has neither an address list nor a release commit, the provider can use its built-in addresses and take the commit from the exact recorded run. A dispatch known to the current runtime's journal keeps the signed-address and commit requirements. A release that is already public is recorded from the candidate that 0.9.6 signed and the comparison with the published files, whatever its run shows now. A first dispatch record for a provider that is not installed can be written by hand; a provider of that name installed later uses it only with the facts it needs. A first record by hand is refused when it copies the evidence line "Release admission basis ..." of an older release without the signed `releaseCommit` and `release-authorities`: leave that line out. For a record received through a restore, import, or join, the runtime cannot know more than its signed facts.

### In "Other limitations and artifacts", after the GitHub Releases provider paragraph

> The first-party Software Domain Pack release profile signs the REST authority `api.github.com`, the workflow job log authority `results-receiver.actions.githubusercontent.com`, the exact log storage authorities listed below, and the release asset download authority `release-assets.githubusercontent.com`. [GitHub REST workflow job logs](https://docs.github.com/en/rest/actions/workflow-jobs#download-job-logs-for-a-workflow-run) · [GitHub REST release assets](https://docs.github.com/en/rest/releases/assets#get-a-release-asset) · [GitHub workflow summary and log hosts](https://github.blog/changelog/2023-01-31-github-actions-job-summary-updates/) · [GitHub-hosted runner communication requirements](https://docs.github.com/en/actions/reference/runners/github-hosted-runners#communication-requirements-for-github-hosted-runners)
>
> The signed declaration enumerates the finite storage ranges 0–19, 30–49 and 100–199. Each number expands to the corresponding exact hostname. [GitHub Meta API](https://api.github.com/meta) · [GitHub Actions artifact storage](https://docs.github.com/en/copilot/reference/copilot-allowlist-reference#github-actions-artifact-storage) · [GitHub Actions blob-storage update](https://blog.github.com/changelog/2026-10-22-meta-api-endpoints-updated-for-actions-blob-storage/)
>
> <details>
> <summary>Exact workflow log storage authorities</summary>
>
> ```text
> productionresultssa0.blob.core.windows.net productionresultssa1.blob.core.windows.net
> productionresultssa2.blob.core.windows.net productionresultssa3.blob.core.windows.net
> productionresultssa4.blob.core.windows.net productionresultssa5.blob.core.windows.net
> productionresultssa6.blob.core.windows.net productionresultssa7.blob.core.windows.net
> productionresultssa8.blob.core.windows.net productionresultssa9.blob.core.windows.net
> productionresultssa10.blob.core.windows.net productionresultssa11.blob.core.windows.net
> productionresultssa12.blob.core.windows.net productionresultssa13.blob.core.windows.net
> productionresultssa14.blob.core.windows.net productionresultssa15.blob.core.windows.net
> productionresultssa16.blob.core.windows.net productionresultssa17.blob.core.windows.net
> productionresultssa18.blob.core.windows.net productionresultssa19.blob.core.windows.net
> productionresultssa30.blob.core.windows.net productionresultssa31.blob.core.windows.net
> productionresultssa32.blob.core.windows.net productionresultssa33.blob.core.windows.net
> productionresultssa34.blob.core.windows.net productionresultssa35.blob.core.windows.net
> productionresultssa36.blob.core.windows.net productionresultssa37.blob.core.windows.net
> productionresultssa38.blob.core.windows.net productionresultssa39.blob.core.windows.net
> productionresultssa40.blob.core.windows.net productionresultssa41.blob.core.windows.net
> productionresultssa42.blob.core.windows.net productionresultssa43.blob.core.windows.net
> productionresultssa44.blob.core.windows.net productionresultssa45.blob.core.windows.net
> productionresultssa46.blob.core.windows.net productionresultssa47.blob.core.windows.net
> productionresultssa48.blob.core.windows.net productionresultssa49.blob.core.windows.net
> productionresultssa100.blob.core.windows.net productionresultssa101.blob.core.windows.net
> productionresultssa102.blob.core.windows.net productionresultssa103.blob.core.windows.net
> productionresultssa104.blob.core.windows.net productionresultssa105.blob.core.windows.net
> productionresultssa106.blob.core.windows.net productionresultssa107.blob.core.windows.net
> productionresultssa108.blob.core.windows.net productionresultssa109.blob.core.windows.net
> productionresultssa110.blob.core.windows.net productionresultssa111.blob.core.windows.net
> productionresultssa112.blob.core.windows.net productionresultssa113.blob.core.windows.net
> productionresultssa114.blob.core.windows.net productionresultssa115.blob.core.windows.net
> productionresultssa116.blob.core.windows.net productionresultssa117.blob.core.windows.net
> productionresultssa118.blob.core.windows.net productionresultssa119.blob.core.windows.net
> productionresultssa120.blob.core.windows.net productionresultssa121.blob.core.windows.net
> productionresultssa122.blob.core.windows.net productionresultssa123.blob.core.windows.net
> productionresultssa124.blob.core.windows.net productionresultssa125.blob.core.windows.net
> productionresultssa126.blob.core.windows.net productionresultssa127.blob.core.windows.net
> productionresultssa128.blob.core.windows.net productionresultssa129.blob.core.windows.net
> productionresultssa130.blob.core.windows.net productionresultssa131.blob.core.windows.net
> productionresultssa132.blob.core.windows.net productionresultssa133.blob.core.windows.net
> productionresultssa134.blob.core.windows.net productionresultssa135.blob.core.windows.net
> productionresultssa136.blob.core.windows.net productionresultssa137.blob.core.windows.net
> productionresultssa138.blob.core.windows.net productionresultssa139.blob.core.windows.net
> productionresultssa140.blob.core.windows.net productionresultssa141.blob.core.windows.net
> productionresultssa142.blob.core.windows.net productionresultssa143.blob.core.windows.net
> productionresultssa144.blob.core.windows.net productionresultssa145.blob.core.windows.net
> productionresultssa146.blob.core.windows.net productionresultssa147.blob.core.windows.net
> productionresultssa148.blob.core.windows.net productionresultssa149.blob.core.windows.net
> productionresultssa150.blob.core.windows.net productionresultssa151.blob.core.windows.net
> productionresultssa152.blob.core.windows.net productionresultssa153.blob.core.windows.net
> productionresultssa154.blob.core.windows.net productionresultssa155.blob.core.windows.net
> productionresultssa156.blob.core.windows.net productionresultssa157.blob.core.windows.net
> productionresultssa158.blob.core.windows.net productionresultssa159.blob.core.windows.net
> productionresultssa160.blob.core.windows.net productionresultssa161.blob.core.windows.net
> productionresultssa162.blob.core.windows.net productionresultssa163.blob.core.windows.net
> productionresultssa164.blob.core.windows.net productionresultssa165.blob.core.windows.net
> productionresultssa166.blob.core.windows.net productionresultssa167.blob.core.windows.net
> productionresultssa168.blob.core.windows.net productionresultssa169.blob.core.windows.net
> productionresultssa170.blob.core.windows.net productionresultssa171.blob.core.windows.net
> productionresultssa172.blob.core.windows.net productionresultssa173.blob.core.windows.net
> productionresultssa174.blob.core.windows.net productionresultssa175.blob.core.windows.net
> productionresultssa176.blob.core.windows.net productionresultssa177.blob.core.windows.net
> productionresultssa178.blob.core.windows.net productionresultssa179.blob.core.windows.net
> productionresultssa180.blob.core.windows.net productionresultssa181.blob.core.windows.net
> productionresultssa182.blob.core.windows.net productionresultssa183.blob.core.windows.net
> productionresultssa184.blob.core.windows.net productionresultssa185.blob.core.windows.net
> productionresultssa186.blob.core.windows.net productionresultssa187.blob.core.windows.net
> productionresultssa188.blob.core.windows.net productionresultssa189.blob.core.windows.net
> productionresultssa190.blob.core.windows.net productionresultssa191.blob.core.windows.net
> productionresultssa192.blob.core.windows.net productionresultssa193.blob.core.windows.net
> productionresultssa194.blob.core.windows.net productionresultssa195.blob.core.windows.net
> productionresultssa196.blob.core.windows.net productionresultssa197.blob.core.windows.net
> productionresultssa198.blob.core.windows.net productionresultssa199.blob.core.windows.net
> ```
>
> </details>
>
> For each authenticated API request, the GitHub provider reads and uses the operator's existing GitHub CLI login within the sending process. It clears its login capture and removes its request authorization when the request ends. It never logs, stores, or records the login. .NET's own HTTP and TLS buffers can retain the login's bytes until the runtime reuses them. Its private in-process diagnostic sources are within the operator's account boundary. Code that can read the process memory or subscribe to those sources in the process acts with the operator's access. The provider requires the sending process to start with diagnostic attachment and startup EventPipe file tracing off. A process without those startup settings is refused before login lookup, connection, or dispatch handoff. Changing the environment of an already running process cannot disable its startup diagnostics.
>
> General GitHub workflow verification keeps the 0.9.6 GitHub CLI behavior. It reads a plain `OWNER/REPO` with a positive run number using `gh api` on GitHub.com, and uses `gh run view` with the original `-R` selector when that read does not establish an observation or when the address has another form. Its no-run message omits any login in the address or names the resource when the login cannot be removed safely. The exact host restrictions below apply to release proof requests.
>
> Metadata and pagination stay on `api.github.com`. The transport checks HTTPS and the signed authority on each request and redirect. Cross-host continuation applies only to job log and release asset downloads, with the host set for each. Those external downloads receive no GitHub authorization header. Evidence keeps each followed hop's source authority, destination authority, and HTTP status. Signed download address paths, query strings, and fragments stay out of evidence and output. A redirected asset, including the checksum manifest, must match a trusted digest of its exact bytes. [GitHub CLI login token lookup](https://cli.github.com/manual/gh_auth_token)
>
> Refusals name the affected host for undeclared or out-of-route authorities, non-HTTPS requests, and redirect loops. A possible workflow handoff keeps the original identity fenced for observation. The runtime judges hosted evidence before recording an ordinary intent's missing-receipt uncertainty. An ordinary failed run can be recorded from its exact receipt and stays fenced against a new dispatch. With the general GitHub proof, observe again if the same run is repeated. A verified ordinary pre-handoff refusal can lead to a fresh rendered approval. Publication observation requires the accepted candidate's exact provider, destination, build, and artifacts. Followed redirects are recorded separately in a signed format-3 release observation pinned to the exact publication.

## docs/api-v1.md

### In "Operations", after the table containing `POST /v1/releases/observe`

> From 0.9.7, live release submission and resumption run on the runtime's machine and require the current operator. The current operator also observes live release builds and records their publication. The separate `withdrawal` mode observes the original draft deletion under the deletion intent's record authority after its dispatch or uncertainty is recorded. `POST /v1/releases/recover` accepts `previewRecovery` for a read-only preview, `resume` with the exact stop ID for a checked operator claim, or `reconcile` to fence resumption before looking up a possible external dispatch. Send only one mode at a time. Continue to use `POST /v1/releases/observe` for ordinary observation, cancellation and withdrawal. An older runtime refuses the recovery route. Start a runtime that supports release recovery before retrying the request. A recovery response can carry the exact stop, its evidence status, the current request and the authorized next action. Complete review material is returned over the local daemon connection only when the preview authenticates the addressed operator's admitted device and the runtime verifies the retained rendering. `POST /v1/releases/check` remains the read-only admission check.

## docs/api-compatibility-0.9.7.md

### With additive changes to the release observation contract

> Release observation uses format-3 records. The SDK's release observation methods send recovery preview, resume and reconciliation through the new `POST /v1/releases/recover` route. The serving runtime must support that route. A response can include the exact release recovery state. The addressed operator can open a complete rendering through the signed local daemon preview when the runtime verifies the retained evidence.
