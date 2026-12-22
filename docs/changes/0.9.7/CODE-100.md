# CODE-100: Scan advertised history before recording a repository as public

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, request publication against the exact repository resource and name
> its host destination. Run `vericairn changes scan --history --product <product-id>
> --repository <key> --by <principal-id>` on the runtime's machine. The signed
> `change-scan` operation provides an aggregate result for all advertised refs.
> Review the remaining host content, record a resource revision with public
> visibility, and only then change the host's visibility to public. Every
> repository revision that makes the resource public needs a passing scan that
> matches the current advertised refs. The runtime refuses with
> `change.public-unscanned` when the scan is missing or no installed pack can
> verify publication. Complete the request when the provider confirms
> public visibility. A checked push refuses if host visibility is unavailable
> or the host reports public before the record does. The public disclosure hold
> applies when the resource records public visibility or the host reports it.
> The guard refuses the same host-public mismatch and applies the public hold
> if it cannot read host visibility. Registration of an already-public repository
> can precede the scan. The guard and checked dispatch require a passing signed
> `change-scan` receipt matching the current advertised refs for a repository
> already public at registration or at upgrade. If the receipt is missing or
> stale, `change.public-unscanned` names the receipt and the scan command above.
> Only a successful checked push made after registration or upgrade, with its
> own observed remote head, establishes the first push. Until then a plain
> guarded push also needs a matching receipt. Later pushes still scan their
> outgoing range. A repository first made public through the publication write
> check proceeds with the outgoing-range scan even if refs moved after publication.
> For a bound SSH remote, the guard reads the first-push advertisement from
> that same remote. A target audit pins the ID and hash of the resource revision
> used for the visibility comparison alongside its original declaration pin.
> An operator ask about visibility drift cites that exact signed audit.
> On a runtime with no installed check policy, `changes audit` completes when the
> declaration approves `hostStatus: none`, whether or not a checked merge has
> landed on the target, because such an audit needs no evidence of the host's rules.
> See [Make a repository public](changes.md#make-a-repository-public-097).

## docs/limitations-and-platforms.md

### In "Checked changes and operator actions", after the paragraph beginning "Checked pushes need an installed Gitleaks scanner"

> From 0.9.7, a repository history scan covers the Git objects reachable from
> advertised refs. Review objects unreachable from those refs, pull-request,
> issue and discussion text, release assets, Actions logs and artifacts, and
> the wiki on the host. The runtime can refuse the public resource revision and
> detect a host-first change during a guarded push, a checked push or a target
> audit. The operator controls the host visibility setting.

## docs/api-v1.md

### In "Checked repository changes (0.8.0)"

> From 0.9.7, `POST /v1/changes/scan` accepts a `ChangesScanRequest` with the
> current `product` id, the acting principal in `by` and the `repository`
> declaration key when the product has multiple entries. The SDK methods are
> `ChangesScan` and `ChangesScanAsync`. The shared `ChangeResponse` returns the
> signed `change-scan` operation when the runtime records an observation. The
> receipt's aggregate scan evidence includes `tool`, `version`, `verdict`,
> `refsDigest` and `findingCount` when available. A passing scan made while
> the repository is recorded nonpublic also pins that exact resource
> revision in its target.

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-100 adds `POST /v1/changes/scan`, its typed SDK methods and the
> `change-scan` operation action. A resource revision changing repository
> visibility to public needs a signed passing scan matching the current
> advertised refs. The runtime refuses with `change.public-unscanned` when no
> installed pack judges the revision. Completed repository publication requests
> record the public revision and hash in `repositoryVisibility`. A checked push
> observes host visibility before dispatch and can return
> `change.visibility-mismatch` or `change.visibility-unavailable`. A missing or
> stale first-push receipt for a repository already public at registration or
> upgrade also returns `change.public-unscanned`.

## Design

Checked changes § 9, “Push safety.”
