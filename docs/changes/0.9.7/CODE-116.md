# CODE-116: Progress exports for dashboards

## docs/operator-guide.md

### After the paragraph beginning "`vericairn progress` is the report of where the estate stands"

> From 0.9.7, a dashboard can select a release and sections with `vericairn progress --release` and `--section`, write a single section as CSV, and count recorded activity over an explicit UTC window with `vericairn progress metrics`. A progress target keeps selected sections current in a file or posts them to an HTTPS webhook when its triggers fire. A private JSON file target can carry the metrics window beside the selected progress sections. See [Progress targets](progress-targets.md) for the data shapes and a dashboard that reads them.
> CSV quotes and prefixes formula-leading cells with an apostrophe. A webhook skips an unchanged snapshot after a successful post to the same endpoint and shows only that endpoint's scheme and host. A connection refusal or TLS handshake failure has a known outcome. An unconfirmed delivery is uncertain.
> If a webhook receiver loses a confirmed snapshot, stop any follower, remove and recreate the target, then refresh it to post the snapshot again.

## docs/api-compatibility-0.9.7.md

### In the additive changes

> The CLI projects existing `vericairn.progress/1` sections into selected JSON or single-section CSV. The standalone `vericairn.metrics/1` output counts records over an inclusive start and exclusive end. The existing progress fields and the API, SDK and MCP operations remain compatible.
