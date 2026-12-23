# CODE-221: Require approval for a looser repository trailer

## docs/operator-guide.md

### In "28. Operator records and checked changes", after the per-repository settings paragraph

> From 0.9.7, an exact repository trailer needs a `messages.trailer` relaxation
> if a commit carrying only that line would miss a required estate line or
> fail to provide a line from any required alternatives group. Record the
> reason and the operator's earlier decision in a marked revision the operator
> signs. The write is refused without approval. Previously stored revisions
> still validate and use the estate's current trailer requirements while a
> looser repository line lacks approval.
> When the relaxation is used, the checked push, merge and observation evidence
> names it, and the pre-push guard prints it. When the runtime confirms the
> pinned landing after a merge retry, the pull-request observation records the
> original dispatch's trailer approval. Status, progress and the operator list
> show an exact trailer relaxation while its approval is valid and the
> replacement remains looser than the estate's current requirements. An agent
> session that can read the declaration sees its reason, with credential-shaped
> text redacted, and its decision ID even when the decision record is withheld.
