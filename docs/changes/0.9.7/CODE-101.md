# CODE-101: A workflow policy check before a push

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the paragraph beginning "From 0.9.4 a push covers every commit its target does not hold"

> From 0.9.7, `operator record` makes the checked push for the record it
> commits. `changes push` records a held intent and renders the outgoing
> material it can verify. When the covered range changes a file under
> `.github/workflows/` or `.github/actions/`, or changes the selected allow
> list, the checked push and pre-push guard check the exact committed head
> before transport. External actions and reusable workflows need listed full
> commit pins. Container actions use digest-only entries. The check reads local
> composite actions and reusable workflows from that tree, requires top-level
> workflow permissions, and refuses `write-all`, `pull_request_target` and
> `workflow_run`.
>
> The check reads workflow and action YAML with its pinned reader, YamlDotNet
> 18.1.2. The pin moved from 16.3.0 because of advisory GHSA-r5w3-c3gf-w53h.
> The new version reads two shapes that 16.3.0 refused as invalid YAML (a
> literal block whose first line holds two or more spaces and nothing else, up
> to the content's indentation, and an empty key in or after a nested block).
> The check judges a file with either shape like any other file. It refuses a file that
> repeats an empty key in a nested mapping as it refuses any duplicate key,
> including a repeat that 16.3.0 could miss.
>
> A head with workflows needs `.github/workflows/actions.allow` or the path
> selected by the repository's `settings.workflows.allowList`.
> To use `workflows: none`, the operator signs the reader-marked product revision
> with a recorded reason and decision. The checked send
> reports a policy refusal as `change.workflow-policy`. The guard reports
> `guard.workflow`.
>
> The Vericairn product's CI and the push check apply the same offline rules
> on the same committed tree, including the requirement for recorded GitHub
> owner and repository IDs that agree across entries for the same owner or
> repository. Both checks read the allow list as UTF-8 and interpret its initial
> byte order mark and whitespace at entry edges the same way. The workflow
> companion lists the validated pins across those formats and LF, CRLF, or CR
> line endings. CI also verifies the identities and commits with GitHub.
> Pull-request CI judges the branch merged with its target. The push check
> covers only the proposed branch head. See [Workflow policy](changes.md#workflow-policy-097).
