# CODE-100: Scan advertised history before recording a repository as public

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "`changes push`, `open`, `merge` and `observe` require repository-write authority"

> From 0.9.7, request publication against the exact repository resource and name
> its host destination. Run `vericairn changes scan --history --product <product-id>
> --repository <key> --by <principal-id>` on the runtime's machine. For any
> registered repository, use its resource record ID with `--repository` and omit
> `--product`. A signed `change-scan` operation records an aggregate result for
> all advertised refs. The scan fetches directly from the remote if the
> registered clone is shallow or partial. It reports each finding's object ID,
> kind of place and rule. Use the Git commands in the checked repository changes
> guide to inspect the object locally. A finding blocks publication in 0.9.7,
> including when local review determines it contains harmless text. In a
> repository recorded as public, a finding does not hold a push, unless the pushed
> branch has one that the target does not have. Start a new branch from the target
> then. Revoke a real credential first. If the host does not show the repository
> to the public yet, keep it private there until a scan passes.
>
> Review the remaining host content, record a resource revision with public
> visibility, and only then change the host's visibility to public. A revision
> that makes a repository public or moves a public repository to another
> destination needs a passing scan of the destination's current refs. Where
> a visibility reader is available, the runtime asks the host about that
> destination. The addressed operator closes the request with `operator done`
> after the provider confirms public visibility. `operator act` lists the
> separate close command. A public registration requires a public host and
> public visibility in any existing repository resource that can name the same
> repository. The write compares each location field of one record with each
> field of the other, also if the private resource's declared provider cannot
> resolve it. If the records share one field and otherwise name different
> repositories, correct the record that is wrong. A private resource that holds
> only a root commit refuses a registration with the same root commit until its
> own HTTPS address or GitHub name is recorded. Two resources that each have a
> name or an address are never matched by the root commit alone. For a host
> without a visibility reader, register the repository as private, scan its
> history and revise the record directly. If the resource records only a root
> commit, add the HTTPS address or GitHub name and register the clone first.
> For a product's GitHub declaration, record the GitHub `owner/name` and point
> the declaration at the revised private resource before scanning. If the
> declared resource holds only the address, the scan and the guard refuse and
> name the field to record. A repository on a host that no installed provider
> serves needs no declaration, and both refusals name what to remove.
>
> The guard and checked dispatch refuse when the host reports public but the
> resource does not. If only one branch other than the target, or only a tag, then
> holds a finding, delete it at the host and scan again, because the guard refuses
> its deletion too. If the target holds one, do not delete the target: keep the
> repository private at its host, or make it private there again. A checked push
> also refuses if visibility is unavailable.
> The public disclosure hold applies when the resource records public visibility
> or the host reports it. When the guard cannot read visibility, it reports
> that it applied the public hold. The estate's outside-record check still
> requires either the record or the host to say public. For a guarded push,
> public visibility in any current resource that can name the repository requires
> a completed scan of that public resource. If that resource or the clone's own names a
> second repository, so that the scan would read the wrong one, the guard refuses
> the push until the record is corrected.
>
> A repository that was already public at registration or upgrade needs one
> completed scan of its whole history on record before its first guarded or
> checked push. `change.public-unscanned` names the command to run, whether the
> repository is declared or undeclared. One completed scan is enough, whatever it
> finds. An incomplete or stopped scan, or the scan of another repository, admits
> nothing. Branches, tags and pull requests that appear on the host later ask for
> no new scan, so a new one is worth running now and then. The scan of a push
> covers every commit that the target does not hold, and a finding there refuses it.
> It reads the files of those commits, their messages, and the names and addresses
> of the people in them. Only a scan of the whole history reads
> the names of files, folders, branches and tags. If the
> estate has blocked terms, old commit messages that hold one are findings of the
> scan too.
>
> `operator record` looks for that scan before it signs anything, and for a workflow
> that the checked-out branch would bring to the target and the workflow policy
> refuses. A refusal there leaves no signature, commit, branch or unfinished action.
> Run the scan that it names, then the same command again: the commit of your record
> takes the scan's own signed record along. An action that was signed before meets the
> refusal at its push. Run the scan, leave its record in the clone, and repeat the
> command with `--reconciliation`. The push still judges everything itself. For a
> push of your own commits from the estate's clone, the guard's answer says to commit
> the scan's record on the branch before you push again.
>
> A target audit pins the resource revision used for the visibility comparison.
> It raises a visibility ask only when the host reports public and the resource
> records another visibility. Other differences remain in the audit evidence.
> See [Make a repository public](changes.md#make-a-repository-public-097).

## docs/limitations-and-platforms.md

### In "Checked changes and operator actions", after the paragraph beginning "Checked pushes need an installed Gitleaks scanner"

> From 0.9.7, a repository history scan covers Git objects reachable from
> advertised refs, including content, file and folder names across history, all
> commit headers and messages, tag messages, and all advertised ref names.
> Each distinct file or folder name is checked once and reported at the first
> object that holds it in scan order. The estate's blocked terms and active
> disclosure hold keys are checked in commit messages, branch and tag names,
> and tag messages, including names stored in tag objects and tag messages
> embedded in merge commits. The name and the address of an author, committer or
> tagger are read on lines of their own, and so are those in `Co-authored-by`,
> `Signed-off-by` and similar trailers. In a repository recorded as public,
> one completed scan admits the pushes that follow. It says nothing about branches,
> tags and pull requests that appear on the host later. The scan of a push reads
> less: no names of files, folders, branches or tags. Review objects unreachable
> from those refs, pull-request, issue and discussion text, release assets,
> Actions logs and artifacts, and the wiki on the host. Review the repositories
> that submodules point to, the contents of compressed archives, and files kept
> in large-file storage separately. The scan does not fetch submodule repositories
> or large-file payloads, and it does not unpack archives.

## docs/api-v1.md

### In "Checked repository changes (0.8.0)"

> From 0.9.7, `POST /v1/changes/scan` takes `ChangesScanRequest` with the acting
> principal in `by`. Supply `product` and, when the product has several
> repositories, a declaration key in `repository`. To scan by registered
> resource record ID, supply the ID in `repository` and omit `product`. The SDK
> methods are `ChangesScan` and `ChangesScanAsync`. The shared `ChangeResponse`
> returns the signed `change-scan` operation when the runtime records an
> observation. When it finds material to review, `historyFindings` names the
> `objectId`, `kind` and `rule` of each finding. `message` says whether the
> findings keep the repository from being recorded as public or, if it is recorded
> so, which push they hold. The record's aggregate evidence
> includes `tool`, `version`, `verdict`, `refsDigest` and `findingCount` when
> available. A passing scan of a nonpublic
> repository also pins that exact resource revision in its target.
>
> To close a repository publication, the addressed operator uses
> `POST /v1/operator/requests/{id}/done` without a link. The runtime confirms
> public visibility on the host and pins the public resource revision. The ready
> act response carries separate close guidance for these requests in `held`.

## docs/api-compatibility-0.9.7.md

### Under the 0.9.7 changes

> CODE-100 adds `POST /v1/changes/scan`, its typed SDK methods and the
> `change-scan` operation action. The scan accepts a declared repository key
> with its product ID or a registered repository resource ID. A revision that
> makes a repository public or moves a public repository to another destination
> needs a signed passing scan matching the current advertised refs.
> A new public registration must agree with the host's visibility and with every
> current repository resource that can name the same repository in any of its
> location fields, or that holds only the same root commit. A repository
> publication closes through the
> existing done route with a live host observation and pins the public revision
> and hash in `repositoryVisibility`. It appears as held in the ready act
> response with its separate close command. A checked push observes host
> visibility before dispatch and can return `change.visibility-mismatch` or
> `change.visibility-unavailable`. A guarded or checked push to a public
> repository without one completed scan on record returns
> `change.public-unscanned`, and so does a resource revision to public without a
> passing scan of the current refs.

## Design

Checked changes § 9, “Push safety.”
