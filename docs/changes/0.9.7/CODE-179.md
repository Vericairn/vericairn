# CODE-179: Operator recovery for a held release

## docs/operator-guide.md

### In "Presence prompts, announced and counted (0.9.3)", replace the row beginning "| `release observe` of a finished build (`candidate`) |"

> | `release observe` of a finished build (`candidate`) | 2 when recording the successful operation revision and its candidate. An exact receipt for a failed run records only the failed outcome. An ordinary intent without a receipt that is still `not-started` records uncertainty first. A verified non-dispatch stop stays held with no new record. Reconciliation of a possible handoff on a stop can add an uncertainty revision after the exact run and draft are verified. | 1 where the runtime signs two or more records under a session. A single signature keeps its own check. |

### In the software release procedure, before submitting the build

> Under PROC-25, the operator approves the exact commit and creates a GitHub tag dedicated to dispatch. Read it back with its active repository tag ruleset. The ruleset must explicitly include the full tag ref, forbid updates and deletion, and have no exclusions or bypass actors. Use a reviewed release flow revision that assigns live submission and observation to the current operator and pins the full `refs/tags/<name>` and reviewed commit. The dispatch tag can differ from the version tag the workflow uses for its draft.
>
> Immediately before submitting the workflow call, the runtime reads the selected tag, its protection and its commit from GitHub. Use credentials whose ruleset readback includes the bypass list. A missing or unreadable tag, unverified protection, or a commit mismatch holds dispatch and reports what to repair in both human and JSON output. The runtime uses the full tag ref for the workflow call. The operator creates and manages the tag and its protection.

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

> From 0.9.7, the current operator submits a live release or resumes an approved stop on the runtime's machine. The current operator also observes the build and publication. `release submit --check` remains a read-only admission preview. Live submission resolves the provider and settings, checks the exact product, commit, living documents and applicable policies, and records the intent before dispatch. Observation uses the original provider and destination. A release candidate requires a complete draft and the provider evidence for that dispatch. The GitHub provider verifies the exact run, draft and artifact evidence for a candidate even when the dispatch returned a direct run receipt. Ordinary observation can record a completed failed run from an exact dispatch receipt. That outcome yields no candidate and supplies no retry authority. Acceptance and publication remain separate operator decisions. `release observe --withdrawal` follows the deletion intent's record authority after the operator records the draft deletion dispatch or its uncertainty.

### In "Release procedure", replace the two paragraphs beginning "FIX-15 claims" and "A gh refusal before workflow-command launch"

> A release stop with verified non-dispatch stays held for the current request. Use `release observe --check --device <device-id> --version <version> --product <product-id> --by <operator-id>` on the runtime's machine to open the exact material over its local daemon. Use the admitted device of the addressed operator. The runtime checks the request's audience and retained material before returning a complete rendering. The preview records and dispatches nothing. When the rendering is available, review the product, version, workflow, inputs, provider, destination, ref, commit and carried evidence. Approve the current request with `vericairn --embedded operator done <request-id> --expected <request-hash> --by <operator-id>` and verified presence. Run `vericairn release observe --version <version> --by <operator-id> --resume <operation-id>` to request a checked resume. The dispatching runtime rechecks current admission, the exact approval and local proof of non-dispatch, then claims the release once. It preserves the original stop in signed history.
>
> If a dispatch may have occurred, keep the original provider, destination and version fenced and observe that identity. Use `release observe --reconcile` when external dispatch may have occurred despite a verified local hold. It fences local resumption before the lookup. A receipt with no run ID or an interruption during provider handoff requires reconciliation. An active provider call must return before cancellation or reconciliation can proceed. Cancellation records a disposition. Another dispatch requires verified non-dispatch of the earlier attempt under the original identity.
>
> Workbench and Remote keep the exact release recovery action visible while provider proof or candidate recording is pending. Workbench offers the available action on the dispatching runtime. Remote can hand the exact operation and request to the desktop.

## docs/limitations-and-platforms.md

### In "Release dispatch and bounded commands", replace the paragraph beginning "FIX-15 claims"

> From 0.9.7, the release runtime reserves the exact provider, destination and version before handing off dispatch. A stop with verified non-dispatch stays held for the operator's rendered approval and explicit resume. The dispatching runtime is responsible for the proof of non-dispatch and the one-use claim. A missing receipt, unavailable local proof, or a call that may have reached the provider keeps that identity fenced across process restart. Observe the original provider and reconcile its evidence. Cancellation records a disposition. Another dispatch requires verified non-dispatch for the original identity. An active provider call must return before cancellation or reconciliation can proceed.

### In "Release dispatch and bounded commands", replace the paragraph beginning "A gh refusal before workflow-command launch"

> A provider refusal that verifies that no dispatch occurred can be recorded as a known refusal. Interruption once the request may have been sent leaves the provider outcome uncertain. Qualify the dispatching runtime and fence former dispatch authority before relying on its local proof. Reconcile a possible handoff under its original provider identity.

### In "Other limitations and artifacts", replace the first three sentences of the paragraph beginning "The GitHub Releases provider runs"

> The GitHub Releases provider uses the runtime user's `gh` login on `github.com`. It uses the run receipt returned by the dispatch command when available. Its declared first-party `proof-profile` is `vericairn-release-v1`. For `release.yml`, the provider verifies the pinned run, `package.yml`, the versioned run artifact and the `Checksums and notes` step of the successful `package / package` job. It compares those checksums to the exact draft's checksum file and GitHub's uploaded asset digests. This proof is required for a candidate even with a direct run receipt. Missing or ambiguous evidence leaves the candidate pending. An unsupported profile is named in the refusal.

## docs/api-v1.md

### In "Operations", after the table containing `POST /v1/releases/observe`

> From 0.9.7, live release submission and resumption run on the runtime's machine and require the current operator. The current operator also observes live release builds and records their publication. The separate `withdrawal` mode observes the original draft deletion under the deletion intent's record authority after its dispatch or uncertainty is recorded. `POST /v1/releases/observe` accepts `previewRecovery` for a read-only preview, `resume` with the exact stop ID for a checked operator claim, or `reconcile` to fence resumption before looking up a possible external dispatch. Use each recovery mode separately from cancellation and withdrawal. A recovery response can carry the exact stop, its evidence status, the current request and the authorized next action. Complete review material is returned over the local daemon connection only when the preview authenticates the addressed operator's admitted device and the runtime verifies the retained rendering. `POST /v1/releases/check` remains the read-only admission check.

## docs/api-compatibility-0.9.7.md

### With additive changes to the release observation contract

> The release observation operation uses format-3 records and adds optional recovery preview, resume and reconciliation fields. Its response can include the exact release recovery state. The addressed operator can open a complete rendering through the signed local daemon preview when the runtime verifies the retained evidence.
