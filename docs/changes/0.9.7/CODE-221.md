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
> names it, and the pre-push guard prints it. Status, progress and the operator
> list show the effective approval for that repository.
