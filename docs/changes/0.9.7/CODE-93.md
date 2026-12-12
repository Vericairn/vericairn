# CODE-93: Less work per embedded command

## docs/limitations-and-platforms.md

### In "Reads on a large estate (0.9.4)", after the paragraph ending "as it is then."

> From 0.9.7, loading records leaves the live database unchanged. The runtime
> keeps a repository's record-file snapshot in memory and refreshes it from the
> working tree. A writer reads its record files once under the write lock and
> updates that snapshot as it stores records. Each judgment still validates the
> records against its own model, using a goal and assignment index to find the
> agent runs it needs. The packaged command line disables tiered profile-guided
> optimization to reduce the CPU cost of short-lived commands.
