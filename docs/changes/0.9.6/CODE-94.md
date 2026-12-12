# CODE-94: Run independent runtime test classes in parallel

## docs/limitations-and-platforms.md

### In "Platforms and the release workflow", after the paragraph beginning "A passing release run supplies this automation evidence"

> From 0.9.6 (CODE-94), the runtime suite can run classes with isolated test homes in parallel within each test share.
> Tests that need exclusive access to process-wide state, operator record tests with a real one-second polling window,
> and the 20,000-record load budget run in serial collections.
> Test fixtures supply synthetic worker inventories in the test process. Native inventory tests probe the stand-in executable.
> Run fixtures bound how long tests wait for settlement and teardown. A stalled status read or observation can finish
> after the test stops waiting. Delayed teardown removes fixture keys from the home that created them.
> Native probes use their standard limits.
> The audit exception tests release the stand-in after observing the reader warning for the selected invocation.
> Stream holders exit when their test host exits, including when a control observes an earlier pipe leader exit.
> The tests match each reported process ID and start time to the corresponding host or pipe leader started by the fixture.
