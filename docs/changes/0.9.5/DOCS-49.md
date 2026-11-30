# DOCS-49: The tally release worked example

## docs/operator-guide.md

### In "The software release and upgrade flows (0.9.2)", after the paragraph beginning "From 0.9.2 (PROC-07) the software pack ships two flows"

> From 0.9.5 (DOCS-49), the [tally release walkthrough](software.md#worked-example-of-releasing-tally-020) follows a prose-scoped carrier on the software release flow. It shows a refused activation, a routed brief with typed paths, repository and instruction-file reviews, and a saved `goal step --check --json` preview passed back with `--basis` at each agent dispatch. It follows the documentation and submission gates through review and acceptance of the exact candidate. The reviewer reads that candidate with `record_get`, passing the candidate record ID in `id` from the reviewer's MCP session. The walkthrough also shows how to withdraw the draft.
>
> The CLI journey and the Workbench release check use the same tally checkout path on Linux, macOS and Windows, applying each platform's directory separators.
>
> The package smoke runs each journey variant in its own test process so the tally variants and the services variant can run concurrently within the smoke step's deadline. Its report gives the time allowed and the time taken by each completed variant, and names the attempt and last started step on timeout.
