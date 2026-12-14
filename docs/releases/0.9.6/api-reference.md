# API reference

The retained OpenAPI document supplies every field below. Field paths are JSON Pointers; absent values are not inferred.

## `GET /v1/asks`

| Recorded field | Value |
|---|---|
| &#47;operationId | getAsks |
| &#47;parameters&#47;0&#47;description | The principal asked&#44; by id&#59; every principal when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | to |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | What waits on a principal &#40;to&#41;&#44; or on every principal&#58; the asks still open or notified&#44; oldest first&#44; at most three delivered to each with the recommendation first and the consequence of leaving it unanswered&#44; the rest waiting in order &#40;vericairn&#46;asks&#47;1&#41;&#46; Reading it answers nothing&#58; an ask is answered by a decision of the principal it is put to that names it&#44; never by waiting&#46; |

## `GET /v1/attention`

| Recorded field | Value |
|---|---|
| &#47;operationId | getAttention |
| &#47;parameters&#47;0&#47;description | The requesting principal&#59; defaults to the device principal or local operator&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | principal |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionResponse |
| &#47;responses&#47;200&#47;description | Principal&#45;scoped presentation state only&#46; Acknowledgment signs no record&#44; never resolves or hides an item&#44; and requires the current notice revision&#46; A paired write is kept in the local&#45;network ledger without requiring a presence&#45;free signer&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Observe the requesting principal&#39;s attention&#44; including acknowledged items&#44; with source freshness and independent presentation state&#46; |

## `POST /v1/attention/acknowledge`

| Recorded field | Value |
|---|---|
| &#47;operationId | postAttentionAcknowledge |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionAcknowledgeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionAcknowledgeResponse |
| &#47;responses&#47;200&#47;description | Principal&#45;scoped presentation state only&#46; Acknowledgment signs no record&#44; never resolves or hides an item&#44; and requires the current notice revision&#46; A paired write is kept in the local&#45;network ledger without requiring a presence&#45;free signer&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Acknowledge the exact current notice for the requesting principal&#46; Stores unsigned presentation state&#44; never a record or a resolution&#59; retained in the local&#45;network write ledger&#46; |

## `POST /v1/changes/merge`

| Recorded field | Value |
|---|---|
| &#47;operationId | postChangesMerge |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesMergeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record intent and checks&#44; refuse missing or unsuccessful checks&#44; merge pinned to the head&#44; and observe the target run&#46; A failure raises an operator ask&#46; |

## `POST /v1/changes/observe`

| Recorded field | Value |
|---|---|
| &#47;operationId | postChangesObserve |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesObserveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Observe a change at its original provider and head&#44; cancel its intent&#44; or resume a stopped intent with a rendered operator approval&#46; |

## `POST /v1/changes/open`

| Recorded field | Value |
|---|---|
| &#47;operationId | postChangesOpen |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesOpenRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record intent and open a pull request from an exact head with a recorded successful scanned push&#46; |

## `POST /v1/changes/push`

| Recorded field | Value |
|---|---|
| &#47;operationId | postChangesPush |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesPushRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record intent&#44; scan exactly the commits&#44; then push the pinned head with a remote lease and record its observed outcome&#46; Requires repository&#45;write authority&#46; |

## `GET /v1/check`

| Recorded field | Value |
|---|---|
| &#47;operationId | getCheck |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Validate and run the repository checks&#46; |

## `GET /v1/communication`

| Recorded field | Value |
|---|---|
| &#47;operationId | getCommunication |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | recipient |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | assignment |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | progress |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | status |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | decision |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | result |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | handoff |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The effective recipient profile with every contributing revision&#44; conflicts and freshness&#46; Query values override this view only&#46; No record is authored&#46; |

## `POST /v1/communication`

| Recorded field | Value |
|---|---|
| &#47;operationId | postCommunication |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CommunicationSetRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Replace or reset one scoped communication profile with its expected prior hash&#46; Only its owner or an explicit delegate may change it&#59; stale edits return conflict&#46; |

## `POST /v1/communication/delegations`

| Recorded field | Value |
|---|---|
| &#47;operationId | postCommunicationDelegations |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CommunicationDelegateRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | A person grants or revokes permission to change one scope of their communication setting&#44; with the expected prior hash&#46; |

## `GET /v1/companions`

| Recorded field | Value |
|---|---|
| &#47;operationId | getCompanions |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionsResponse |
| &#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Installed readable coverage&#44; exact collection snapshots and declared destinations&#59; no adoption is inferred&#46; |

## `GET /v1/companions/compare`

| Recorded field | Value |
|---|---|
| &#47;operationId | getCompanionsCompare |
| &#47;parameters&#47;0&#47;description | item or nested list at a revision&#59; current or all&#45;revisions at a snapshot&#46; Comparison selects a declaration or destination&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | selection |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | Exact retained source commit for a declared repository item&#59; no clone&#45;head substitution&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | commit |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;description | Internal by default&#46; A requested audience grants no access&#59; unsupported audiences are unavailable&#46; |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | audience |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionComparison |
| &#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Fresh byte and membership comparison without repair&#44; generated pins or authored clearance&#46; |

## `GET /v1/companions/render`

| Recorded field | Value |
|---|---|
| &#47;operationId | getCompanionsRender |
| &#47;parameters&#47;0&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | generator |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | item or nested list at a revision&#59; current or all&#45;revisions at a snapshot&#46; Comparison selects a declaration or destination&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | selection |
| &#47;parameters&#47;1&#47;required | true |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;description | Exact immutable record revision&#59; never follows a successor&#46; |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | revision |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;description | Exact record or manifest snapshot returned by coverage&#46; Refresh and select again if unavailable&#46; |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | snapshot |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;parameters&#47;4&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | page |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;default | 1 |
| &#47;parameters&#47;4&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;4&#47;schema&#47;type | integer |
| &#47;parameters&#47;5&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | field |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;parameters&#47;6&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | index |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;parameters&#47;7&#47;description | Internal by default&#46; A requested audience grants no access&#59; unsupported audiences are unavailable&#46; |
| &#47;parameters&#47;7&#47;in | query |
| &#47;parameters&#47;7&#47;name | audience |
| &#47;parameters&#47;7&#47;required | false |
| &#47;parameters&#47;7&#47;schema&#47;type | string |
| &#47;parameters&#47;8&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;8&#47;in | query |
| &#47;parameters&#47;8&#47;name | contract |
| &#47;parameters&#47;8&#47;required | false |
| &#47;parameters&#47;8&#47;schema&#47;default | 1 |
| &#47;parameters&#47;8&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;8&#47;schema&#47;type | integer |
| &#47;parameters&#47;9&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;9&#47;in | query |
| &#47;parameters&#47;9&#47;name | declaration |
| &#47;parameters&#47;9&#47;required | false |
| &#47;parameters&#47;9&#47;schema&#47;type | string |
| &#47;parameters&#47;10&#47;description | Exact retained source commit for a declared repository item&#59; no clone&#45;head substitution&#46; |
| &#47;parameters&#47;10&#47;in | query |
| &#47;parameters&#47;10&#47;name | commit |
| &#47;parameters&#47;10&#47;required | false |
| &#47;parameters&#47;10&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionResponse |
| &#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Render one explicitly selected authorized item or collection&#59; currentness describes its exact basis&#44; not acceptance&#46; |

## `GET /v1/companions/sources`

| Recorded field | Value |
|---|---|
| &#47;operationId | getCompanionsSources |
| &#47;parameters&#47;0&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | generator |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | item or nested list at a revision&#59; current or all&#45;revisions at a snapshot&#46; Comparison selects a declaration or destination&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | selection |
| &#47;parameters&#47;1&#47;required | true |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;description | Exact immutable record revision&#59; never follows a successor&#46; |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | revision |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;description | Exact record or manifest snapshot returned by coverage&#46; Refresh and select again if unavailable&#46; |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | snapshot |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;parameters&#47;4&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | page |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;default | 1 |
| &#47;parameters&#47;4&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;4&#47;schema&#47;type | integer |
| &#47;parameters&#47;5&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | field |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;parameters&#47;6&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | index |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;parameters&#47;7&#47;description | Internal by default&#46; A requested audience grants no access&#59; unsupported audiences are unavailable&#46; |
| &#47;parameters&#47;7&#47;in | query |
| &#47;parameters&#47;7&#47;name | audience |
| &#47;parameters&#47;7&#47;required | false |
| &#47;parameters&#47;7&#47;schema&#47;type | string |
| &#47;parameters&#47;8&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;8&#47;in | query |
| &#47;parameters&#47;8&#47;name | contract |
| &#47;parameters&#47;8&#47;required | false |
| &#47;parameters&#47;8&#47;schema&#47;default | 1 |
| &#47;parameters&#47;8&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;8&#47;schema&#47;type | integer |
| &#47;parameters&#47;9&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;parameters&#47;9&#47;in | query |
| &#47;parameters&#47;9&#47;name | declaration |
| &#47;parameters&#47;9&#47;required | false |
| &#47;parameters&#47;9&#47;schema&#47;type | string |
| &#47;parameters&#47;10&#47;description | Exact retained source commit for a declared repository item&#59; no clone&#45;head substitution&#46; |
| &#47;parameters&#47;10&#47;in | query |
| &#47;parameters&#47;10&#47;name | commit |
| &#47;parameters&#47;10&#47;required | false |
| &#47;parameters&#47;10&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionResponse |
| &#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Read the exact permitted source basis without invoking a generator&#59; local inspectors stay local&#46; |

## `POST /v1/context/brief`

| Recorded field | Value |
|---|---|
| &#47;operationId | postContextBrief |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;BriefContextRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;BriefResponse |
| &#47;responses&#47;200&#47;description | BriefResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | No work order has that key or id&#46; |
| &#47;summary | BriefResponse&#58; the measured agent brief with up to five searches&#44; as POST &#47;v1&#47;context&#47;prepare adds them&#46; Writes nothing&#46; |

## `GET /v1/context/original/{pin}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getContextOriginalPin |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | pin |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | ContextReadResponse&#58; self&#45;contained pinned identity and exact bytes from immutable records or a matching working&#45;tree document&#46; Rechecks access and hashes&#59; writes nothing&#46; |

## `POST /v1/context/prepare`

| Recorded field | Value |
|---|---|
| &#47;operationId | postContextPrepare |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ContextRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ContextResponse |
| &#47;responses&#47;200&#47;description | ContextResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | ContextResponse for a work order with up to five searches&#58; the top three new candidates of each become optional sources pinned by exact hash&#44; after the explicit selection&#44; and the manifest &#40;vericairn&#46;context&#45;manifest&#47;2&#41; records every selection&#46; Grants no authority&#59; writes nothing&#46; |

## `GET /v1/context/work/{key}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getContextWorkKey |
| &#47;parameters&#47;0&#47;description | Optional context allocation in canonical payload bytes&#44; separate from a run spending cap&#46; Mandatory originals&#44; manifest and accounting must fit or the package is refused&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | maxBytes |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;0&#47;schema&#47;type | integer |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | ContextResponse&#58; compute a deterministic work context package and exact originals&#59; writes nothing&#46; |

## `GET /v1/context/work/{key}/brief`

| Recorded field | Value |
|---|---|
| &#47;operationId | getContextWorkKeyBrief |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | recipient |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | assignment |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | progress |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | status |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | decision |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | result |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | handoff |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;parameters&#47;7&#47;description | Optional context allocation in canonical payload bytes&#44; separate from a run spending cap&#46; Mandatory originals&#44; manifest and accounting must fit or the package is refused&#46; |
| &#47;parameters&#47;7&#47;in | query |
| &#47;parameters&#47;7&#47;name | maxBytes |
| &#47;parameters&#47;7&#47;required | false |
| &#47;parameters&#47;7&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;7&#47;schema&#47;type | integer |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | BriefResponse&#58; measured agent brief&#59; mandatory originals inline&#44; named optional sources withheld unless a context allocation is given and they fit&#46; Writes nothing&#46; |

## `GET /v1/context/{manifest}/sources/{source}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getContextManifestSourcesSource |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | manifest |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | path |
| &#47;parameters&#47;1&#47;name | source |
| &#47;parameters&#47;1&#47;required | true |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | ContextReadResponse&#58; legacy manifest handles return original&#45;unavailable after access checking&#59; prepare again for a self&#45;contained pin&#46; |

## `GET /v1/decisions`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDecisions |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Current decisions&#46; |

## `GET /v1/decisions/basis`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDecisionsBasis |
| &#47;parameters&#47;0&#47;description | A full local commit of the estate repository to compare with&#59; the head observed now when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | base |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionBasisResponse |
| &#47;responses&#47;200&#47;description | DecisionBasisResponse&#58; the base&#44; the head and every design document changed since the base with its content hash&#44; or an unavailable problem&#46; Reading writes nothing&#59; a device&#45;signed answer must state the basis the runtime observes when it is prepared and written&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The estate&#39;s current basis for an answer&#58; the repository&#39;s head commit and the design documents changed since a base commit&#44; or since the head&#46; Reads the repository only&#59; writes nothing&#46; |

## `POST /v1/decisions/new`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDecisionsNew |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionNewRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionNewResponse |
| &#47;responses&#47;200&#47;description | DecisionNewResponse&#58; decision and pin receipts&#44; or a refusal&#46; A problem with receipts requires reconciliation before retrying&#46; |
| &#47;responses&#47;400&#47;description | The request cannot bind to DecisionNewRequest&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;422&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionNewResponse |
| &#47;responses&#47;422&#47;description | DecisionNewResponse&#58; decision and pin receipts&#44; or a refusal&#46; A problem with receipts requires reconciliation before retrying&#46; |
| &#47;summary | Record an operator answer with its words&#44; answer time and exact changed design document pins&#46; |

## `GET /v1/decisions/{id}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDecisionsId |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | One decision by the id of any of its revisions&#46; |

## `GET /v1/devices`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDevices |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Devices known to the estate and whether this machine holds their keys&#46; |

## `POST /v1/devices`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDevices |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceCreateRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Create a device on the runtime&#39;s machine&#46; |

## `POST /v1/devices/admit`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDevicesAdmit |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AdmitRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Admit a device&#46; |

## `POST /v1/devices/recovery`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDevicesRecovery |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRecoveryRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Make the operator&#39;s recovery device&#58; its key is written once&#44; encrypted&#44; for offline keeping&#44; and an admitted device of the operator admits it&#46; |

## `POST /v1/devices/rename`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDevicesRename |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRenameRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Rename a device&#44; keeping its identity&#46; |

## `POST /v1/devices/revoke`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDevicesRevoke |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RevokeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Revoke a device&#39;s admission from now on&#46; |

## `POST /v1/devices/rotate`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDevicesRotate |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRotateRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Give a device a new key&#44; keeping its identity&#46; |

## `GET /v1/devices/{id}/revocation-reach`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDevicesIdRevocation&#45;reach |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRevocationReachReport |
| &#47;responses&#47;200&#47;description | The serving runtime&#39;s observations of exact revocation revisions for this device&#46; An empty list means this copy holds no revocation records for it&#46; |
| &#47;responses&#47;401&#47;description | A device&#45;signed request must be signed by an admitted device acting for an operator or a principal with the administer scope &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | This copy has no device with that identity or revision id&#46; |
| &#47;summary | Read the serving runtime&#39;s revocation observations for a device&#46; On signed profiles this is an administrator&#39;s read&#46; |

## `GET /v1/documents`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDocuments |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The declared living documents with their derived state&#58; current&#44; due with every trigger newer than the latest clearance&#44; or unavailable with the contributions no installed pack provides&#46; |

## `POST /v1/documents/adopt`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDocumentsAdopt |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentAdoptRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentAdoptResponse |
| &#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Preview or attach an exact template to existing authored bytes&#46; Expected content and declaration hashes guard adoption&#59; existing checks&#44; history and migration review requirements remain in force&#46; |

## `POST /v1/documents/new`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDocumentsNew |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentNewRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentNewResponse |
| &#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Create a document and its living declaration from an exact template version&#46; Records all effective choices and explicit overrides&#59; existing files are never overwritten&#46; A receipt with a problem requires reconciliation before retrying&#46; |

## `GET /v1/documents/pass/{version}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDocumentsPassVersion |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | version |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | Product id or slug&#59; required when the version is ambiguous&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | product |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassResponse |
| &#47;responses&#47;200&#47;description | Typed response&#44; including refusals&#46; Inspect ok and problem&#59; assignment receipts alongside a problem require reconciliation before retrying&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | The documents still due for this exact publication&#44; their covered paths and release changes&#44; assignments and proposed front&#45;document patches&#46; Reads records and local registered clones&#59; writes&#44; fetches and commits nothing&#46; |

## `POST /v1/documents/pass/{version}/assignments`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDocumentsPassVersionAssignments |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | version |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassAssignRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassAssignResponse |
| &#47;responses&#47;200&#47;description | Typed response&#44; including refusals&#46; Inspect ok and problem&#59; assignment receipts alongside a problem require reconciliation before retrying&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | Assign the exact displayed selection to a reviewer through an ordinary work order and assignment&#44; validated together&#46; Rechecks current publication and due declarations&#59; clears no document and applies no patch&#46; |

## `POST /v1/documents/pin`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDocumentsPin |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPinRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPinResponse |
| &#47;responses&#47;200&#47;description | DocumentPinResponse&#58; the stored record receipt and revision&#46; A problem with a receipt requires reconciliation before retrying&#46; |
| &#47;responses&#47;400&#47;description | The request cannot bind to DocumentPinRequest&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;422&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPinResponse |
| &#47;responses&#47;422&#47;description | DocumentPinResponse&#58; no record or revision&#44; with the refusal and findings&#46; |
| &#47;summary | Pin exact estate document bytes as the next revision&#44; superseding the current pin&#46; Unchanged bytes&#44; generated documents&#44; stale expected record ids and forked current pins refuse without writing&#46; Does not edit the document&#46; |

## `POST /v1/documents/{id}/reviews`

| Recorded field | Value |
|---|---|
| &#47;operationId | postDocumentsIdReviews |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentReviewRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Review a living document by its declaration&#58; the runtime reads the content&#44; records the covered paths&#39; identity and the triggers the review answers&#44; runs the declared checks&#44; and refuses a clearance a failed check or the declaration&#39;s clearedBy forbids&#46; |

## `GET /v1/documents/{id}/sections`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDocumentsIdSections |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | Exact source commit for a document in another repository&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | commit |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentSectionsResponse |
| &#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Each section&#39;s derived state&#44; required fidelity&#44; exact sources&#44; checks and evaluator judgments&#46; A passed check grants no authority&#46; |

## `GET /v1/documents/{id}/sections/{section}/brief`

| Recorded field | Value |
|---|---|
| &#47;operationId | getDocumentsIdSectionsSectionBrief |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | path |
| &#47;parameters&#47;1&#47;name | section |
| &#47;parameters&#47;1&#47;required | true |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;description | Exact source commit for a document in another repository&#46; |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | commit |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;description | Allocation for the complete canonical JSON brief&#46; Overflow returns an incomplete problem and retains every original without truncation&#46; |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | maxBytes |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;3&#47;schema&#47;type | integer |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SectionBriefResponse |
| &#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The complete measured section brief&#46; Optional maxBytes refuses overflow without truncating required originals&#59; commit selects the external repository revision&#46; |

## `GET /v1/estate-policies`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEstate&#45;policies |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | PolicyResponse&#58; declarations&#44; exception history and findings at recorded time&#44; with the explicit basis&#59; creates no record&#46; |

## `POST /v1/estate-policies`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstate&#45;policies |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | PolicyDeclare&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `GET /v1/estate-policies/access`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEstate&#45;policiesAccess |
| &#47;parameters&#47;0&#47;description | Acting principal whose current policy action admission is inspected&#59; exact bounds are rechecked for every write&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | principal |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | PolicyAccess&#58; admitted policy actions&#44; with exact target bounds rechecked at submission&#46; |

## `GET /v1/estate-policies/evaluate`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEstate&#45;policiesEvaluate |
| &#47;parameters&#47;0&#47;description | Explicit canonical UTC preview time&#46; Never authorizes submission&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | asOf |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | Exact release record id selecting its product&#44; version and commit&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | release |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | PolicyResponse evaluated from server sources&#44; with optional canonical UTC asOf and exact release record preview&#59; never authorizes submission&#46; |

## `POST /v1/estate-policies/hash`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstate&#45;policiesHash |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyHashRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyHashResponse |
| &#47;responses&#47;200&#47;description | PolicyHashResponse&#58; the definitionHash checked by policy approval&#44; with only top&#45;level basis omitted&#46; This POST reads only its input and writes nothing&#46; |
| &#47;responses&#47;400&#47;description | The request is not valid JSON or cannot bind to PolicyHashRequest&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;422&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyHashResponse |
| &#47;responses&#47;422&#47;description | PolicyHashResponse with an invalid problem and no definitionHash&#58; supply a prepared policy or duty body&#44; without a record envelope&#46; |
| &#47;summary | PolicyHash&#58; hash a prepared policy or duty body with only basis omitted&#46; Reads only the supplied body&#44; requires no write authority and writes nothing&#59; grants no approval&#46; |

## `GET /v1/estate-policies/kinds`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEstate&#45;policiesKinds |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Installed kind versions&#44; implementation hashes&#44; supported selections&#44; sources and bounds&#46; |

## `POST /v1/estate-policies/{key}/exceptions`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstate&#45;policiesKeyExceptions |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | PolicyExcept&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `POST /v1/estate-policies/{key}/exceptions/{id}/revoke`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstate&#45;policiesKeyExceptionsIdRevoke |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | path |
| &#47;parameters&#47;1&#47;name | id |
| &#47;parameters&#47;1&#47;required | true |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | PolicyRevokeException&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `POST /v1/estate-policies/{key}/retire`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstate&#45;policiesKeyRetire |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | PolicyRetire&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `POST /v1/estate-policies/{key}/revisions`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstate&#45;policiesKeyRevisions |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | PolicyRevise&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `GET /v1/estate-policies/{key}/view`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEstate&#45;policiesKeyView |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | PolicyResponse for a key or revision id&#44; including recurring&#45;duty deadlines&#44; completion evidence and exceptions&#46; |

## `POST /v1/estate/export`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstateExport |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ExportRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;summary | Write a verified export to a path on the runtime&#39;s machine&#59; no keys or authority travel with it&#46; |

## `POST /v1/estate/first-authority`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstateFirst&#45;authority |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;FirstAuthorityRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;FirstAuthorityResponse |
| &#47;responses&#47;200&#47;description | FirstAuthorityResponse&#58; how the estate reads its first authority and every self&#45;admission that could be it with its evidence&#59; with a device or an admission&#44; the manifest change and its plan hash&#44; written unless check was asked&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;summary |  |

## `POST /v1/estate/upgrade`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEstateUpgrade |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;UpgradeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;summary | Plan or apply an upgrade to a published release&#46; |

## `GET /v1/events`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEvents |
| &#47;parameters&#47;0&#47;description | A cursor from an event&#44; a long poll or a state read&#39;s eventsCursor&#59; the journal&#39;s head when omitted&#46; A cursor that cannot be honored answers reset&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | after |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | A reconnecting stream&#39;s newest id&#59; it supersedes after&#46; |
| &#47;parameters&#47;1&#47;in | header |
| &#47;parameters&#47;1&#47;name | Last&#45;Event&#45;ID |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;description | The principal read for&#58; on the local socket the operating&#45;system user reads for it&#44; by default the operator&#59; a device reads only for its own principal and may omit it&#46; |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | principal |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;description | A long poll&#39;s longest wait in seconds&#59; it answers as soon as an event is delivered&#46; |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | wait |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;default | 20 |
| &#47;parameters&#47;3&#47;schema&#47;maximum | 25 |
| &#47;parameters&#47;3&#47;schema&#47;minimum | 0 |
| &#47;parameters&#47;3&#47;schema&#47;type | integer |
| &#47;parameters&#47;4&#47;description | For a paired network notification stream with at least one category&#44; apply Remote delivery to the signed device&#39;s principal&#46; The response confirms it with Vericairn&#45;Event&#45;Delivery&#58; remote&#46; The optional Vericairn&#45;Event&#45;Path response header reports the authenticated path&#44; local&#45;network or relay&#46; Older runtimes omit this header&#46; |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | delivery |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;enum&#47;0 | remote |
| &#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;parameters&#47;5&#47;description | Event kinds&#44; repeated&#44; including due reminders and presence leases&#46; |
| &#47;parameters&#47;5&#47;explode | true |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | kind |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;0 | record |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;1 | attention |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;2 | ask |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;3 | step |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;4 | request |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;5 | due |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;6 | run |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;7 | presence |
| &#47;parameters&#47;5&#47;schema&#47;items&#47;type | string |
| &#47;parameters&#47;5&#47;schema&#47;maxItems | 32 |
| &#47;parameters&#47;5&#47;schema&#47;type | array |
| &#47;parameters&#47;6&#47;description | Subject types&#44; such as record types&#44; repeated&#46; |
| &#47;parameters&#47;6&#47;explode | true |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | type |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;items&#47;type | string |
| &#47;parameters&#47;6&#47;schema&#47;maxItems | 32 |
| &#47;parameters&#47;6&#47;schema&#47;type | array |
| &#47;parameters&#47;7&#47;description | Record ids&#44; repeated&#59; a goal matches its work orders&#44; steps and runs&#46; |
| &#47;parameters&#47;7&#47;explode | true |
| &#47;parameters&#47;7&#47;in | query |
| &#47;parameters&#47;7&#47;name | subject |
| &#47;parameters&#47;7&#47;required | false |
| &#47;parameters&#47;7&#47;schema&#47;items&#47;type | string |
| &#47;parameters&#47;7&#47;schema&#47;maxItems | 32 |
| &#47;parameters&#47;7&#47;schema&#47;type | array |
| &#47;parameters&#47;8&#47;description | Principals concerned&#44; repeated&#46; |
| &#47;parameters&#47;8&#47;explode | true |
| &#47;parameters&#47;8&#47;in | query |
| &#47;parameters&#47;8&#47;name | to |
| &#47;parameters&#47;8&#47;required | false |
| &#47;parameters&#47;8&#47;schema&#47;items&#47;type | string |
| &#47;parameters&#47;8&#47;schema&#47;maxItems | 32 |
| &#47;parameters&#47;8&#47;schema&#47;type | array |
| &#47;parameters&#47;9&#47;description | Attention categories&#44; repeated&#46; |
| &#47;parameters&#47;9&#47;explode | true |
| &#47;parameters&#47;9&#47;in | query |
| &#47;parameters&#47;9&#47;name | category |
| &#47;parameters&#47;9&#47;required | false |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;0 | decision&#45;needed |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;1 | blocked |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;2 | uncertain&#45;effect |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;3 | failed&#45;check |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;4 | incident |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;5 | information |
| &#47;parameters&#47;9&#47;schema&#47;items&#47;type | string |
| &#47;parameters&#47;9&#47;schema&#47;maxItems | 32 |
| &#47;parameters&#47;9&#47;schema&#47;type | array |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventsResponse |
| &#47;responses&#47;200&#47;content&#47;text&#126;1event&#45;stream&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | With Accept&#58; text&#47;event&#45;stream&#44; server&#45;sent events&#58; each message&#39;s id is the cursor after it&#44; its event the kind and its data the vericairn&#46;event&#47;1 envelope&#59; the opening message&#39;s id is where the stream starts&#44; an id&#45;only keep&#45;alive comes every 15 seconds on a fixed schedule&#44; and an event named reset &#40;data &#123;reset&#44; cursor&#125;&#41; means re&#45;read state and continue from its id&#46; A device&#45;signed stream ends after 60 minutes&#59; reconnect with Last&#45;Event&#45;ID and a fresh signature&#46; Otherwise a long poll&#58; EventsResponse after up to wait seconds&#46; Envelopes carry identities&#44; hashes&#44; kinds&#44; states and categories&#44; never content&#59; an event is a hint and never authority&#46; Events the reader may not read are dropped&#44; and no count&#44; cursor&#44; error or timing distinguishes them from none&#46; |
| &#47;responses&#47;400&#47;description | An unknown kind or category&#44; a malformed filter value&#44; more than 32 values in one filter&#44; a repeated single parameter or a wait outside 0 to 25 &#40;Problem&#41;&#46; |
| &#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming another principal&#44; or a principal not known here &#40;Problem with code denied&#41;&#46; A device that loses admission&#44; its key or its profile mid&#45;stream has the stream closed before the next event&#46; |
| &#47;responses&#47;429&#47;description | The device already holds four streams and long polls&#44; or the runtime its limit &#40;Problem&#41;&#46; |
| &#47;responses&#47;503&#47;description | The runtime keeps no event journal &#40;Problem with code unavailable&#41;&#46; |
| &#47;summary | Follow the estate&#39;s events after a cursor&#44; as server&#45;sent events or a long poll&#44; narrowed by kind&#44; record type&#44; subject&#44; recipient and category&#46; Delivery is at least once within retention&#59; each event passes the audience check at delivery&#46; Writes nothing&#46; |

## `POST /v1/events/select`

| Recorded field | Value |
|---|---|
| &#47;operationId | postEventsSelect |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventSelectRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventSelectResponse |
| &#47;responses&#47;200&#47;description | EventSelectResponse&#58; the events after the cursor the reader may read&#44; each with the indices of the selections it passes&#44; and the cursor to continue from&#59; with reset&#44; re&#45;read state first&#46; A selection only narrows&#58; an event the audience check withholds passes none&#44; and no count&#44; cursor&#44; error or timing tells it from none&#46; On the local socket a read waiting for its turn&#44; or yielding its turn to another&#44; answers with no event from where it stood&#46; |
| &#47;responses&#47;400&#47;description | A malformed filter or selection&#44; more than 32 selections or a wait outside 0 to 25 &#40;Problem&#41;&#46; |
| &#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming another principal&#44; or a principal not known here &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;429&#47;description | A device already holds four streams and long polls&#44; or the runtime its limit &#40;Problem&#41;&#46; The local socket&#39;s reads wait their turn instead&#46; |
| &#47;responses&#47;501&#47;description | The runtime keeps no event journal &#40;Problem with code no&#45;journal&#41;&#58; a follower follows nothing here&#46; |
| &#47;responses&#47;503&#47;description | The journal cannot be read now&#44; or the runtime is stopping &#40;Problem with code unavailable&#41;&#58; read again later&#46; |
| &#47;summary | From 0&#46;9&#46;2&#58; a long poll of the events after a cursor&#44; as GET &#47;v1&#47;events answers one&#44; that also says for each event which of up to 32 selections it passes&#44; so one read serves a follower with many interests&#44; such as an MCP session&#39;s subscriptions&#46; A device&#39;s read holds one of its own slots&#59; on the local socket a read that waits holds one of the MCP servers&#39; own four&#44; taken in turns&#46; Never streams&#59; writes nothing&#46; |

## `GET /v1/events/{key}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getEventsKey |
| &#47;parameters&#47;0&#47;description | An event&#39;s key&#44; sha256&#58;&lt;64 hex digits&gt;&#46; |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | The principal read for&#58; on the local socket the operating&#45;system user reads for it&#44; by default the operator&#59; a device reads only for its own principal and may omit it&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | principal |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;description | An opaque Remote notification occurrence to recheck from the paired device&#46; |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | occurrence |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventEnvelope |
| &#47;responses&#47;200&#47;description | EventEnvelope&#58; the newest readable event with that key&#44; or the exact Remote notification occurrence when it is still current and readable&#46; |
| &#47;responses&#47;400&#47;description | An occurrence check without a paired network device&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | No matching readable event is kept&#46; A superseded occurrence also returns 404&#46; |
| &#47;summary | Read an event by key or recheck a paired device&#39;s Remote notification occurrence&#46; Writes nothing&#46; |

## `GET /v1/goals`

| Recorded field | Value |
|---|---|
| &#47;operationId | getGoals |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The estate&#39;s current goals&#58; each one&#39;s current revision&#44; title&#44; status and sponsor&#46; |

## `POST /v1/goals`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoals |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalProposeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Propose a goal&#44; or a revision of one &#40;supersedes&#41;&#44; from the goal record&#39;s body&#59; a proposal authorizes and funds nothing&#44; and a revision starts again from its sponsor&#39;s activation&#46; Anyone may propose a new goal&#59; a revision is recorded only by the sponsor of the revision it supersedes when the sponsor is a person&#44; and by an operator when an agent sponsors it&#46; The body&#39;s limits&#46;deadline is validated and recorded but not yet enforced&#59; goal next and goal step hold a run of a flow at limits&#46;consecutiveFailures&#44; which is otherwise validated and recorded but not enforced&#44; and a direct worker start is not held by it&#46; |

## `POST /v1/goals/check`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsCheck |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalProposeCheckRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalProposeCheckResponse |
| &#47;responses&#47;200&#47;description | The draft proposal&#39;s exposure and its step previews&#44; or a problem&#46; Signs&#44; records and dispatches nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Preview the draft goal inputs and reachable step routes&#44; assignment briefs&#44; exposure facts&#44; hand&#45;offs&#44; labels and verdicts&#46; Signs&#44; records and dispatches nothing&#46; |

## `GET /v1/goals/{id}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getGoalsId |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | A goal by the id of any of its revisions&#58; its objective&#44; sponsor&#44; status and granted budget&#44; each condition&#39;s verdict &#40;met&#44; not&#45;met or unknown&#41; with the records it read beside its current evaluation&#39;s verdict&#44; its steps&#44; and what stands between it and its acceptance&#46; |

## `POST /v1/goals/{id}/accept`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdAccept |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalAcceptRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Accept a goal at its current revision&#58; by its sponsor when the sponsor is a person&#44; or the principal the sponsor delegated an ordinary goal&#39;s acceptance to&#44; and by an operator&#44; only an operator&#44; when an agent sponsors it&#59; never by its evaluator or a step&#39;s author&#44; and only once its current evaluation finds every condition met and every record predicate holds&#46; From 0&#46;9&#46;4 a reason&#44; or reasons for single steps&#44; also close the goal&#39;s run with its unsettled steps&#44; as close does&#46; |

## `POST /v1/goals/{id}/activate`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdActivate |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Activate a proposed goal&#44; which grants its budget&#58; by its sponsor&#44; a person who holds the operator role or a grant of the spending scope&#44; or by an operator when an agent sponsors it&#59; an agent never activates a goal&#46; |

## `POST /v1/goals/{id}/close`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdClose |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalCloseRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; close a goal&#39;s run that will not complete&#44; recording each step it has not settled&#44; neither done nor off&#44; with its reason in a goal&#45;status of closed&#59; none of them counts as done&#46; By who decides for the goal&#44; a person&#59; an agent&#39;s close is refused&#46; Neither accepts nor stops the goal&#46; |

## `POST /v1/goals/{id}/decide`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdDecide |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalDecideRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; record the decision of a run&#39;s decision step&#58; the principal holding the step&#39;s assignment&#44; the person or the agent its role reached&#44; records the path or paths its transition takes&#44; the reasons and the evidence by hash&#44; as the result of that assignment&#44; signed by its own device&#46; Choosing a path performs nothing reserved&#59; it only makes the steps the path leads to eligible&#44; which goal step takes&#46; A decision the flow requires of a person&#44; or one never delegated&#44; is refused for an agent&#46; |

## `GET /v1/goals/{id}/due`

| Recorded field | Value |
|---|---|
| &#47;operationId | getGoalsIdDue |
| &#47;parameters&#47;0&#47;description | The explicit UTC time the standing agent&#39;s triggers are evaluated at&#59; the runtime&#39;s clock when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | asOf |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; a standing agent&#39;s occurrences as of an explicit UTC time&#44; asOf or the runtime&#39;s clock &#40;vericairn&#46;due&#47;1&#41;&#58; its state&#44; its triggers and when each is next due&#44; its period&#39;s caps and spend&#44; its concurrency and failure pause&#44; and each occurrence with its key and state &#40;due&#44; deferred with its reason&#44; running&#44; assigned&#44; settled&#44; disposed or held&#41;&#46; Read&#45;only&#59; the same on every machine for the same records and time&#46; |

## `POST /v1/goals/{id}/evaluate`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdEvaluate |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalEvaluateRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Record a goal&#39;s evaluation&#44; condition by condition&#58; the runtime&#39;s verdict for each record predicate and the evaluator&#39;s for each evidence statement&#44; with the records each read&#44; by a principal other than any step&#39;s author&#46; |

## `GET /v1/goals/{id}/next`

| Recorded field | Value |
|---|---|
| &#47;operationId | getGoalsIdNext |
| &#47;parameters&#47;0&#47;description | One step key or run id whose complete exposure facts are paged&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | exposureStep |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;description | Zero&#45;based fact offset in that step or run&#46; |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | exposureOffset |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;minimum | 0 |
| &#47;parameters&#47;1&#47;schema&#47;type | integer |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | A goal&#39;s steps routed from the runtime&#39;s machine &#40;vericairn&#46;next&#47;1&#41;&#58; each step&#39;s state&#44; what holds each planned one&#44; and for each eligible one the principal its role&#39;s roster reaches &#40;an agent where a launcher for its harness&#44; its admitted key and the goal&#39;s budget allow&#44; a person where needed&#44; a reserved action only to one who holds it&#41; or why none is available&#44; with whether the budget allows it and the custody guard for an agent&#59; the goal&#39;s ledger and asks&#46; Read&#45;only&#59; it never falls back to a principal the roster does not name&#46; |

## `POST /v1/goals/{id}/pause`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdPause |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Pause an active goal&#59; its sponsor&#39;s&#44; or an operator&#39;s for a goal an agent sponsors&#46; Prevents new runs but does not stop runs already in flight&#59; request each run&#39;s stop separately&#46; |

## `POST /v1/goals/{id}/resume`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdResume |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Resume a paused&#44; budget&#45;limited or blocked goal&#44; which grants its budget again&#59; by whoever may activate it&#46; |

## `POST /v1/goals/{id}/step`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdStep |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalStepRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | GoalStepResponse&#58; what was recorded and started&#59; a problem inside when nothing was dispatched&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Take an active goal&#39;s next step&#44; one at a time&#44; as an operator&#44; the goal&#39;s sponsor when a person&#44; or a principal holding local&#45;engineering&#58; its first eligible step whose route acts&#44; routed from the runtime&#39;s machine&#46; An agent&#39;s step goes on with the assignment that holds it&#44; or is assigned to the agent together with its run&#39;s intent after the worker&#39;s whole preflight&#44; and its run starts through the worker&#59; every refusal before the intent&#44; custody&#44; the budget&#44; the repository&#44; the launcher or the workspace&#44; records nothing&#44; the assignment included&#46; A person&#39;s step is assigned to the person and asked of them&#44; the recommendation first&#44; the two recorded together&#59; a step no principal is available for is asked of the sponsor&#44; never given to a contributor the roster does not name&#46; It activates&#44; funds&#44; accepts and answers nothing&#46; |

## `POST /v1/goals/{id}/step/check`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdStepCheck |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalStepRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalStepResponse |
| &#47;responses&#47;200&#47;description | The current route and permitted changes for the flow run&#39;s next step&#44; or a problem&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | Preview the next step of an active flow run and its assignment&#39;s permitted paths&#46; Reads the same route as goal step&#46; Signs&#44; records and dispatches nothing&#46; |

## `POST /v1/goals/{id}/stop`

| Recorded field | Value |
|---|---|
| &#47;operationId | postGoalsIdStop |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Stop a goal&#58; its sponsor&#44; or an operator for a goal an agent sponsors&#44; ends it as abandoned and prevents new runs&#46; Runs already in flight are not stopped&#59; request each run&#39;s stop separately&#46; |

## `GET /v1/handoff`

| Recorded field | Value |
|---|---|
| &#47;operationId | getHandoff |
| &#47;parameters&#47;0&#47;description | Optional context allocation in canonical payload bytes&#44; separate from a run spending cap&#46; Mandatory originals&#44; manifest and accounting must fit or the package is refused&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | maxBytes |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;minimum | 1 |
| &#47;parameters&#47;0&#47;schema&#47;type | integer |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | HandoffResponse&#58; a complete deterministic hand&#45;over and measured package&#44; or a problem naming every missing or invalid source&#46; Read&#45;only&#59; all records retained&#59; no synthesis or authority&#46; Optional maxBytes refuses overflow&#46; |

## `GET /v1/handoff/desktop`

| Recorded field | Value |
|---|---|
| &#47;operationId | getHandoffDesktop |
| &#47;parameters&#47;0&#47;description | The acting person&#59; a paired device can read only its own handoffs&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | principal |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffsResponse |
| &#47;responses&#47;200&#47;description | DesktopHandoffsResponse&#58; desktop handoffs prepared for this person&#44; with observations of opening and current revision&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | DesktopHandoffsResponse&#58; desktop handoffs prepared for this person&#44; with observations of opening and current revision&#46; |

## `POST /v1/handoff/desktop`

| Recorded field | Value |
|---|---|
| &#47;operationId | postHandoffDesktop |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffResponse |
| &#47;responses&#47;200&#47;description | DesktopHandoffResponse&#58; retain exact context idempotently for Workbench without granting authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | DesktopHandoffResponse&#58; retain exact context idempotently for Workbench without granting authority&#46; |

## `POST /v1/handoff/desktop/open`

| Recorded field | Value |
|---|---|
| &#47;operationId | postHandoffDesktopOpen |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffOpenRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffResponse |
| &#47;responses&#47;200&#47;description | DesktopHandoffResponse&#58; observe a Workbench opening&#44; independently of the underlying task&#39;s outcome&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | DesktopHandoffResponse&#58; observe a Workbench opening&#44; independently of the underlying task&#39;s outcome&#46; |

## `POST /v1/handoff/desktop/remove`

| Recorded field | Value |
|---|---|
| &#47;operationId | postHandoffDesktopRemove |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffRemoveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffRemoveResponse |
| &#47;responses&#47;200&#47;description | DesktopHandoffRemoveResponse&#58; remove the retained handoff and its opening from Workbench&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | DesktopHandoffRemoveResponse&#58; remove the retained handoff and its opening from Workbench&#46; |

## `POST /v1/harness-qualifications`

| Recorded field | Value |
|---|---|
| &#47;operationId | postHarness&#45;qualifications |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HarnessQualifyRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Machine&#45;local only&#58; an authorized human qualifies one exact installed native harness version from six local probe digests&#46; From 0&#46;9&#46;5&#44; the runtime can launch the harness with a synthetic confinement challenge&#46; The confinement probe is diagnostic in 0&#46;9&#46;5&#46; requireConfinement refuses for both shipped launchers while RUN&#45;10 takes up the confinement redesign&#46; Paired local&#45;network devices are refused before probing&#59; local socket and signed loopback retain their authority checks&#46; Raw probe output stays out of the record&#46; Remote cannot qualify a harness&#46; |

## `GET /v1/health`

| Recorded field | Value |
|---|---|
| &#47;operationId | getHealth |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The daemon&#39;s identity and what it serves&#46; |

## `POST /v1/history/checkpoints`

| Recorded field | Value |
|---|---|
| &#47;operationId | postHistoryCheckpoints |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HistoryCheckpointRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HistoryCheckpointResponse |
| &#47;responses&#47;200&#47;description | HistoryCheckpointResponse&#58; what the checkpoint witnesses and&#44; for adoption&#44; anchors&#44; with the checkpoint written unless check was asked&#44; which signs and writes nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;summary |  |

## `GET /v1/launchers`

| Recorded field | Value |
|---|---|
| &#47;operationId | getLaunchers |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The coding&#45;agent launchers available to the runtime on its machine&#44; providers of vericairn&#46;launcher&#46;agent&#47;1&#44; with their settings and limitations&#59; a generic launcher is labeled as not complete agent support&#46; |

## `GET /v1/objects`

| Recorded field | Value |
|---|---|
| &#47;operationId | getObjects |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Objects held&#46; |

## `POST /v1/objects`

| Recorded field | Value |
|---|---|
| &#47;operationId | postObjects |
| &#47;requestBody&#47;content&#47;application&#126;1octet&#45;stream&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObjectBytes |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;413&#47;description | Above the object size limit &#40;Problem&#41;&#46; |
| &#47;summary | Store bytes as an object named by their hash&#46; |

## `GET /v1/objects/verify`

| Recorded field | Value |
|---|---|
| &#47;operationId | getObjectsVerify |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Verify every object against its name&#46; |

## `GET /v1/objects/{hash}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getObjectsHash |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | hash |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | An object&#39;s verified bytes&#46; |

## `GET /v1/observers`

| Recorded field | Value |
|---|---|
| &#47;operationId | getObservers |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; the automated observers declared on the runtime&#39;s machine for this estate&#44; each with its kind&#44; interval&#44; grace&#44; latest report and state as of the runtime&#39;s clock&#46; Silence past the interval plus the grace&#44; a failed report and a report that it could not observe are each attention for the operator&#46; Reading changes nothing&#46; |

## `POST /v1/observers/declare`

| Recorded field | Value |
|---|---|
| &#47;operationId | postObserversDeclare |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserverDeclareRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; the operator declares an automated observer on the runtime&#39;s machine&#44; or declares it again&#44; with its kind&#44; the interval it reports at and the grace its silence is allowed&#46; Kept on that machine&#59; nothing is recorded&#46; |

## `POST /v1/observers/report`

| Recorded field | Value |
|---|---|
| &#47;operationId | postObserversReport |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserverReportRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; one report of a declared observer&#58; passed&#44; failed&#44; or not&#45;observing with its reason &#40;quota&#45;exhausted&#44; schedule&#45;disabled or unavailable&#41;&#44; which is attention&#44; never a pass&#46; Kept on the runtime&#39;s machine&#59; nothing is recorded&#46; |

## `POST /v1/observers/withdraw`

| Recorded field | Value |
|---|---|
| &#47;operationId | postObserversWithdraw |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserverWithdrawRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; the operator withdraws a declared observer with a reason&#44; so that its silence stops being attention&#46; Nothing is recorded&#46; |

## `GET /v1/operator/act`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOperatorAct |
| &#47;parameters&#47;0&#47;description | The operator whose ready items are listed&#44; by id&#59; the root operator when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | by |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActListResponse |
| &#47;responses&#47;200&#47;description | OperatorActListResponse&#58; inspect ok and problem&#46; A chosen item that changed or is no longer ready&#44; a list that changed with all&#44; a dismissal of an item that is not a request&#44; an agent or anyone but the acting operator refuses the whole act with no record&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; every operator item whose command is ready for the operator named by by&#44; or the root operator&#58; acceptances of reviewed results&#44; answers with their recommendations&#44; a goal&#39;s&#44; a release candidate&#39;s&#44; a milestone&#39;s and a milestone result&#39;s acceptance&#44; and action requests&#39; closes&#44; each with what its signature records&#44; its exact subject and basis&#44; and whether it may be dismissed&#46; Reading signs nothing&#46; |

## `POST /v1/operator/act`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorAct |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActResponse |
| &#47;responses&#47;200&#47;description | OperatorActResponse&#58; inspect ok and problem&#46; A chosen item that changed or is no longer ready&#44; a list that changed with all&#44; a dismissal of an item that is not a request&#44; an agent or anyone but the acting operator refuses the whole act with no record&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; sign the operator&#39;s chosen items in one reviewed act on their own admitted device&#58; each item chosen to sign&#44; wait or&#44; for a request&#44; dismiss with a reason&#59; the records of the signed and dismissed items are authored completely&#44; signed under one presence session whose announced list names each record where sessions apply&#44; and stored together&#59; nothing outside the choices is signed&#46; A changed item refuses the whole act&#59; all also pins the complete list&#46; Only a person holding the operator role performs it&#59; never through MCP&#46; |

## `GET /v1/operator/actions`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOperatorActions |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | recipient |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | assignment |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | progress |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | status |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | decision |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | result |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | handoff |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | OperatorActionsResponse&#58; text in the selected communication settings&#44; complete canonical JSON &#40;vericairn&#46;operator&#45;actions&#47;1&#41;&#44; and hasErrors&#46; Items retain their sources&#44; reasons&#44; waitsOn&#44; inspection command and record&#45;authoring commands with argument arrays and required JSON bodies&#59; null body fields require operator input&#46; No signing or provider access occurs&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Every open operator ask&#44; pending operator acceptance and recorded waiting reserved action&#44; with reasons&#44; dependencies&#44; exact record&#45;authoring commands and required JSON input &#40;vericairn&#46;operator&#45;actions&#47;1&#41;&#46; Text follows communication settings&#44; defaulting to the estate&#39;s root operator&#59; JSON always contains the complete queue&#46; Record errors suppress authoring commands&#46; This read neither signs nor records&#44; inspects keys or calls providers&#46; Not exposed through MCP&#46; |

## `GET /v1/operator/answers`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOperatorAnswers |
| &#47;parameters&#47;0&#47;description | The principal asked&#44; by id&#59; every principal when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | to |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse |
| &#47;responses&#47;200&#47;description | OperatorAnswerCandidatesResponse&#58; inspect ok and problem&#46; A changed ask or recommendation&#44; a changed membership with all&#44; an agent or anyone but the operator the asks are put to refuses the whole act with no decision&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; every ask waiting on an operator&#44; or on the one named by to&#44; that an act may answer with its recommendation&#58; the exact ask revision&#44; its recommendation and that recommendation&#39;s SHA&#45;256 first&#44; then the question&#44; the consequence of leaving it unanswered&#44; its options and state&#46; Reading answers nothing&#46; |

## `POST /v1/operator/answers`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorAnswers |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerResponse |
| &#47;responses&#47;200&#47;description | OperatorAnswerResponse&#58; inspect ok and problem&#46; A changed ask or recommendation&#44; a changed membership with all&#44; an agent or anyone but the operator the asks are put to refuses the whole act with no decision&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; answer the exact displayed asks with their recommendations in one act signed by the operator&#39;s own admitted device&#58; one decision for each ask naming the act&#44; decidedAt the act&#39;s time&#44; stored together&#46; A changed ask or recommendation refuses the whole act&#59; all also pins the complete membership of the asks waiting on the operator&#46; Only the operator the asks are put to&#44; a person&#44; performs it&#59; never through MCP&#46; |

## `POST /v1/operator/asks/{id}/carry`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorAsksIdCarry |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestCarryRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Carry one exact open ask into a request&#44; preserving its wording&#44; requester and hash&#46; The original remains readable and its decision semantics are unchanged&#46; |

## `GET /v1/operator/close`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOperatorClose |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse |
| &#47;responses&#47;200&#47;description | OperatorCloseCandidatesResponse&#58; inspect ok and problem&#46; A changed selection&#44; missing passing review or non&#45;operator refuses the whole batch without acceptances&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Read every current work order whose latest result is completed&#44; has current passing reviews and has no acceptance of that exact result&#46; Includes the exit question&#44; result summary&#44; review summaries and independence&#44; and exact record hashes&#46; Reads sign and write nothing&#46; Not exposed through MCP&#46; |

## `POST /v1/operator/close`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorClose |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseResponse |
| &#47;responses&#47;200&#47;description | OperatorCloseResponse&#58; inspect ok and problem&#46; A changed selection&#44; missing passing review or non&#45;operator refuses the whole batch without acceptances&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Close the exact displayed selections with the operator&#39;s admitted signing device&#46; Each acceptance pins its result and names every displayed passing review as its basis&#46; All also pins complete candidate membership&#46; Changed evidence&#44; missing passing reviews and non&#45;operators refuse the whole action without writes&#46; Custody checks presence per signature&#44; or from 0&#46;9&#46;4 once for an announced list of up to 16 acceptances under a presence session where the release helper and the macOS version allow it and neither the charter nor the device&#39;s owner asks per signature&#46; Not exposed through MCP&#46; |

## `POST /v1/operator/record`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorRecord |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRecordRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRecordResponse |
| &#47;responses&#47;200&#47;description | OperatorRecordResponse&#58; the signed record&#44; retained branch and head&#44; last recorded change and exact recovery step&#46; Only ok with completed means the pinned merge and target checks passed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Sign the operator&#39;s own record on their admitted device&#44; commit that record alone on a new estate branch&#44; and scan&#44; push&#44; open&#44; wait and merge through recorded changes operations&#46; Requires a clean repository&#45;synced estate at record format 3 and declared checks&#46; Identical input resumes the original action&#59; uncertain effects are observed before retry&#46; waitSeconds bounds each check phase from 0 to 240 &#40;default 120&#41;&#46; Synchronous only&#59; not exposed through MCP&#46; |

## `GET /v1/operator/requests`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOperatorRequests |
| &#47;parameters&#47;0&#47;description | The principal asked&#44; by id&#59; every principal when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | to |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestsResponse |
| &#47;responses&#47;200&#47;description | Every open request identity&#44; with up to three delivered bodies and the rest queued in order&#46; Reading writes nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Every open operator request&#44; oldest first&#59; at most three complete requests delivered with the recommendation first&#44; and all remaining identities queued in order&#46; Reading writes nothing&#46; |

## `POST /v1/operator/requests`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorRequests |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestWriteRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Record an operator request or a superseding draft with exact content hashes&#44; destination and work or release subject&#46; Revisions require the expected predecessor hash&#46; Nothing is dispatched&#46; |

## `POST /v1/operator/requests/{id}/dismiss`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorRequestsIdDismiss |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestCloseRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Record one signed dismissal for an exact open request&#44; with a reason&#46; An agent cites the addressed operator&#39;s verbatim words&#46; Prior records are retained&#46; |

## `POST /v1/operator/requests/{id}/done`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorRequestsIdDone |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestCloseRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Record one signed done outcome for an exact open request&#46; An agent cites the operator&#39;s verbatim words&#46; A publication retains its observed link&#46; No acceptance&#44; publication or other external effect occurs&#46; |

## `GET /v1/operator/unfinished`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOperatorUnfinished |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorUnfinishedResponse |
| &#47;responses&#47;200&#47;description | OperatorUnfinishedResponse&#58; this clone&#39;s unfinished operator action with its record&#44; branch&#44; head&#44; pull request&#44; stage&#44; recorded merge&#44; latest target&#45;run observation&#44; whether its records alone can finish it and what finishing needs&#59; null when none&#46; Reading writes nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Read this clone&#39;s unfinished operator action from its local checkpoint and its records&#58; the signed record&#39;s id&#44; type and subject&#44; branch&#44; head&#44; pull request and stage&#44; the recorded merge and latest target&#45;run observation&#44; whether its records alone can finish it&#44; and what finishing it needs&#46; Reading signs&#44; observes and writes nothing&#46; Not exposed through MCP&#46; |

## `POST /v1/operator/unfinished`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOperatorUnfinished |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorFinishRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRecordResponse |
| &#47;responses&#47;200&#47;description | OperatorRecordResponse&#58; completed when the recorded merge&#39;s target checks passed&#59; otherwise the action is retained as it was&#44; with what finishing it needs&#46; Nothing is signed&#44; branched&#44; committed&#44; pushed&#44; opened or merged&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Finish this clone&#39;s unfinished operator action from its own records&#58; once its merge is recorded&#44; a passing target run at the merge commit&#44; already recorded or observed now under the merge&#39;s original identity&#44; completes it and clears the clone&#39;s unfinished mark&#46; Nothing is signed&#44; branched&#44; committed&#44; pushed&#44; opened or merged&#59; any other action is refused with what finishing it needs&#46; waitSeconds bounds the wait for pending target checks from 0 to 240 &#40;default 120&#41;&#46; Not exposed through MCP&#46; |

## `GET /v1/overlaps`

| Recorded field | Value |
|---|---|
| &#47;operationId | getOverlaps |
| &#47;parameters&#47;0&#47;description | A repository resource&#39;s id or estate&#59; every repository when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | repository |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; the overlap check&#39;s view &#40;vericairn&#46;overlaps&#47;1&#41;&#58; the active assignments by repository&#44; each with its effective permitted paths &#40;its interpretable patterns less its exclusions&#44; and in the estate&#39;s own repository less records&#47; and objects&#47;&#41; and why it is active&#44; and every overlap of two of them with its patterns&#44; witnesses &#40;up to 20 tracked paths at the registered clone&#39;s main line&#44; else the shortest valid path either could create&#41;&#44; resolution and the concurrent&#45;paths policies whose selection it meets&#46; Read&#45;only&#59; the clone&#39;s answers are this machine&#39;s&#44; labeled so&#46; |

## `POST /v1/overlaps/preview`

| Recorded field | Value |
|---|---|
| &#47;operationId | postOverlapsPreview |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OverlapPreviewRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; a draft brief&#39;s overlaps with the active assignments before it is recorded&#44; as the overlap check&#39;s view shows them&#46; Records nothing&#46; |

## `POST /v1/packages/deprecate`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPackagesDeprecate |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesDeprecateRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesResponse |
| &#47;responses&#47;200&#47;description | PackagesResponse&#58; exact registry observations&#44; or the original account&#45;holder intent with its latest outcome and manual step&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record exact deprecation intent and return the account holder&#39;s nuget&#46;org step&#46; Observe the original operation afterwards to record the outcome&#46; |

## `POST /v1/packages/observe`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPackagesObserve |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesObserveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesResponse |
| &#47;responses&#47;200&#47;description | PackagesResponse&#58; exact registry observations&#44; or the original account&#45;holder intent with its latest outcome and manual step&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record nuget&#46;org public API state and response digests for a product&#39;s packages or an original account&#45;holder intent&#46; An absent version is not found&#44; never unlisted&#46; |

## `POST /v1/packages/unlist`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPackagesUnlist |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesUnlistRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesResponse |
| &#47;responses&#47;200&#47;description | PackagesResponse&#58; exact registry observations&#44; or the original account&#45;holder intent with its latest outcome and manual step&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record unlisting intent and return the exact nuget&#46;org step for the account holder&#46; An identical rerun keeps the original intent&#59; no registry write or API key is used&#46; |

## `POST /v1/pairing/confirm`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPairingConfirm |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PairingConfirm |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | PairingCompleted&#58; the device record and the admission&#44; with the runtime&#39;s MAC over the exchange&#46; |
| &#47;responses&#47;401&#47;description | No such exchange is open&#44; the code expired or was used&#44; or the confirmation does not match the code &#40;Problem with code denied&#41;&#59; nothing is recorded&#46; |
| &#47;responses&#47;422&#47;description | The device&#39;s signature does not verify&#44; or the estate refused its records &#40;Problem&#44; with findings when rejected&#41;&#59; nothing is recorded&#46; |
| &#47;summary | Complete a pairing&#58; the device&#39;s key&#44; descriptive identity and signature of its record&#44; with its MAC with the code&#39;s device key&#59; the runtime records the device and its admission&#44; and answers with its MAC over the whole exchange&#46; From 0&#46;9&#46;0 a confirmation may also carry the presence device the challenge offered&#44; which is recorded and admitted with it under the same code&#44; or neither is&#46; |

## `POST /v1/pairing/hello`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPairingHello |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PairingHello |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | PairingChallenge&#58; the runtime&#39;s identity&#44; the certificate on this connection and the device record to sign&#44; with the runtime&#39;s MAC&#59; uses one of the code&#39;s attempts&#46; |
| &#47;responses&#47;401&#47;description | The code is unknown&#44; expired&#44; used or out of attempts&#44; or the request did not come over the local network &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;422&#47;description | A hello without a handle or a nonce &#40;Problem&#41;&#46; |
| &#47;summary | Start a pairing over the local network with a code&#39;s handle and a nonce&#58; the runtime answers with its identity&#44; the certificate on this connection&#44; the device record it will write&#44; and its MAC with the code&#39;s runtime key&#46; |

## `POST /v1/pairings`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPairings |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PairingIssueRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | PairingIssued&#58; the code&#44; shown once&#44; with the principal&#44; the profiles&#44; the expiry&#44; the attempts&#44; the address and the runtime identity&#39;s fingerprint&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;409&#47;description | No local&#45;network profile is served&#44; or too many codes wait &#40;Problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused&#58; an unknown principal or profile&#44; no administrator&#39;s authority&#44; or no admitted device of the administrator here to sign the admission &#40;Problem&#41;&#46; |
| &#47;summary | Issue a pairing code under an administrator&#39;s authority &#40;the operator&#44; or a principal with the administer scope whose admitted device here signs the admission&#41; for a principal and the connectivity profiles its device will be permitted&#58; 16 characters&#44; 80 secret bits&#44; for ten minutes&#44; five attempts and one device&#46; On the runtime&#39;s own machine only&#46; |

## `GET /v1/presence`

| Recorded field | Value |
|---|---|
| &#47;operationId | getPresence |
| &#47;parameters&#47;0&#47;description | One principal&#39;s sessions&#59; every principal&#39;s when omitted&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | principal |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceResponse |
| &#47;responses&#47;200&#47;description | PresenceResponse&#58; the sessions this runtime registered&#44; live and lapsed&#44; each with the assignments it holds and the asks its lapse raised&#59; never a lease identity&#46; A local observation&#44; never a record&#46; |
| &#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; the sessions this runtime registered&#44; live and lapsed&#44; beside liveness and progress claims as a separate fact&#59; never a lease identity&#46; Reading writes nothing&#46; |

## `POST /v1/presence`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPresence |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceRegisterRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceLeaseResponse |
| &#47;responses&#47;200&#47;description | PresenceLeaseResponse&#58; the lease after the operation&#44; with its expiry and heartbeat interval &#40;a third of the lease&#41;&#44; or a problem&#58; not&#45;found for a lease the requester does not hold &#40;lapsed and dropped&#44; released or never made&#41;&#44; which the transport answers by registering again&#59; refused for a person&#44; whom no connection tracks&#44; or bounds outside their limits&#59; unavailable when the runtime keeps no presence or holds its limit of sessions&#46; |
| &#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; register an agent or service principal&#39;s session and return its lease &#40;90 seconds by default&#44; 30 to 900&#41; and heartbeat interval&#44; a third of the lease&#46; Its transport renews it&#44; never its model&#59; a person is never tracked by a connection&#46; A device registers only its own principal&#46; Runtime state&#44; never a record&#46; |

## `POST /v1/presence/prompts`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPresencePrompts |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresencePromptsRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresencePromptsResponse |
| &#47;responses&#47;200&#47;description | PresencePromptsResponse&#58; the presence notices after the position given&#44; oldest first&#44; and the position to continue from&#46; Each operator action that signs with a key needing its owner&#39;s presence on this machine announces every record it will sign before the first prompt&#44; names which signature of how many each prompt is and what it signs&#44; announces any it adds before their prompts&#44; and says how many it signed when it ends&#46; A position newer than the runtime&#39;s delivers every notice it keeps&#46; |
| &#47;responses&#47;400&#47;description | A wait outside 0 to 25 &#40;Problem&#41;&#46; |
| &#47;responses&#47;401&#47;description | A device&#45;signed request&#58; presence notices are read over the runtime&#39;s local socket only &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;3 &#40;FIX&#45;124&#41;&#58; read the presence notices of operator actions on this machine after a position&#44; waiting up to 25 seconds for one&#58; each action&#39;s announcement of every record it will sign&#44; &#34;Signature k of n&#34; with what each prompt signs&#44; any signatures it adds and how many it signed&#46; From 0&#46;9&#46;4 an action&#39;s presence session announces its terms before the check&#44; then its nonce&#44; each signature under it&#44; any renewal and its end&#46; Local socket only&#59; writes nothing&#46; Not exposed through MCP&#46; |

## `DELETE /v1/presence/{lease}`

| Recorded field | Value |
|---|---|
| &#47;operationId | deletePresenceLease |
| &#47;parameters&#47;0&#47;description | The lease identity registration returned&#44; which only its holder knows&#46; |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | lease |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceLeaseResponse |
| &#47;responses&#47;200&#47;description | PresenceLeaseResponse&#58; the lease after the operation&#44; with its expiry and heartbeat interval &#40;a third of the lease&#41;&#44; or a problem&#58; not&#45;found for a lease the requester does not hold &#40;lapsed and dropped&#44; released or never made&#41;&#44; which the transport answers by registering again&#59; refused for a person&#44; whom no connection tracks&#44; or bounds outside their limits&#59; unavailable when the runtime keeps no presence or holds its limit of sessions&#46; |
| &#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; release a lease when its session ends&#44; by its holder only&#59; a release is no lapse&#46; |

## `POST /v1/presence/{lease}/heartbeat`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPresenceLeaseHeartbeat |
| &#47;parameters&#47;0&#47;description | The lease identity registration returned&#44; which only its holder knows&#46; |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | lease |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceLeaseResponse |
| &#47;responses&#47;200&#47;description | PresenceLeaseResponse&#58; the lease after the operation&#44; with its expiry and heartbeat interval &#40;a third of the lease&#41;&#44; or a problem&#58; not&#45;found for a lease the requester does not hold &#40;lapsed and dropped&#44; released or never made&#41;&#44; which the transport answers by registering again&#59; refused for a person&#44; whom no connection tracks&#44; or bounds outside their limits&#59; unavailable when the runtime keeps no presence or holds its limit of sessions&#46; |
| &#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; renew a lease&#44; by the principal and device that registered it only&#46; A lapsed lease the runtime still keeps is restored&#44; and the asks its lapse raised are withdrawn&#46; |

## `GET /v1/progress`

| Recorded field | Value |
|---|---|
| &#47;operationId | getProgress |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The progress report&#58; where the estate stands&#44; the work orders by state&#44; each published release and what it contained&#44; what comes next by release&#44; the next eligible work and what waits on the operator&#59; text and canonical JSON with compact current attention references&#46; Record&#45;derived sections agree for the same records&#59; repository checks&#44; latest local agent claims and worker observations are labelled separately and can differ by runtime&#46; |

## `GET /v1/progress/{id}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getProgressId |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RequestedProgress |
| &#47;responses&#47;200&#47;description | RequestedProgress&#58; the agent&#39;s claim and freshness beside independent worker liveness&#46; Overdue never stops a run&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | Read the current agent claim&#44; request and freshness for an attempt or run&#44; beside worker liveness&#46; Missing requested updates yield progress&#45;overdue attention and never stop a run&#46; |

## `GET /v1/prompts`

| Recorded field | Value |
|---|---|
| &#47;operationId | getPrompts |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | person |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | category |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | role |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | favorites |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | boolean |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | includeUnavailable |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;type | boolean |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptsResponse |
| &#47;responses&#47;200&#47;description | PromptsResponse&#58; offers grouped by category with source&#44; version and preference state&#59; reads write nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary |  |

## `POST /v1/prompts`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPrompts |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptSaveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary |  |

## `POST /v1/prompts/copy`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPromptsCopy |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptCopyRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary |  |

## `POST /v1/prompts/preferences`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPromptsPreferences |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptPreferenceRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary |  |

## `POST /v1/prompts/use`

| Recorded field | Value |
|---|---|
| &#47;operationId | postPromptsUse |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptUseRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptUseResponse |
| &#47;responses&#47;200&#47;description | PromptUseResponse&#58; exact recorded use or a refusal&#59; text is returned only with a successful recorded target&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary |  |

## `GET /v1/providers`

| Recorded field | Value |
|---|---|
| &#47;operationId | getProviders |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The provider and adapter implementations available to the runtime on its machine&#44; with their declared settings&#44; destinations and served locations&#58; release providers&#44; source adapters&#44; coding&#45;agent launchers and workspace providers&#46; |

## `GET /v1/reconcile`

| Recorded field | Value |
|---|---|
| &#47;operationId | getReconcile |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Reconcile tasks left by diverged copies&#46; |

## `GET /v1/records`

| Recorded field | Value |
|---|---|
| &#47;operationId | getRecords |
| &#47;parameters&#47;0&#47;description | A record type&#44; for example work&#45;order&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | type |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The current records of one type&#44; oldest first&#46; |

## `POST /v1/records`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRecords |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;NewRecordRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Author a record&#59; signed with the author&#39;s admitted device on the runtime&#39;s machine&#59; rejected with findings when the estate would be invalid&#46; |

## `POST /v1/records/prepare`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRecordsPrepare |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;NewRecordRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RecordPrepareResponse |
| &#47;responses&#47;200&#47;description | RecordPrepareResponse&#58; the plan&#44; exact unsigned record&#44; and for a cut the complete canonical rendering and its intended presence device&#46; Preparing writes nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Prepare a record for the requesting device or an admitted presence device of the same principal named in signingDevice&#46; The runtime fixes its id&#44; time and form&#59; writes nothing&#46; |

## `POST /v1/records/signed`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRecordsSigned |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SignedRecordRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Write a prepared record with the requesting device&#39;s signature or that of an admitted presence device of the same principal named in device&#46; When preparation named a signingDevice&#44; the signature must be from that device&#46; A cut acknowledges its exact renderedHash&#46; The runtime rechecks required presence and the rendering before storing the record&#46; |

## `GET /v1/records/{id}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getRecordsId |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | A record by id&#46; |

## `GET /v1/recover/inspect`

| Recorded field | Value |
|---|---|
| &#47;operationId | getRecoverInspect |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | What this copy holds&#44; for recovery&#46; |

## `GET /v1/release-bases/{hash}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getRelease&#45;basesHash |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | hash |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | ReleaseBasisResponse&#58; complete retained evidence&#44; or null evidence with a release&#45;basis&#45;unavailable problem naming every failed reference&#46; Historical evidence grants no submission authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | No supported retained release basis has this hash&#46; |
| &#47;summary | Read retained exact release&#45;admission inputs and findings&#59; historical evidence grants no new authority&#46; |

## `GET /v1/releases`

| Recorded field | Value |
|---|---|
| &#47;operationId | getReleases |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Current release records&#46; |

## `POST /v1/releases/check`

| Recorded field | Value |
|---|---|
| &#47;operationId | postReleasesCheck |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseSubmitRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;responses&#47;200&#47;description | ReleaseResponse with check details and every objection&#59; no signature&#44; record&#44; retained basis or dispatch&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Evaluate every submission objection and its next action at the exact commit and product hash&#46; Signs&#44; records&#44; retains and dispatches nothing&#44; and requires no presence&#46; A check grants no submission authority&#46; |

## `POST /v1/releases/observe`

| Recorded field | Value |
|---|---|
| &#47;operationId | postReleasesObserve |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseObserveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;responses&#47;200&#47;description | ReleaseResponse&#58; what was recorded and what the provider showed&#59; a problem inside when nothing could proceed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Observe a release&#39;s run&#44; draft and publication and record what settled &#40;the operation revision&#44; the candidate&#44; the observed publication&#41;&#59; or cancel an intent that had no effect&#46; |

## `POST /v1/releases/submit`

| Recorded field | Value |
|---|---|
| &#47;operationId | postReleasesSubmit |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseSubmitRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;responses&#47;200&#47;description | ReleaseResponse&#58; what was recorded and what the provider showed&#59; a problem inside when nothing could proceed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Submit a release as intent before effect&#58; the operation record is written&#44; then the build is dispatched through the provider the request names or the product declares&#59; nothing is published&#44; and a provider with no implementation here is refused&#46; |

## `POST /v1/releases/withdraw`

| Recorded field | Value |
|---|---|
| &#47;operationId | postReleasesWithdraw |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseWithdrawRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;responses&#47;200&#47;description | The complete result&#44; including refusal findings or receipts from an interrupted batch&#46; No records are stored on a stale preparation or validation refusal&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | ReleaseWithdraw&#58; validate the exact candidate withdrawal and draft&#45;deletion intent together&#46; Deletion remains the operator&#39;s step&#46; |

## `GET /v1/releases/{version}/review-brief`

| Recorded field | Value |
|---|---|
| &#47;operationId | getReleasesVersionReview&#45;brief |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | version |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | product |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | decision |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseReviewBriefResponse |
| &#47;responses&#47;200&#47;description | ReleaseReviewBriefResponse&#58; complete record&#45;derived text and hash&#44; assignment brief and Reviewer&#44; or a typed refusal&#46; POST rechecks the hash before recording an assignment&#59; neither route launches a worker&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | Prepare a full or focused review brief from exact release&#44; merge&#44; review and operator&#45;decision records&#46; Writes nothing&#46; |

## `POST /v1/releases/{version}/review-brief`

| Recorded field | Value |
|---|---|
| &#47;operationId | postReleasesVersionReview&#45;brief |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | version |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseReviewAssignRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseReviewBriefResponse |
| &#47;responses&#47;200&#47;description | ReleaseReviewBriefResponse&#58; complete record&#45;derived text and hash&#44; assignment brief and Reviewer&#44; or a typed refusal&#46; POST rechecks the hash before recording an assignment&#59; neither route launches a worker&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | Assign the exact prepared brief to the Reviewer after rechecking its hash&#46; Starts no worker or provider effect&#46; |

## `GET /v1/resources`

| Recorded field | Value |
|---|---|
| &#47;operationId | getResources |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResourcesResponse |
| &#47;responses&#47;200&#47;description | ResourcesResponse&#58; estate read access is rechecked&#59; no record&#44; signing or write ledger&#46; Refusals return no content&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary |  |

## `POST /v1/resources/read`

| Recorded field | Value |
|---|---|
| &#47;operationId | postResourcesRead |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResourceRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResourceResponse |
| &#47;responses&#47;200&#47;description | ResourceResponse&#58; estate read access is rechecked&#59; no record&#44; signing or write ledger&#46; Refusals return no content&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary |  |

## `POST /v1/resume`

| Recorded field | Value |
|---|---|
| &#47;operationId | postResume |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HandoffPackage |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | ResumeResponse&#58; every difference&#44; or an invalid&#45;handoff problem&#46; This POST is a read&#59; it authors no record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Compare a retained hand&#45;over with current records&#44; including every addition and supersession&#44; missing or changed originals&#44; the full estate pin and observed state&#46; The world may have moved&#59; grants no authority and restarts nothing&#46; |

## `GET /v1/runs`

| Recorded field | Value |
|---|---|
| &#47;operationId | getRuns |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | The agent runs&#44; each with its cap recorded before it started&#44; its observed usage once settled&#44; what it is charged &#40;its cap for every unit not reported&#44; and while in flight&#41;&#44; a stop&#39;s facts and worker&#45;observed signals with severity and attention references&#59; and the ledger of every goal with a run or active now&#46; |

## `POST /v1/runs`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRuns |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunStartRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | RunResponse&#58; what was recorded and launched&#59; a problem inside when nothing was launched&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Start a coding agent&#39;s run on an assignment &#40;vericairn&#46;worker&#47;1&#41;&#58; refused while the goal is not active or its budget is spent&#44; when the worker can reach a person&#39;s unattended key or an unattended key whose owner is unknown&#44; and before anything is recorded when the launcher cannot run&#46; From 0&#46;9&#46;5&#44; a custody exception leaves the launch guard in force&#46; On admission&#44; the runtime prepares the workspace&#44; records the intent with the cap&#44; launches the harness and observes and settles the run&#46; The principal recording the run &#40;by&#41; is the operator&#44; the goal&#39;s sponsor when the sponsor is a person&#44; or a principal with the local&#45;engineering scope&#46; Nothing is accepted&#46; |

## `POST /v1/runs/drill`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRunsDrill |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;StopDrillRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;StopDrillResponse |
| &#47;responses&#47;200&#47;description | StopDrillResponse&#58; from 0&#46;9&#46;4&#44; what the stop drill measured of its scratch run &#40;the stop&#44; the observed containment&#44; the last write and the milliseconds from the stop to each&#41; and the stop&#45;drill verification it recorded&#59; passed is false when containment did not come within the limit&#46; A refusal is ok false with its problem and starts nothing&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;21&#41;&#58; the timed stop drill&#46; The runtime&#39;s worker starts a scratch run that ignores the stop it is sent&#44; asks it to stop as POST &#47;v1&#47;runs&#47;&#123;id&#125;&#47;stop does with the grace given&#44; and records the milliseconds from the stop to the observed containment and to the run&#39;s last write as a stop&#45;drill verification of the estate&#44; signed by the acting principal&#39;s device held on the runtime&#39;s machine&#46; Containment not within the limit &#40;60 seconds by default&#41; fails the drill&#44; which is required attention&#59; the drill then escalates the stop itself&#46; Local socket only&#46; |

## `POST /v1/runs/prepare`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRunsPrepare |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunStartRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | RunResponse&#58; status prepared and the workspace&#39;s location on the runtime&#39;s machine&#44; with no operation and no cap&#59; a problem inside when it was refused&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Prepare a run&#39;s workspace alone&#44; on the runtime&#39;s machine&#44; so that a person can install dependencies before the agent starts&#58; the same refusals as a run&#39;s start before anything is recorded&#44; then the workspace prepared and registered with the brief exported&#44; and nothing more&#58; no harness probe&#44; no setup command&#44; no record&#44; no dispatch&#46; A later run of the same assignment and branch takes the workspace up and refuses before its intent when something changed there outside the assignment&#39;s permitted changes or a new link appeared&#46; Refused over the local network&#46; |

## `POST /v1/runs/reconcile`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRunsReconcile |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunReconcileRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunReconcileResponse |
| &#47;responses&#47;200&#47;description | RunReconcileResponse&#58; the number of open unconfined runs and each eligible run&#39;s exit observation and process liveness&#44; or the prepared or written record for the exact batch&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Omit settlements to preview open unconfined runs whose recorded processes the runtime observes gone&#46; Each row reports the liveness check and who wrote the exit observation&#46; Supply the complete exact list to reconcile under one verified presence check on a device unlisted by every open unconfined run&#46; A paired client supplies its presenceDevice to prepare the exact observation for device signing&#46; |

## `POST /v1/runs/{id}/settle`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRunsIdSettle |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunSettleRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunSettleResponse |
| &#47;responses&#47;200&#47;description | RunSettleResponse&#58; the recorded settlement&#44; or a problem explaining why recovery was refused or remains unresolved&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Settle an exited run from the worker&#39;s retained local observation&#44; by whoever may stop it&#46; Records observed usage and releases the branch&#46; In&#45;flight and already&#45;settled runs are refused&#59; missing&#44; unreadable or insufficient observations remain unresolved with a reason&#46; |

## `POST /v1/runs/{id}/stop`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRunsIdStop |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunStopRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | RunStopResponse&#58; the stop&#39;s facts as observed&#59; a problem inside when no stop was asked&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Ask a run to stop&#58; the request&#44; its transmission to the harness&#44; the harness&#39;s acknowledgment&#44; an escalation after the grace period and the observed containment are separate facts&#59; a stop that is not observed is reported as requested&#46; |

## `POST /v1/runtime/certificate`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRuntimeCertificate |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CertificateRotateRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | CertificateRotated&#58; the new certificate&#39;s fingerprint and expiry&#44; the replaced one&#39;s&#44; whether open connections were closed&#44; and the new identity&#39;s fingerprint when it was replaced&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;409&#47;description | The daemon serves no TLS profile&#44; or no identity to replace &#40;Problem&#41;&#46; |
| &#47;summary | Replace the runtime certificate now&#58; paired devices keep working&#44; since the runtime identity signs the new one&#59; for a compromise every other open connection is closed too&#44; and identity replaces the runtime identity as well&#44; after which every device pairs again&#46; On the runtime&#39;s own machine only&#46; |

## `GET /v1/runtime/identity`

| Recorded field | Value |
|---|---|
| &#47;operationId | getRuntimeIdentity |
| &#47;parameters&#47;0&#47;description | 32 random bytes&#44; base64url&#44; fresh for each connection&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | nonce |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | RuntimeIdentityProof&#58; the identity key&#39;s signature over the estate&#44; the certificate on this connection and the nonce&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The runtime has no identity&#58; it serves no local&#45;network profile &#40;Problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | No nonce of 16 to 64 bytes &#40;Problem&#41;&#46; |
| &#47;summary | The runtime identity&#39;s proof for a nonce&#58; its signature over the estate&#44; the certificate this connection presented and the nonce&#44; which a paired device checks before any other request&#46; |

## `POST /v1/runtime/mcp/authorize`

| Recorded field | Value |
|---|---|
| &#47;operationId | postRuntimeMcpAuthorize |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;McpAuthorizeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;McpApprovalIssued |
| &#47;responses&#47;200&#47;description | The one&#45;time approval&#44; returned only at issuance&#46; |
| &#47;responses&#47;401&#47;description | Only the runtime&#39;s local socket or named pipe may issue approvals&#46; |
| &#47;responses&#47;409&#47;description | No public MCP listener is running&#46; |
| &#47;responses&#47;422&#47;description | The administrator&#44; token device&#44; principal&#44; scope or duration was refused&#46; |
| &#47;summary | Issue one administrator&#39;s approval code for an MCP token device&#46; Local socket only&#46; |

## `POST /v1/search`

| Recorded field | Value |
|---|---|
| &#47;operationId | postSearch |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchResponse |
| &#47;responses&#47;200&#47;description | SearchResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | SearchResponse&#58; keyword search of the machine&#45;local index&#44; only of the segments the reader may read&#44; with the vericairn&#46;search&#45;selection&#47;1 record of it&#46; Candidates are untrusted data&#59; writes no record&#46; |

## `POST /v1/search/index`

| Recorded field | Value |
|---|---|
| &#47;operationId | postSearchIndex |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchIndexRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchIndexResponse |
| &#47;responses&#47;200&#47;description | SearchIndexResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | SearchIndexResponse&#58; bring the machine&#45;local index up to date with the records and pins&#44; or rebuild it&#59; the segments the caller may read&#46; Writes no record&#46; |

## `POST /v1/search/replay`

| Recorded field | Value |
|---|---|
| &#47;operationId | postSearchReplay |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchReplayRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchReplayResponse |
| &#47;responses&#47;200&#47;description | SearchReplayResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | SearchReplayResponse&#58; rerun recorded selections on exactly their basis&#44; this copy&#39;s or their commit&#39;s from local history&#44; and compare&#59; otherwise say why&#44; never approximating&#46; Writes nothing&#46; |

## `POST /v1/security-reports/poll`

| Recorded field | Value |
|---|---|
| &#47;operationId | postSecurity&#45;reportsPoll |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportsPollRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportsResponse |
| &#47;responses&#47;200&#47;description | SecurityReportsResponse&#58; the operator&#39;s view of each declared repository&#39;s latest read and each observed advisory revision by identifier&#44; state&#44; severity and content hash&#44; never its text&#59; held says whether releases wait&#46; Any other principal receives the same refusal whatever exists&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Read every repository a product&#39;s security&#45;reports declaration names now&#44; through its reader&#44; as the operator&#59; nothing is recorded or posted&#46; Keeps each advisory&#39;s identifier&#44; state&#44; severity and response hash on this machine&#44; never its text&#46; |

## `POST /v1/security-reports/triage`

| Recorded field | Value |
|---|---|
| &#47;operationId | postSecurity&#45;reportsTriage |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportTriageRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportsResponse |
| &#47;responses&#47;200&#47;description | SecurityReportsResponse&#58; the operator&#39;s view of each declared repository&#39;s latest read and each observed advisory revision by identifier&#44; state&#44; severity and content hash&#44; never its text&#59; held says whether releases wait&#46; Any other principal receives the same refusal whatever exists&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Record the operator&#39;s triage of one observed advisory revision&#44; named by identifier&#44; repository and content hash&#44; with its disposition and reason&#46; A changed revision needs triage again&#46; |

## `POST /v1/shutdown`

| Recorded field | Value |
|---|---|
| &#47;operationId | postShutdown |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;202&#47;description | The daemon will stop&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Ask the daemon to stop&#59; closing a client never stops it&#46; |

## `POST /v1/standing/outputs`

| Recorded field | Value |
|---|---|
| &#47;operationId | postStandingOutputs |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;StandingOutputRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | From 0&#46;9&#46;4&#58; record one output of a standing agent&#39;s occurrence&#44; a possibility&#44; an ask or a publication request&#44; by the contributor of the assignment that carries it&#59; the runtime names what raised it&#44; and another principal disposes of it&#46; |

## `GET /v1/status`

| Recorded field | Value |
|---|---|
| &#47;operationId | getStatus |
| &#47;parameters&#47;0&#47;description | Include summaries of closed run exposure intervals&#46; |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | runHistory |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | boolean |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Current status as human text and canonical JSON&#46; Its compact attention references are derived from records alone&#46; Run exposure intervals and stops also use this runtime&#39;s local evidence&#46; |

## `POST /v1/status/observations`

| Recorded field | Value |
|---|---|
| &#47;operationId | postStatusObservations |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EstateObserveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Record a person&#39;s explicit observation of estate status&#44; with runtime&#45;supplied timestamp and hashes of the record set&#44; pin and status&#46; Agents cannot author it&#59; ordinary reads remain read&#45;only&#46; |

## `GET /v1/templates`

| Recorded field | Value |
|---|---|
| &#47;operationId | getTemplates |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TemplatesResponse |
| &#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Available exact template contracts&#46; Installing or reading a template grants no authority&#46; |

## `POST /v1/templates/render`

| Recorded field | Value |
|---|---|
| &#47;operationId | postTemplatesRender |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TemplateRenderRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TemplateRenderResponse |
| &#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Read&#45;only preparation or checking against a separately bound exact subject and recorded adoption&#59; complete required content at every depth&#44; without review or acceptance&#46; |

## `GET /v1/validate`

| Recorded field | Value |
|---|---|
| &#47;operationId | getValidate |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Validate every record and the manifest&#46; |

## `POST /v1/work/amend`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkAmend |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AmendRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Request an amendment&#59; it authorizes nothing&#46; |

## `POST /v1/work/assign`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkAssign |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AssignRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Delegate a work order to a contributor under a brief&#46; |

## `POST /v1/work/attempt`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkAttempt |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttemptRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Record the start of an attempt&#46; |

## `POST /v1/work/new`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkNew |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkNewRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Create a work order from fields&#44; with the same validation&#44; refusals and author signing as POST &#47;v1&#47;records for work&#45;order&#46; |

## `POST /v1/work/progress`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkProgress |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkProgressRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkProgressResponse |
| &#47;responses&#47;200&#47;description | WorkProgressResponse&#58; the latest agent claim&#44; a written record only for a completed phase&#44; or a problem when refused&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Publish the contributor&#39;s latest progress claim on its own attempt&#46; Active notes replace local state&#46; A completed phase is recorded once&#44; and an identical retry returns its record&#46; For a withheld MCP completion&#44; retry through the bound run&#44; unbound stdio session or authenticated network device that wrote it&#46; Claims never establish worker liveness&#44; scope or acceptance&#46; |

## `POST /v1/work/result`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkResult |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResultRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Submit a result with exact duty proof bindings&#59; a duty result requires the current attempt hash and an admitted signature&#46; |

## `POST /v1/work/review`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkReview |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResultReviewRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | Review the expected exact result revision with its evidence read&#44; signed as the acting principal&#59; no acceptance is recorded&#46; |

## `POST /v1/work/takeover`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkTakeover |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TakeoverRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;description | TakeoverResponse&#58; the hand&#45;over recorded and the stops asked&#59; a problem inside when nothing was recorded&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | Hand a step an agent holds over to a person&#58; a new assignment of the step to the person&#44; carrying the agent&#39;s brief with the agent&#39;s assignment among its sources&#44; which holds the step from then on&#59; every run of the agent&#39;s assignment still in flight is asked to stop&#44; each stop&#39;s facts reported as observed&#46; Recorded by a person only&#44; the one taking the step over&#44; the sponsor of its goal or an operator&#44; never by an agent&#46; |

## `GET /v1/work/{key}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getWorkKey |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | What an observer sees of a work order&#46; |

## `GET /v1/work/{key}/brief`

| Recorded field | Value |
|---|---|
| &#47;operationId | getWorkKeyBrief |
| &#47;parameters&#47;0&#47;in | query |
| &#47;parameters&#47;0&#47;name | recipient |
| &#47;parameters&#47;0&#47;required | false |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;parameters&#47;1&#47;in | query |
| &#47;parameters&#47;1&#47;name | assignment |
| &#47;parameters&#47;1&#47;required | false |
| &#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;parameters&#47;2&#47;in | query |
| &#47;parameters&#47;2&#47;name | progress |
| &#47;parameters&#47;2&#47;required | false |
| &#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;parameters&#47;3&#47;in | query |
| &#47;parameters&#47;3&#47;name | status |
| &#47;parameters&#47;3&#47;required | false |
| &#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;parameters&#47;4&#47;in | query |
| &#47;parameters&#47;4&#47;name | decision |
| &#47;parameters&#47;4&#47;required | false |
| &#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;parameters&#47;5&#47;in | query |
| &#47;parameters&#47;5&#47;name | result |
| &#47;parameters&#47;5&#47;required | false |
| &#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;parameters&#47;6&#47;in | query |
| &#47;parameters&#47;6&#47;name | handoff |
| &#47;parameters&#47;6&#47;required | false |
| &#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | The brief of a work order&#58; everything a contributor needs&#44; from the records alone&#46; |

## `POST /v1/work/{key}/move-plan`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkKeyMove&#45;plan |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkMovePlanRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkMovePlanResponse |
| &#47;responses&#47;200&#47;description | The complete result&#44; including refusal findings or receipts from an interrupted batch&#46; No records are stored on a stale preparation or validation refusal&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | WorkMovePlan&#58; compare the complete expected planned&#45;work membership and all hashes&#44; validate every successor&#44; then store the batch&#46; No writes on a conflict or validation refusal&#46; |

## `POST /v1/work/{key}/placement`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWorkKeyPlacement |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | key |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkPlaceRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | WorkPlace&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `GET /v1/writing-exceptions`

| Recorded field | Value |
|---|---|
| &#47;operationId | getWriting&#45;exceptions |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;summary | WritingExceptionsResponse&#58; registry history&#44; authors&#44; reasons&#44; scopes&#44; counts and exact warning and excepted locations with the basis&#46; |

## `POST /v1/writing-exceptions`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWriting&#45;exceptions |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | WritingExceptionAdd&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## `GET /v1/writing-exceptions/{id}`

| Recorded field | Value |
|---|---|
| &#47;operationId | getWriting&#45;exceptionsId |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;summary | WritingExceptionsResponse for one entry identity&#44; including removal history and current matches&#59; creates no record&#46; |

## `POST /v1/writing-exceptions/{id}/remove`

| Recorded field | Value |
|---|---|
| &#47;operationId | postWriting&#45;exceptionsIdRemove |
| &#47;parameters&#47;0&#47;in | path |
| &#47;parameters&#47;0&#47;name | id |
| &#47;parameters&#47;0&#47;required | true |
| &#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WritingExceptionRemoveRequest |
| &#47;requestBody&#47;required | true |
| &#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;summary | WritingExceptionRemove&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## Complete OpenAPI fields

| Recorded field | Value |
|---|---|
| &#47;components&#47;schemas&#47;AdmitRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;AdmitRequest&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;AdmitRequest&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;AdmitRequest&#47;properties&#47;passphrase&#47;type | string |
| &#47;components&#47;schemas&#47;AdmitRequest&#47;properties&#47;recovery&#47;type | string |
| &#47;components&#47;schemas&#47;AdmitRequest&#47;type | object |
| &#47;components&#47;schemas&#47;AmendRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;AmendRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;AmendRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;AmendRequest&#47;type | object |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;brief&#47;type | object |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;contributor&#47;type | string |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;prompt&#47;type | object |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;AssignRequest&#47;properties&#47;workOrder&#47;type | string |
| &#47;components&#47;schemas&#47;AssignRequest&#47;type | object |
| &#47;components&#47;schemas&#47;AttemptRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;AttemptRequest&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;AttemptRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;AttemptRequest&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;AttemptRequest&#47;properties&#47;workspace&#47;type | string |
| &#47;components&#47;schemas&#47;AttemptRequest&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;properties&#47;subjectId&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;properties&#47;subjectType&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;required&#47;1 | kind |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;required&#47;2 | subjectType |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;required&#47;3 | subjectId |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;required&#47;4 | expected |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;item&#47;allOf&#47;0&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionNotice |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;item&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;item&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;problem&#47;allOf&#47;0&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;Problem |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;problem&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionAcknowledgeResponse&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;acknowledgedAt&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;acknowledgedAt&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;asOf&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;description | The exact delivered ask&#39;s question and recommendation&#46; Absent on other notices and older runtimes&#46; |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;properties&#47;question&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;properties&#47;queued&#47;description | The number of additional asks waiting for the recipient&#46; Omitted when none are queued&#46; |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;properties&#47;queued&#47;type | integer |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;properties&#47;recommendation&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;properties&#47;subject&#47;description | The subject as it is named for the recipient&#44; when the ask has a subject&#46; |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;required&#47;0 | question |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;required&#47;1 | recommendation |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;ask&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;attentionState&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;nextAction&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;policy&#47;description | Optional exact PolicyFindingDto&#44; including its basis digest and time&#44; with the time origin and OperatorDutyDto preparation and linked asks for this principal&#46; The policy read carries the full basis inventory&#46; Missing on older runtimes&#59; no approval or completion is inferred from a notice&#46; |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;policy&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;policy&#47;properties&#47;finding&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;policy&#47;properties&#47;operator&#47;type | array |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;policy&#47;properties&#47;origin&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;policy&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;attempts&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;attempts&#47;type | array |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;closing&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;deliverable&#47;type | boolean |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;due&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;eventKey&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;occurrence&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;opening&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;properties&#47;zone&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;reminder&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;revision&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;state&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;subjectId&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;subjectType&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;target&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;target&#47;properties&#47;hash&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;target&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;target&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;target&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;target&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;properties&#47;why&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionNotice&#47;type | object |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;asOf&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;eventsCursor&#47;description | The event journal&#39;s position as of this read&#44; sealed for the reader &#40;0&#46;9&#46;2&#41;&#59; absent when the runtime keeps no journal&#46; |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;eventsCursor&#47;nullable | true |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;eventsCursor&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;items&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionNotice |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;items&#47;type | array |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;retainedMissedReminderKeys&#47;description | Event keys for missed&#45;window alerts the runtime still retains for this principal&#44; including alerts temporarily absent from items&#44; such as during a goal pause&#46; An empty list means no missed&#45;alert keys are retained for the principal&#46; The field is omitted if there is no event cursor or any retained missed alert has a subject or source the principal cannot read&#46; Clients can use the list to prune local missed&#45;alert claims and keep those claims when the field is omitted&#46; |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;retainedMissedReminderKeys&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;properties&#47;retainedMissedReminderKeys&#47;type | array |
| &#47;components&#47;schemas&#47;AttentionResponse&#47;type | object |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;maxBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;recipient&#47;type | string |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;search&#47;description | Up to five search queries&#59; the top three new candidates of each become optional sources pinned by exact hash that grant no authority&#46; |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;search&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;search&#47;maxItems | 5 |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;search&#47;type | array |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;view&#47;type | object |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;properties&#47;workOrder&#47;type | string |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;required&#47;0 | workOrder |
| &#47;components&#47;schemas&#47;BriefContextRequest&#47;type | object |
| &#47;components&#47;schemas&#47;BriefResponse&#47;properties&#47;json&#47;type | object |
| &#47;components&#47;schemas&#47;BriefResponse&#47;properties&#47;jsonMeasurement&#47;type | object |
| &#47;components&#47;schemas&#47;BriefResponse&#47;properties&#47;markdown&#47;type | string |
| &#47;components&#47;schemas&#47;BriefResponse&#47;properties&#47;markdownMeasurement&#47;type | object |
| &#47;components&#47;schemas&#47;BriefResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;BriefResponse&#47;required&#47;0 | markdown |
| &#47;components&#47;schemas&#47;BriefResponse&#47;required&#47;1 | json |
| &#47;components&#47;schemas&#47;BriefResponse&#47;type | object |
| &#47;components&#47;schemas&#47;CertificateRotateRequest&#47;properties&#47;compromised&#47;type | boolean |
| &#47;components&#47;schemas&#47;CertificateRotateRequest&#47;properties&#47;identity&#47;type | boolean |
| &#47;components&#47;schemas&#47;CertificateRotateRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;CertificateRotateRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;ask&#47;type | object |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;checkStatus&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;mergeCommit&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;observation&#47;type | object |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;operation&#47;type | object |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;pullRequest&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;ChangeResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ChangesMergeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesMergeRequest&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesMergeRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesMergeRequest&#47;properties&#47;pullRequest&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesMergeRequest&#47;properties&#47;reconciliation&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesMergeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ChangesObserveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesObserveRequest&#47;properties&#47;cancel&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesObserveRequest&#47;properties&#47;operation&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesObserveRequest&#47;properties&#47;resume&#47;type | boolean |
| &#47;components&#47;schemas&#47;ChangesObserveRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;body&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;reconciliation&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesOpenRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ChangesPushRequest&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesPushRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesPushRequest&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesPushRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesPushRequest&#47;properties&#47;reconciliation&#47;type | string |
| &#47;components&#47;schemas&#47;ChangesPushRequest&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;expires&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;grantee&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;recipient&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;scope&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationDelegateRequest&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;availability&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;availabilityNow&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;conflicts&#47;type | array |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;fields&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;observedAt&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;quietHours&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;recipient&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;revisionHash&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;revisions&#47;type | array |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;template&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;properties&#47;unavailable&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationProfile&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;authority&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;basis&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;recipient&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;scope&#47;type | string |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;properties&#47;values&#47;type | object |
| &#47;components&#47;schemas&#47;CommunicationSetRequest&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionCompareRequest&#47;properties&#47;audience&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionCompareRequest&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionCompareRequest&#47;properties&#47;selection&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionCompareRequest&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;currentness&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;differences&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;problems&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;snapshot&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;properties&#47;version&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionComparison&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionPage&#47;properties&#47;items&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionPageItem |
| &#47;components&#47;schemas&#47;CompanionPage&#47;properties&#47;items&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionPage&#47;properties&#47;number&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionPage&#47;properties&#47;total&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionPage&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionPageItem&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionPageItem&#47;properties&#47;recordType&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionPageItem&#47;properties&#47;revision&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionPageItem&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionPageItem&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;audience&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;contract&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;declaration&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;field&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;generator&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;index&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;page&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;revision&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;selection&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;properties&#47;snapshot&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionRequest&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;audience&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;completeness&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;contentHash&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;currentness&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;generator&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;inputDigest&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;page&#47;allOf&#47;0&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionPage |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;page&#47;nullable | true |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;page&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;snapshot&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;sources&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;properties&#47;version&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionResponse&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;bytes&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;current&#47;type | boolean |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;recordType&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionSource&#47;type | object |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;coverage&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;destinations&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;generators&#47;type | array |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;manifestSnapshot&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;snapshot&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;properties&#47;version&#47;type | integer |
| &#47;components&#47;schemas&#47;CompanionsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;maxBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;search&#47;description | Up to five search queries&#59; the top three new candidates of each become optional sources pinned by exact hash that grant no authority&#46; |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;search&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;search&#47;maxItems | 5 |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;search&#47;type | array |
| &#47;components&#47;schemas&#47;ContextRequest&#47;properties&#47;workOrder&#47;type | string |
| &#47;components&#47;schemas&#47;ContextRequest&#47;required&#47;0 | workOrder |
| &#47;components&#47;schemas&#47;ContextRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ContextResponse&#47;properties&#47;package&#47;type | object |
| &#47;components&#47;schemas&#47;ContextResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ContextResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;ContextResponse&#47;required&#47;0 | text |
| &#47;components&#47;schemas&#47;ContextResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionBasisDocument&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionBasisDocument&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionBasisDocument&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionBasisResponse&#47;properties&#47;baseCommit&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionBasisResponse&#47;properties&#47;documents&#47;type | array |
| &#47;components&#47;schemas&#47;DecisionBasisResponse&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionBasisResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DecisionBasisResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionBasisResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;affects&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;affects&#47;type | array |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;answeredAt&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;ask&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;baseCommit&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;decidedAt&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;documents&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;documents&#47;type | array |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;effects&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;effects&#47;type | array |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;expectedAsk&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;notAuthorized&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;notAuthorized&#47;type | array |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;stake&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;statement&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;synthesis&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;1 | ask |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;2 | statement |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;3 | answeredAt |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;4 | baseCommit |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;5 | title |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;6 | summary |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;7 | synthesis |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;8 | effects |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;required&#47;9 | documents |
| &#47;components&#47;schemas&#47;DecisionNewRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionNewResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DecisionNewResponse&#47;properties&#47;pins&#47;type | array |
| &#47;components&#47;schemas&#47;DecisionNewResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionNewResponse&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;DecisionNewResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;draft&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;estate&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;evidence&#47;type | array |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;expiresAt&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;node&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;openedAt&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;openedByDevice&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;preparedAt&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;preparedByDevice&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;subject&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;subjectState&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;subjectStatus&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;properties&#47;task&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoff&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffOpenRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffOpenRequest&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffOpenRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffRemoveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRemoveRequest&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRemoveRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffRemoveResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffRemoveResponse&#47;properties&#47;removed&#47;type | boolean |
| &#47;components&#47;schemas&#47;DesktopHandoffRemoveResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;draft&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;evidence&#47;type | array |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;requestId&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;subject&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;properties&#47;task&#47;type | string |
| &#47;components&#47;schemas&#47;DesktopHandoffRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffResponse&#47;properties&#47;handoff&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffsResponse&#47;properties&#47;handoffs&#47;type | array |
| &#47;components&#47;schemas&#47;DesktopHandoffsResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DesktopHandoffsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;properties&#47;custody&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;properties&#47;presence&#47;type | boolean |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;properties&#47;profiles&#47;type | array |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;properties&#47;purpose&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceCreateRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DeviceRecoveryRequest&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRecoveryRequest&#47;properties&#47;output&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRecoveryRequest&#47;properties&#47;passphrase&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRecoveryRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRecoveryRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DeviceRenameRequest&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRenameRequest&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRenameRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;counts&#47;type | boolean |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;current&#47;type | boolean |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;observations&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RevocationObserver |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;observations&#47;type | array |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;revokedAt&#47;nullable | true |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;properties&#47;revokedAt&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;0 | id |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;1 | hash |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;2 | at |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;3 | revokedAt |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;4 | counts |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;5 | current |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;required&#47;6 | observations |
| &#47;components&#47;schemas&#47;DeviceRevocationReach&#47;type | object |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;properties&#47;journalProblem&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;properties&#47;revocations&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRevocationReach |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;properties&#47;revocations&#47;type | array |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;required&#47;0 | device |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;required&#47;1 | revocations |
| &#47;components&#47;schemas&#47;DeviceRevocationReachReport&#47;type | object |
| &#47;components&#47;schemas&#47;DeviceRotateRequest&#47;properties&#47;custody&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRotateRequest&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;DeviceRotateRequest&#47;properties&#47;presence&#47;type | boolean |
| &#47;components&#47;schemas&#47;DeviceRotateRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;expectedContentHash&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;expectedDeclaration&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;includeRegions&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;level&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;options&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;overrides&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;preview&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;scope&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;template&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;contentHash&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;declaration&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;migrationBasis&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;migrationPreview&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;migrationRequired&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;pin&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;preparedContent&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;proposedDeclaration&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;retainedPins&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;properties&#47;templateContent&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentAdoptResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;level&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;options&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;overrides&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;scope&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;template&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentNewRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewResponse&#47;properties&#47;contentHash&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentNewResponse&#47;properties&#47;declaration&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentNewResponse&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentNewResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentNewResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;documents&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassPin |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;documents&#47;minItems | 1 |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;documents&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;release&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassPin |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;properties&#47;reviewer&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;required&#47;1 | reviewer |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;required&#47;2 | key |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;required&#47;3 | release |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;required&#47;4 | documents |
| &#47;components&#47;schemas&#47;DocumentPassAssignRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassAssignResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentPassAssignResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassAssignResponse&#47;properties&#47;written&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentPassAssignResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassPin&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassPin&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassPin&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;documents&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;notes&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;previous&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;records&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;release&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;updates&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPassResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;by&#47;description | Authoring principal id&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;convertRevisions&#47;default | false |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;convertRevisions&#47;description | Convert the opening revision history to a generated region&#44; preserving every existing line with its exact record&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;convertRevisions&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;decision&#47;description | Exact decision record carried by this revision&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;decision&#47;nullable | true |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;decision&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;expected&#47;description | Expected current pin record id&#59; a mismatch writes nothing&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;expected&#47;nullable | true |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;path&#47;description | Normalized file path under design&#47; or docs&#47; in the runtime&#39;s estate repository&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;renderTemplate&#47;default | false |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;renderTemplate&#47;description | Refresh existing template regions or a converted revision history&#44; including with unchanged authored bytes&#46; Authored bytes outside markers are preserved&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;renderTemplate&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;title&#47;description | Defaults to the current title or the first pin&#39;s file name without extension&#46; |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;title&#47;nullable | true |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;required&#47;0 | path |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;required&#47;1 | by |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;required&#47;2 | summary |
| &#47;components&#47;schemas&#47;DocumentPinRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;problem&#47;allOf&#47;0&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;Problem |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;problem&#47;nullable | true |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;revision&#47;format | int64 |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;revision&#47;nullable | true |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;revision&#47;type | integer |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;written&#47;nullable | true |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;written&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;written&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;written&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentPinResponse&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;findings&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;independence&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;sections&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentReviewRequest&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentSectionJudgment&#47;properties&#47;evidence&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentSectionJudgment&#47;properties&#47;rule&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionJudgment&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionJudgment&#47;properties&#47;verdict&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionJudgment&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentSectionReview&#47;properties&#47;fidelity&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionReview&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionReview&#47;properties&#47;judgments&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentSectionReview&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionReview&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentSectionsResponse&#47;properties&#47;declaration&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionsResponse&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;DocumentSectionsResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;DocumentSectionsResponse&#47;properties&#47;sections&#47;type | array |
| &#47;components&#47;schemas&#47;DocumentSectionsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;EstateObserveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;EstateObserveRequest&#47;type | object |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;description | vericairn&#46;event&#47;1&#58; a hint&#44; never authority&#44; carrying no body&#44; title&#44; summary&#44; path&#44; secret or command&#46; |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;enum&#47;0 | decision&#45;needed |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;enum&#47;1 | blocked |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;enum&#47;2 | uncertain&#45;effect |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;enum&#47;3 | failed&#45;check |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;enum&#47;4 | incident |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;enum&#47;5 | information |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;category&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;enum&#47;0 | written |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;enum&#47;1 | found |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;enum&#47;2 | raised |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;enum&#47;3 | changed |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;enum&#47;4 | acknowledged |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;enum&#47;5 | cleared |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;change&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;cursor&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;format&#47;enum&#47;0 | vericairn&#46;event&#47;1 |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;format&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;0 | record |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;1 | attention |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;2 | ask |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;3 | step |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;4 | request |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;5 | due |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;6 | run |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;enum&#47;7 | presence |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;occurrence&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;sources&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventReference |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;sources&#47;maxItems | 16 |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;sources&#47;type | array |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;subject&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventReference |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;to&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;properties&#47;to&#47;type | string |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;0 | format |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;1 | key |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;2 | cursor |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;3 | kind |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;4 | change |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;5 | at |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;6 | subject |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;required&#47;7 | sources |
| &#47;components&#47;schemas&#47;EventEnvelope&#47;type | object |
| &#47;components&#47;schemas&#47;EventReference&#47;description | A record by type&#44; id and hash&#44; or a derived subject by its kind and an opaque sha256 digest&#46; |
| &#47;components&#47;schemas&#47;EventReference&#47;properties&#47;hash&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventReference&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;EventReference&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;EventReference&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;EventReference&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;EventReference&#47;required&#47;1 | id |
| &#47;components&#47;schemas&#47;EventReference&#47;type | object |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;description | A selecting long poll&#58; what the read delivers&#44; the narrower selections each delivered event is judged by&#44; and how long to wait &#40;20 seconds by default&#41;&#46; |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;after&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;description | Every non&#45;empty list narrows&#59; a value in any one of a list&#39;s entries matches&#46; Subjects are record ids&#59; a goal matches its work orders&#44; steps and runs&#46; |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;categories&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;categories&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;categories&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;kinds&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;kinds&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;kinds&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;subjects&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;subjects&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;subjects&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;to&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;to&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;to&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;types&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;types&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;properties&#47;types&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;filter&#47;type | object |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;description | Every non&#45;empty list narrows&#59; a value in any one of a list&#39;s entries matches&#46; Subjects are record ids&#59; a goal matches its work orders&#44; steps and runs&#46; |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;categories&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;categories&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;categories&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;kinds&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;kinds&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;kinds&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;subjects&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;subjects&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;subjects&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;to&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;to&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;to&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;types&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;types&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;properties&#47;types&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;filter&#47;type | object |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;since&#47;description | A cursor the reader holds&#58; only events after it pass&#46; One that cannot be honored bounds nothing&#46; |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;properties&#47;since&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;required&#47;0 | filter |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;items&#47;type | object |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;maxItems | 32 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;selections&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;wait&#47;maximum | 25 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;wait&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;properties&#47;wait&#47;type | integer |
| &#47;components&#47;schemas&#47;EventSelectRequest&#47;type | object |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;description | The events after the cursor the reader may read&#44; for each the indices of the selections it passes&#44; and the cursor to continue from&#59; with reset&#44; re&#45;read state first&#46; |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;cursor&#47;type | string |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;events&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventEnvelope |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;events&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;problem&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;reset&#47;type | boolean |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;selected&#47;items&#47;items&#47;type | integer |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;selected&#47;items&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;properties&#47;selected&#47;type | array |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;required&#47;0 | events |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;required&#47;1 | selected |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;required&#47;2 | cursor |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;required&#47;3 | reset |
| &#47;components&#47;schemas&#47;EventSelectResponse&#47;type | object |
| &#47;components&#47;schemas&#47;EventsResponse&#47;description | The events after the cursor the reader may read&#44; and the cursor to continue from&#59; with reset&#44; re&#45;read state first&#46; |
| &#47;components&#47;schemas&#47;EventsResponse&#47;properties&#47;cursor&#47;type | string |
| &#47;components&#47;schemas&#47;EventsResponse&#47;properties&#47;events&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventEnvelope |
| &#47;components&#47;schemas&#47;EventsResponse&#47;properties&#47;events&#47;type | array |
| &#47;components&#47;schemas&#47;EventsResponse&#47;properties&#47;problem&#47;nullable | true |
| &#47;components&#47;schemas&#47;EventsResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;EventsResponse&#47;properties&#47;reset&#47;type | boolean |
| &#47;components&#47;schemas&#47;EventsResponse&#47;required&#47;0 | events |
| &#47;components&#47;schemas&#47;EventsResponse&#47;required&#47;1 | cursor |
| &#47;components&#47;schemas&#47;EventsResponse&#47;required&#47;2 | reset |
| &#47;components&#47;schemas&#47;EventsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ExportRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ExportRequest&#47;properties&#47;output&#47;type | string |
| &#47;components&#47;schemas&#47;ExportRequest&#47;type | object |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;admission&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;admits&#47;type | integer |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;custody&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;nameable&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;named&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;notNameable&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;platform&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;presence&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;reads&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;recordsSigned&#47;type | integer |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;revoked&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;signatureProblem&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;signatureVerifies&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;properties&#47;witnessedFirst&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;0 | admission |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;1 | hash |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;2 | at |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;3 | path |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;4 | nameable |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;5 | named |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;6 | reads |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;7 | witnessedFirst |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;8 | revoked |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;9 | admits |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;10 | recordsSigned |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;required&#47;11 | signatureVerifies |
| &#47;components&#47;schemas&#47;FirstAuthorityCandidate&#47;type | object |
| &#47;components&#47;schemas&#47;FirstAuthorityChange&#47;properties&#47;after&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityChange&#47;properties&#47;before&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityChange&#47;properties&#47;manifest&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityChange&#47;required&#47;0 | manifest |
| &#47;components&#47;schemas&#47;FirstAuthorityChange&#47;required&#47;1 | after |
| &#47;components&#47;schemas&#47;FirstAuthorityChange&#47;type | object |
| &#47;components&#47;schemas&#47;FirstAuthorityRequest&#47;properties&#47;admission&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityRequest&#47;properties&#47;check&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityRequest&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityRequest&#47;properties&#47;expectPlan&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityRequest&#47;type | object |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;adopted&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;applied&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;candidates&#47;type | array |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;change&#47;type | object |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;findings&#47;type | array |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;firstAuthority&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;named&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;planHash&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;remaining&#47;type | array |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;rootOperator&#47;type | string |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;properties&#47;unsettled&#47;type | boolean |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;required&#47;0 | adopted |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;required&#47;1 | unsettled |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;required&#47;2 | findings |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;required&#47;3 | candidates |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;required&#47;4 | applied |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;required&#47;5 | remaining |
| &#47;components&#47;schemas&#47;FirstAuthorityResponse&#47;type | object |
| &#47;components&#47;schemas&#47;GoalAcceptRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalAcceptRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;GoalAcceptRequest&#47;properties&#47;statement&#47;type | string |
| &#47;components&#47;schemas&#47;GoalAcceptRequest&#47;properties&#47;stepReasons&#47;type | array |
| &#47;components&#47;schemas&#47;GoalAcceptRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalActionRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalActionRequest&#47;properties&#47;expectedActiveStatusHash&#47;type | string |
| &#47;components&#47;schemas&#47;GoalActionRequest&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;GoalActionRequest&#47;properties&#47;stopRuns&#47;type | boolean |
| &#47;components&#47;schemas&#47;GoalActionRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalCloseRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalCloseRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;GoalCloseRequest&#47;properties&#47;stepReasons&#47;type | array |
| &#47;components&#47;schemas&#47;GoalCloseRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalDecideRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalDecideRequest&#47;properties&#47;evidence&#47;type | array |
| &#47;components&#47;schemas&#47;GoalDecideRequest&#47;properties&#47;paths&#47;type | array |
| &#47;components&#47;schemas&#47;GoalDecideRequest&#47;properties&#47;reasons&#47;type | string |
| &#47;components&#47;schemas&#47;GoalDecideRequest&#47;properties&#47;step&#47;type | string |
| &#47;components&#47;schemas&#47;GoalDecideRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalDueResponse&#47;properties&#47;json&#47;type | object |
| &#47;components&#47;schemas&#47;GoalDueResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;GoalDueResponse&#47;type | object |
| &#47;components&#47;schemas&#47;GoalEvaluateRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalEvaluateRequest&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;GoalEvaluateRequest&#47;properties&#47;verdicts&#47;type | array |
| &#47;components&#47;schemas&#47;GoalEvaluateRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;base&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;configuration&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;fromRun&#47;type | boolean |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;properties&#47;supersedes&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;required&#47;1 | body |
| &#47;components&#47;schemas&#47;GoalProposeCheckRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;properties&#47;exposure&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;properties&#47;steps&#47;type | array |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;required&#47;0 | message |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;required&#47;1 | ok |
| &#47;components&#47;schemas&#47;GoalProposeCheckResponse&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;GoalProposeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeRequest&#47;properties&#47;fromRun&#47;type | boolean |
| &#47;components&#47;schemas&#47;GoalProposeRequest&#47;properties&#47;supersedes&#47;type | string |
| &#47;components&#47;schemas&#47;GoalProposeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepReason&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepReason&#47;properties&#47;step&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepReason&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;allocation&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;base&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;basis&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;check&#47;type | boolean |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;configuration&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;contextPackage&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;execution&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;now&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;occurrence&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;search&#47;description | Up to five search queries whose top three new candidates each join the run&#39;s package as optional sources that grant no authority&#59; the run&#39;s intent records each selection&#46; |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;search&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;search&#47;maxItems | 5 |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;search&#47;type | array |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;settings&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;properties&#47;wallMinutes&#47;type | integer |
| &#47;components&#47;schemas&#47;GoalStepRequest&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;ask&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;assignment&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;basis&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;brief&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;changedDependencies&#47;type | array |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;decision&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;exposure&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;goal&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;notices&#47;type | array |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;permittedChanges&#47;type | array |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;request&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;route&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;routing&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;run&#47;type | object |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;properties&#47;step&#47;type | string |
| &#47;components&#47;schemas&#47;GoalStepResponse&#47;type | object |
| &#47;components&#47;schemas&#47;GoalVerdict&#47;properties&#47;condition&#47;type | integer |
| &#47;components&#47;schemas&#47;GoalVerdict&#47;properties&#47;read&#47;type | array |
| &#47;components&#47;schemas&#47;GoalVerdict&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;GoalVerdict&#47;properties&#47;verdict&#47;type | string |
| &#47;components&#47;schemas&#47;GoalVerdict&#47;type | object |
| &#47;components&#47;schemas&#47;HandoffPackage&#47;properties&#47;bytes&#47;type | integer |
| &#47;components&#47;schemas&#47;HandoffPackage&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;HandoffPackage&#47;properties&#47;payload&#47;type | object |
| &#47;components&#47;schemas&#47;HandoffPackage&#47;type | object |
| &#47;components&#47;schemas&#47;HarnessQualifyRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;HarnessQualifyRequest&#47;properties&#47;launcher&#47;type | string |
| &#47;components&#47;schemas&#47;HarnessQualifyRequest&#47;properties&#47;requireConfinement&#47;type | boolean |
| &#47;components&#47;schemas&#47;HarnessQualifyRequest&#47;properties&#47;settings&#47;type | object |
| &#47;components&#47;schemas&#47;HarnessQualifyRequest&#47;type | object |
| &#47;components&#47;schemas&#47;HistoryCheckpointRequest&#47;properties&#47;adopt&#47;type | boolean |
| &#47;components&#47;schemas&#47;HistoryCheckpointRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;HistoryCheckpointRequest&#47;properties&#47;check&#47;type | boolean |
| &#47;components&#47;schemas&#47;HistoryCheckpointRequest&#47;properties&#47;expectPlan&#47;type | string |
| &#47;components&#47;schemas&#47;HistoryCheckpointRequest&#47;type | object |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;adopted&#47;type | boolean |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;anchored&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;applied&#47;type | boolean |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;authorityChanges&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;byRemovedRoles&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;byRevokedDevices&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;deletedInHistory&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;heads&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;listed&#47;type | integer |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;notCounting&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;planHash&#47;type | string |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;trigger&#47;type | string |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;unavailable&#47;type | string |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;uncommitted&#47;type | array |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;witnessed&#47;type | integer |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;0 | trigger |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;1 | applied |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;2 | adopted |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;3 | witnessed |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;4 | listed |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;5 | heads |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;6 | anchored |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;7 | notCounting |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;8 | byRevokedDevices |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;required&#47;9 | deletedInHistory |
| &#47;components&#47;schemas&#47;HistoryCheckpointResponse&#47;type | object |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;properties&#47;attempts&#47;type | integer |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;properties&#47;code&#47;type | string |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;properties&#47;endpoint&#47;type | string |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;properties&#47;expiresAt&#47;type | string |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;properties&#47;scope&#47;type | string |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;required&#47;0 | code |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;required&#47;1 | endpoint |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;required&#47;2 | principal |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;required&#47;3 | scope |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;required&#47;4 | expiresAt |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;required&#47;5 | attempts |
| &#47;components&#47;schemas&#47;McpApprovalIssued&#47;type | object |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;properties&#47;days&#47;type | integer |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;properties&#47;renew&#47;type | string |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;properties&#47;scope&#47;type | string |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;required&#47;1 | scope |
| &#47;components&#47;schemas&#47;McpAuthorizeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;fromRun&#47;type | boolean |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;signingDevice&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;supersedes&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;NewRecordRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ObjectBytes&#47;format | binary |
| &#47;components&#47;schemas&#47;ObjectBytes&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;properties&#47;graceSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;properties&#47;intervalSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverDeclareRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;properties&#47;detail&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverReportRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ObserverWithdrawRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverWithdrawRequest&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverWithdrawRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;ObserverWithdrawRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ObserversResponse&#47;properties&#47;asOf&#47;type | string |
| &#47;components&#47;schemas&#47;ObserversResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;ObserversResponse&#47;properties&#47;observers&#47;type | array |
| &#47;components&#47;schemas&#47;ObserversResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;ObserversResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ObserversResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;basis&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;basis&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;choice&#47;enum&#47;0 | sign |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;choice&#47;enum&#47;1 | wait |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;choice&#47;enum&#47;2 | dismiss |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;choice&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;item&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;recommendationHash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;properties&#47;subject&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;required&#47;0 | item |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;required&#47;1 | choice |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;required&#47;2 | subject |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;required&#47;3 | basis |
| &#47;components&#47;schemas&#47;OperatorActChoice&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;basis&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;basis&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;dismissable&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;0 | close |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;1 | answer |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;2 | goal&#45;acceptance |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;3 | release&#45;acceptance |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;4 | milestone&#45;acceptance |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;5 | milestone&#45;result&#45;acceptance |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;enum&#47;6 | request |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;question&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;recommendation&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;recommendationHash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;recordType&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;records&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;reviews&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActReview |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;reviews&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;self&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;subject&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;subjectType&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;0 | id |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;1 | kind |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;2 | by |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;3 | title |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;4 | records |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;5 | recordType |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;6 | subjectType |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;7 | subject |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;8 | basis |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;9 | self |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;required&#47;10 | dismissable |
| &#47;components&#47;schemas&#47;OperatorActItem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActListResponse&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActListResponse&#47;properties&#47;items&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActItem |
| &#47;components&#47;schemas&#47;OperatorActListResponse&#47;properties&#47;items&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorActListResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorActListResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActListResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;properties&#47;choice&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;properties&#47;item&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;properties&#47;record&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;properties&#47;record&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;properties&#47;record&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;properties&#47;record&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActReceipt&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;all&#47;default | false |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;all&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;choices&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActChoice |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;choices&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;stake&#47;default | low |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;stake&#47;enum&#47;0 | low |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;stake&#47;enum&#47;1 | medium |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;stake&#47;enum&#47;2 | high |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;stake&#47;enum&#47;3 | critical |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;properties&#47;stake&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;required&#47;1 | choices |
| &#47;components&#47;schemas&#47;OperatorActRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActResponse&#47;properties&#47;act&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorActResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActResponse&#47;properties&#47;written&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActReceipt |
| &#47;components&#47;schemas&#47;OperatorActResponse&#47;properties&#47;written&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorActResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;properties&#47;independence&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;properties&#47;subjectHash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorActReview&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse&#47;properties&#47;items&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerItem |
| &#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse&#47;properties&#47;items&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;ask&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;consequence&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;options&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;options&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;question&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;recommendation&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;recommendationHash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;state&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;properties&#47;to&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;0 | ask |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;1 | to |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;2 | recommendation |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;3 | recommendationHash |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;4 | question |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;5 | consequence |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;6 | options |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;required&#47;7 | state |
| &#47;components&#47;schemas&#47;OperatorAnswerItem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;all&#47;default | false |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;all&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;selection&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerSelection |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;selection&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;stake&#47;default | low |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;stake&#47;enum&#47;0 | low |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;stake&#47;enum&#47;1 | medium |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;stake&#47;enum&#47;2 | high |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;stake&#47;enum&#47;3 | critical |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;properties&#47;stake&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;required&#47;1 | selection |
| &#47;components&#47;schemas&#47;OperatorAnswerRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;act&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;written&#47;items&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;written&#47;items&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;written&#47;items&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;written&#47;items&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;properties&#47;written&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorAnswerResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorAnswerSelection&#47;properties&#47;ask&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorAnswerSelection&#47;properties&#47;recommendation&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorAnswerSelection&#47;required&#47;0 | ask |
| &#47;components&#47;schemas&#47;OperatorAnswerSelection&#47;required&#47;1 | recommendation |
| &#47;components&#47;schemas&#47;OperatorAnswerSelection&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse&#47;properties&#47;items&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseItem |
| &#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse&#47;properties&#47;items&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;exitQuestion&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;result&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;reviews&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseReview |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;reviews&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;properties&#47;workOrder&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;0 | key |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;1 | workOrder |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;2 | exitQuestion |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;3 | result |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;4 | outcome |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;5 | summary |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;required&#47;6 | reviews |
| &#47;components&#47;schemas&#47;OperatorCloseItem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorClosePin&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorClosePin&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorClosePin&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;properties&#47;all&#47;default | false |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;properties&#47;all&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;properties&#47;selection&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseSelection |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;properties&#47;selection&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;required&#47;1 | selection |
| &#47;components&#47;schemas&#47;OperatorCloseRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;written&#47;items&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;written&#47;items&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;written&#47;items&#47;properties&#47;path&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;written&#47;items&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;properties&#47;written&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorCloseResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseReview&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseReview&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseReview&#47;properties&#47;independence&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseReview&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseReview&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;properties&#47;result&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;properties&#47;reviews&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;properties&#47;reviews&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;properties&#47;workOrder&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorClosePin |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;required&#47;0 | key |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;required&#47;1 | workOrder |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;required&#47;2 | result |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;required&#47;3 | reviews |
| &#47;components&#47;schemas&#47;OperatorCloseSelection&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;properties&#47;waitSeconds&#47;default | 120 |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;properties&#47;waitSeconds&#47;maximum | 240 |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;properties&#47;waitSeconds&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;properties&#47;waitSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorFinishRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;reconciliation&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;supersedes&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;waitSeconds&#47;default | 120 |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;waitSeconds&#47;maximum | 240 |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;waitSeconds&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;properties&#47;waitSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;required&#47;1 | by |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;required&#47;2 | body |
| &#47;components&#47;schemas&#47;OperatorRecordRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;change&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;nextStep&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;record&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRecordResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;required&#47;1 | expected |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;required&#47;2 | body |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;required&#47;3 | subject |
| &#47;components&#47;schemas&#47;OperatorRequestCarryRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;evidence&#47;items&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;evidence&#47;items&#47;properties&#47;location&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;evidence&#47;items&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;evidence&#47;items&#47;required&#47;0 | summary |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;evidence&#47;items&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;evidence&#47;type | array |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;link&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;operatorWords&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestWords |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorRequestCloseRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;properties&#47;source&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;properties&#47;statement&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;required&#47;1 | statement |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;required&#47;2 | source |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;required&#47;3 | at |
| &#47;components&#47;schemas&#47;OperatorRequestWords&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;properties&#47;supersedes&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;required&#47;1 | body |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;required&#47;2 | subject |
| &#47;components&#47;schemas&#47;OperatorRequestWriteRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestsResponse&#47;properties&#47;hasErrors&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorRequestsResponse&#47;properties&#47;json&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorRequestsResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorRequestsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;ask&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;checkStatus&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;finishable&#47;type | boolean |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;head&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;merge&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;mergeCommit&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;nextStep&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;pullRequest&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;record&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;recordId&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;0 | prepared |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;1 | recorded |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;2 | committed |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;3 | pushed |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;4 | opened |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;5 | merge&#45;failed |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;6 | merge&#45;uncertain |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;7 | merge&#45;queued |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;enum&#47;8 | merged |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;stage&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;subject&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;targetObservation&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;0 | identity |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;1 | recordId |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;2 | branch |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;3 | stage |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;4 | finishable |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;5 | summary |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;required&#47;6 | nextStep |
| &#47;components&#47;schemas&#47;OperatorUnfinishedAction&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedResponse&#47;properties&#47;action&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorUnfinishedAction |
| &#47;components&#47;schemas&#47;OperatorUnfinishedResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;OperatorUnfinishedResponse&#47;type | object |
| &#47;components&#47;schemas&#47;OverlapPreviewRequest&#47;properties&#47;brief&#47;type | object |
| &#47;components&#47;schemas&#47;OverlapPreviewRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;OverlapPreviewRequest&#47;type | object |
| &#47;components&#47;schemas&#47;OverlapResponse&#47;properties&#47;json&#47;type | object |
| &#47;components&#47;schemas&#47;OverlapResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;OverlapResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;alternatePackage&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;alternateRange&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;package&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;reasons&#47;type | array |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;reserved&#47;type | boolean |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesDeprecateRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesObserveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesObserveRequest&#47;properties&#47;operation&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesObserveRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesObserveRequest&#47;properties&#47;reserved&#47;type | boolean |
| &#47;components&#47;schemas&#47;PackagesObserveRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesObserveRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;instruction&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;intent&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;operation&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;packages&#47;type | array |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PackagesUnlistRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesUnlistRequest&#47;properties&#47;package&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesUnlistRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesUnlistRequest&#47;properties&#47;reserved&#47;type | boolean |
| &#47;components&#47;schemas&#47;PackagesUnlistRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;PackagesUnlistRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;device&#47;type | object |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;handle&#47;type | string |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;mac&#47;type | string |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;presenceDevice&#47;type | object |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;presenceSignature&#47;type | string |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;runtimeNonce&#47;type | string |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;properties&#47;signature&#47;type | string |
| &#47;components&#47;schemas&#47;PairingConfirm&#47;type | object |
| &#47;components&#47;schemas&#47;PairingHello&#47;properties&#47;handle&#47;type | string |
| &#47;components&#47;schemas&#47;PairingHello&#47;properties&#47;nonce&#47;type | string |
| &#47;components&#47;schemas&#47;PairingHello&#47;properties&#47;presence&#47;type | boolean |
| &#47;components&#47;schemas&#47;PairingHello&#47;type | object |
| &#47;components&#47;schemas&#47;PairingIssueRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PairingIssueRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;PairingIssueRequest&#47;properties&#47;profiles&#47;type | array |
| &#47;components&#47;schemas&#47;PairingIssueRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PolicyChangeRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;PolicyChangeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PolicyChangeRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;PolicyChangeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PolicyHashRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;PolicyHashRequest&#47;required&#47;0 | body |
| &#47;components&#47;schemas&#47;PolicyHashRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;properties&#47;definitionHash&#47;nullable | true |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;properties&#47;definitionHash&#47;type | string |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;properties&#47;problem&#47;nullable | true |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;required&#47;0 | definitionHash |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;required&#47;1 | problem |
| &#47;components&#47;schemas&#47;PolicyHashResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;asks&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;capacity&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;expiresAt&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;holds&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;label&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;registeredAt&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;renewedAt&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;roles&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;session&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;properties&#47;state&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntry&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;description | From 0&#46;9&#46;4&#58; the runtime&#39;s description of one entry of a session&#39;s list&#44; which the terms do not cover&#59; a client shows it as the runtime&#39;s&#46; |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;changes&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;changes&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;entry&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;flagged&#47;type | boolean |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;purpose&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;required&#47;0 | entry |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;required&#47;1 | type |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;required&#47;2 | key |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;required&#47;3 | purpose |
| &#47;components&#47;schemas&#47;PresenceEntryDescription&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;capacity&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;expiresAt&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;heartbeatSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;label&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;lease&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;leaseSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;registeredAt&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;roles&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceLease&#47;properties&#47;session&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLease&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceLeaseResponse&#47;properties&#47;lease&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceLeaseResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceLeaseResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;PresenceLeaseResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceLeaseResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;description | announced lists every record before the first prompt&#59; added lists those added before their prompts&#59; prompt names the signature being asked for&#59; finished says how many were signed&#46; From 0&#46;9&#46;4 an action that signs under a presence session raises announced with the session&#39;s terms before its check&#44; session with the nonce once the check is asked&#44; signed for each signature under it&#44; renewed with new terms and the reason for a renewal&#44; and ended with why the session ended&#46; A client computes the fingerprint the system dialog shows from the nonce and terms it received before it&#44; and warns instead for terms it receives with the nonce or after it&#46; |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;action&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;count&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;device&#47;description | From 0&#46;9&#46;6&#58; for a prompt&#44; the id of the admitted device whose owner&#39;s presence it waits for&#46; |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;device&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;deviceName&#47;description | From 0&#46;9&#46;6&#58; for a prompt&#44; that device&#39;s recorded name&#44; when it has one&#46; |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;deviceName&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;deviceName&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;index&#47;description | For a prompt&#44; which signature it is&#44; from 1&#59; from 0&#46;9&#46;4 also for a signature under a presence session&#46; |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;index&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;index&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;0 | announced |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;1 | added |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;2 | revised |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;3 | prompt |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;4 | finished |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;5 | session |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;6 | signed |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;7 | renewed |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;enum&#47;8 | ended |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;made&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;sequence&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;session&#47;allOf&#47;0&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceSessionNotice |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;session&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;session&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;shortHash&#47;description | From 0&#46;9&#46;4&#58; for signed and a prompt of a record&#44; the first twelve hexadecimal digits of the signed record&#39;s content hash&#46; |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;shortHash&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;shortHash&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;signatures&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceSignature |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;signatures&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;0 | sequence |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;1 | kind |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;2 | action |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;3 | count |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;4 | made |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;5 | signatures |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;required&#47;6 | text |
| &#47;components&#47;schemas&#47;PresenceNotice&#47;type | object |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;description | A read of the presence notices after a position&#44; waiting up to wait seconds &#40;0 by default&#41; for one&#46; |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;properties&#47;after&#47;description | The position the reader holds&#59; the runtime&#39;s newest when omitted&#44; so the read delivers only what comes next&#46; |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;properties&#47;after&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;properties&#47;after&#47;type | integer |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;properties&#47;wait&#47;maximum | 25 |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;properties&#47;wait&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;properties&#47;wait&#47;type | integer |
| &#47;components&#47;schemas&#47;PresencePromptsRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;description | The presence notices after the position given&#44; oldest first&#44; and the position to continue from&#46; |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;properties&#47;cursor&#47;type | integer |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;properties&#47;notices&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceNotice |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;properties&#47;notices&#47;type | array |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;properties&#47;problem&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;required&#47;0 | notices |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;required&#47;1 | cursor |
| &#47;components&#47;schemas&#47;PresencePromptsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceRegisterRequest&#47;properties&#47;capacity&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceRegisterRequest&#47;properties&#47;label&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceRegisterRequest&#47;properties&#47;leaseSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceRegisterRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceRegisterRequest&#47;properties&#47;roles&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceRegisterRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceResponse&#47;properties&#47;asOf&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceResponse&#47;properties&#47;sessions&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;description | From 0&#46;9&#46;4&#58; a presence session as a notice names it&#46; The descriptions are the runtime&#39;s own words&#44; which the terms do not cover&#46; |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;descriptions&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceEntryDescription |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;descriptions&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;descriptions&#47;type | array |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;limitSeconds&#47;maximum | 300 |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;limitSeconds&#47;minimum | 60 |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;limitSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;nonce&#47;description | For session&#58; the helper&#39;s 16&#45;byte nonce in base64url without padding&#46; |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;nonce&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;nonce&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;reason&#47;description | For renewed&#58; why&#44; in words&#46; For ended&#58; closed&#44; limit&#44; lock&#44; sleep&#44; refusal&#44; parent&#44; input&#44; declined&#44; silent&#46; |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;reason&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;secondsLeft&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;secondsLeft&#47;type | integer |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;terms&#47;description | For announced and renewed&#58; the terms&#39; exact compact canonical text &#40;vericairn&#46;presence&#45;session&#47;1&#41;&#44; types&#44; hashes&#44; counts and fixed values&#44; never a record&#39;s bytes&#46; |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;terms&#47;nullable | true |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;properties&#47;terms&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;required&#47;0 | id |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;required&#47;1 | limitSeconds |
| &#47;components&#47;schemas&#47;PresenceSessionNotice&#47;type | object |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;properties&#47;purpose&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;required&#47;1 | key |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;required&#47;2 | purpose |
| &#47;components&#47;schemas&#47;PresenceSignature&#47;type | object |
| &#47;components&#47;schemas&#47;PresentationTemplateUse&#47;properties&#47;adoption&#47;type | object |
| &#47;components&#47;schemas&#47;PresentationTemplateUse&#47;properties&#47;depth&#47;type | string |
| &#47;components&#47;schemas&#47;PresentationTemplateUse&#47;properties&#47;template&#47;type | object |
| &#47;components&#47;schemas&#47;PresentationTemplateUse&#47;type | object |
| &#47;components&#47;schemas&#47;Problem&#47;properties&#47;code&#47;type | string |
| &#47;components&#47;schemas&#47;Problem&#47;properties&#47;findings&#47;type | array |
| &#47;components&#47;schemas&#47;Problem&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;Problem&#47;type | object |
| &#47;components&#47;schemas&#47;PromptCopyRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PromptCopyRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;PromptCopyRequest&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;PromptCopyRequest&#47;properties&#47;prompt&#47;type | string |
| &#47;components&#47;schemas&#47;PromptCopyRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;properties&#47;disabled&#47;type | boolean |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;properties&#47;favorite&#47;type | boolean |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;properties&#47;hidden&#47;type | boolean |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;properties&#47;prompt&#47;type | string |
| &#47;components&#47;schemas&#47;PromptPreferenceRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PromptSaveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PromptSaveRequest&#47;properties&#47;definition&#47;type | object |
| &#47;components&#47;schemas&#47;PromptSaveRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;PromptSaveRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PromptSelection&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;PromptSelection&#47;properties&#47;prompt&#47;type | string |
| &#47;components&#47;schemas&#47;PromptSelection&#47;properties&#47;values&#47;type | object |
| &#47;components&#47;schemas&#47;PromptSelection&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;properties&#47;ask&#47;type | string |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;properties&#47;assignment&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;properties&#47;favor&#47;type | boolean |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;properties&#47;run&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;properties&#47;selection&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseRequest&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;PromptUseResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseResponse&#47;properties&#47;run&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;PromptUseResponse&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;PromptUseResponse&#47;type | object |
| &#47;components&#47;schemas&#47;PromptsResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;PromptsResponse&#47;properties&#47;prompts&#47;type | array |
| &#47;components&#47;schemas&#47;PromptsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;contract&#47;type | string |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;destination&#47;type | string |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;execution&#47;type | object |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;implementation&#47;type | string |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;limitations&#47;type | array |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;locations&#47;type | array |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;operations&#47;type | array |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;provider&#47;type | string |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;settings&#47;type | array |
| &#47;components&#47;schemas&#47;ProviderRow&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;ProviderRow&#47;type | object |
| &#47;components&#47;schemas&#47;RecordPrepareResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;RecordPrepareResponse&#47;properties&#47;prepared&#47;type | object |
| &#47;components&#47;schemas&#47;RecordPrepareResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;RecordPrepareResponse&#47;type | object |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;cutRendering&#47;type | object |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;expiresAt&#47;type | string |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;plan&#47;type | string |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;record&#47;type | object |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;properties&#47;signingDevice&#47;type | string |
| &#47;components&#47;schemas&#47;RecordPrepared&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;basisBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;clientBuild&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;objections&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseObjection |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;objections&#47;type | array |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;properties&#47;runtimeBuild&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseCheckDetails&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseObjection&#47;properties&#47;code&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObjection&#47;properties&#47;location&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObjection&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObjection&#47;properties&#47;nextAction&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObjection&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;cancel&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;limitations&#47;type | array |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;provider&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;qualified&#47;type | array |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;signing&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;properties&#47;withdrawal&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseObserveRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;basisEvidence&#47;type | array |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;candidate&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;check&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseCheckDetails |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;checkpoint&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TriggeredCheckpoint |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;operation&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;pending&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;policies&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;publish&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;publishedAt&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;release&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;releaseId&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;properties&#47;url&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseReviewAssignRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewAssignRequest&#47;properties&#47;decision&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewAssignRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewAssignRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewAssignRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;assignment&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;brief&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;requestedProgress&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;reviewer&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseReviewBriefResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;backportOf&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;backportOf&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;backportOf&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;backportOf&#47;required&#47;0 | id |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;backportOf&#47;required&#47;1 | hash |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;backportOf&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;channel&#47;enum&#47;0 | stable |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;channel&#47;enum&#47;1 | lts |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;channel&#47;enum&#47;2 | prerelease |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;channel&#47;enum&#47;3 | nightly |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;channel&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;clientBuild&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;commit&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;endOfSupport&#47;format | date&#45;time |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;endOfSupport&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;line&#47;pattern | &#94;&#91;a&#45;z0&#45;9&#93;&#91;a&#45;z0&#45;9&#46;&#45;&#93;&#123;0&#44;39&#125;&#36; |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;line&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;product&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;provider&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;reconciliation&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;ref&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;securityReportsUnread&#47;type | boolean |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;settings&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;properties&#47;workflow&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseSubmitRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;properties&#47;provider&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;properties&#47;release&#47;type | string |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;properties&#47;settings&#47;type | object |
| &#47;components&#47;schemas&#47;ReleaseWithdrawRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;agent&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;asOf&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;attempt&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;cadenceSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;claim&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkProgressClaim |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;claimPin&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;closed&#47;type | boolean |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;freshness&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;liveness&#47;type | object |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;overdue&#47;type | boolean |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;problem&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;quietSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;request&#47;type | object |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;source&#47;type | object |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;properties&#47;workerObserved&#47;type | boolean |
| &#47;components&#47;schemas&#47;RequestedProgress&#47;type | object |
| &#47;components&#47;schemas&#47;ResourceEntry&#47;properties&#47;description&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceEntry&#47;properties&#47;mimeType&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceEntry&#47;properties&#47;name&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceEntry&#47;properties&#47;request&#47;type | object |
| &#47;components&#47;schemas&#47;ResourceEntry&#47;type | object |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;estate&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;forSubscription&#47;type | boolean |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;form&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;maxBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;properties&#47;recipient&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ResourceResponse&#47;properties&#47;content&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceResponse&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceResponse&#47;properties&#47;mimeType&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ResourceResponse&#47;properties&#47;sourceHash&#47;type | string |
| &#47;components&#47;schemas&#47;ResourceResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ResourcesResponse&#47;properties&#47;estate&#47;type | string |
| &#47;components&#47;schemas&#47;ResourcesResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;ResourcesResponse&#47;properties&#47;resources&#47;type | array |
| &#47;components&#47;schemas&#47;ResourcesResponse&#47;type | object |
| &#47;components&#47;schemas&#47;ResultRequest&#47;properties&#47;attempt&#47;type | string |
| &#47;components&#47;schemas&#47;ResultRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;ResultRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ResultRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;ResultRequest&#47;type | object |
| &#47;components&#47;schemas&#47;ResultReviewRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;ResultReviewRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;ResultReviewRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;ResultReviewRequest&#47;properties&#47;result&#47;type | string |
| &#47;components&#47;schemas&#47;ResultReviewRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;properties&#47;evidence&#47;type | string |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;required&#47;0 | kind |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;required&#47;1 | identity |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;required&#47;2 | evidence |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;required&#47;3 | at |
| &#47;components&#47;schemas&#47;RevocationObserver&#47;type | object |
| &#47;components&#47;schemas&#47;RevokeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RevokeRequest&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;RevokeRequest&#47;properties&#47;passphrase&#47;type | string |
| &#47;components&#47;schemas&#47;RevokeRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;RevokeRequest&#47;properties&#47;recovery&#47;type | string |
| &#47;components&#47;schemas&#47;RevokeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;liveness&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;observation&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;observedAt&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;observedBy&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;settlement&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileItem&#47;type | object |
| &#47;components&#47;schemas&#47;RunReconcileRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileRequest&#47;properties&#47;presenceDevice&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileRequest&#47;properties&#47;settlements&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileRequest&#47;properties&#47;settlements&#47;type | array |
| &#47;components&#47;schemas&#47;RunReconcileRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;openRuns&#47;type | integer |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;prepared&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RecordPrepared |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;runs&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunReconcileItem |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;runs&#47;type | array |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;RunReconcileResponse&#47;type | object |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;cap&#47;type | object |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;notices&#47;type | array |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;operation&#47;type | object |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;RunResponse&#47;properties&#47;workspace&#47;type | string |
| &#47;components&#47;schemas&#47;RunResponse&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;agent&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;cap&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;charged&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;execution&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;executionObserved&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;generic&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;goal&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;heartbeat&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;launcher&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;liveness&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;machine&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;observed&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;operationHash&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;operationRevision&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;requestedProgress&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;retainedSourcePins&#47;type | array |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;scope&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;signals&#47;type | array |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;stop&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;usage&#47;type | object |
| &#47;components&#47;schemas&#47;RunRow&#47;properties&#47;workspace&#47;type | string |
| &#47;components&#47;schemas&#47;RunRow&#47;type | object |
| &#47;components&#47;schemas&#47;RunSettleRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RunSettleRequest&#47;properties&#47;recordsChecked&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunSettleRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;properties&#47;operation&#47;type | object |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;RunSettleResponse&#47;type | object |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;agent&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;allocation&#47;type | object |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;base&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;branch&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;configuration&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;contextPackage&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;execution&#47;type | object |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;goal&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;launcher&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;prompt&#47;type | object |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;search&#47;description | Up to five search queries whose top three new candidates each join the run&#39;s package as optional sources that grant no authority&#59; the run&#39;s intent records each selection&#46; |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;search&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;search&#47;maxItems | 5 |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;search&#47;type | array |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;settings&#47;type | object |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;properties&#47;wallMinutes&#47;type | integer |
| &#47;components&#47;schemas&#47;RunStartRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RunStopRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopRequest&#47;properties&#47;expectedOperationHash&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopRequest&#47;properties&#47;expectedStopReason&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopRequest&#47;properties&#47;graceSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;RunStopRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopRequest&#47;type | object |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;properties&#47;run&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;properties&#47;state&#47;type | string |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;properties&#47;stop&#47;type | object |
| &#47;components&#47;schemas&#47;RunStopResponse&#47;type | object |
| &#47;components&#47;schemas&#47;RunsResponse&#47;properties&#47;exposureRefusals&#47;type | array |
| &#47;components&#47;schemas&#47;RunsResponse&#47;properties&#47;exposureStops&#47;type | array |
| &#47;components&#47;schemas&#47;RunsResponse&#47;properties&#47;goals&#47;type | array |
| &#47;components&#47;schemas&#47;RunsResponse&#47;properties&#47;readingRunsByMachine&#47;type | array |
| &#47;components&#47;schemas&#47;RunsResponse&#47;properties&#47;runs&#47;type | array |
| &#47;components&#47;schemas&#47;RunsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;audience&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;excerpt&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchExcerpt |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;fields&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;fields&#47;type | array |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;kind&#47;enum&#47;0 | record |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;kind&#47;enum&#47;1 | document |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;kind&#47;enum&#47;2 | knowledge |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;pin&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;rank&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;score&#47;description | BM25 from the candidate&#39;s own audience segment&#44; times 10&#44;000&#44; rounded half away from zero&#46; |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;score&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;source&#47;type | object |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;state&#47;enum&#47;0 | selected |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;state&#47;enum&#47;1 | duplicate |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;state&#47;enum&#47;2 | below&#45;limit |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;state&#47;enum&#47;3 | excluded |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;state&#47;enum&#47;4 | index&#45;fault |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;state&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;0 | rank |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;1 | score |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;2 | kind |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;3 | state |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;4 | title |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;5 | source |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;6 | pin |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;7 | fields |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;required&#47;8 | audience |
| &#47;components&#47;schemas&#47;SearchCandidate&#47;type | object |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;properties&#47;label&#47;type | string |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;properties&#47;length&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;properties&#47;start&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;required&#47;0 | start |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;required&#47;1 | length |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;required&#47;2 | text |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;required&#47;3 | label |
| &#47;components&#47;schemas&#47;SearchExcerpt&#47;type | object |
| &#47;components&#47;schemas&#47;SearchIndexRequest&#47;properties&#47;rebuild&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchIndexRequest&#47;type | object |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;current&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;elapsedMilliseconds&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;indexBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;method&#47;type | string |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;revision&#47;type | string |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;segments&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchSegment |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;segments&#47;type | array |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;sourceBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;unavailable&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;properties&#47;unavailable&#47;type | array |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;required&#47;0 | text |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;required&#47;1 | method |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;required&#47;2 | current |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;required&#47;3 | segments |
| &#47;components&#47;schemas&#47;SearchIndexResponse&#47;type | object |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;basis&#47;enum&#47;0 | current |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;basis&#47;enum&#47;1 | copy |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;basis&#47;enum&#47;2 | commit |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;basis&#47;enum&#47;3 | unavailable |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;basis&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;differences&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;differences&#47;type | array |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;matches&#47;nullable | true |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;matches&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;replayed&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;properties&#47;selection&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;required&#47;0 | selection |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;required&#47;1 | replayed |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;required&#47;2 | basis |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;required&#47;3 | message |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;required&#47;4 | differences |
| &#47;components&#47;schemas&#47;SearchReplayOutcome&#47;type | object |
| &#47;components&#47;schemas&#47;SearchReplayRequest&#47;properties&#47;record&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayRequest&#47;properties&#47;selection&#47;type | object |
| &#47;components&#47;schemas&#47;SearchReplayRequest&#47;properties&#47;selectionHash&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayRequest&#47;type | object |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;properties&#47;outcomes&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchReplayOutcome |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;properties&#47;outcomes&#47;type | array |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;required&#47;0 | text |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;required&#47;1 | outcomes |
| &#47;components&#47;schemas&#47;SearchReplayResponse&#47;type | object |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;allowStale&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;limit&#47;default | 10 |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;limit&#47;maximum | 50 |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;limit&#47;minimum | 1 |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;limit&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;method&#47;default | keyword |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;method&#47;description | Semantic search needs a semantic search Adapter&#44; which this release does not include&#59; it is refused with its reason&#46; |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;method&#47;enum&#47;0 | keyword |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;method&#47;enum&#47;1 | semantic |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;method&#47;type | string |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;principal&#47;description | The principal the search is for&#59; it narrows what the caller may read and never widens it&#46; A device&#45;signed request names its own principal or none&#46; |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;principal&#47;type | string |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;query&#47;description | At most 1&#44;024 UTF&#45;8 bytes&#58; words&#44; double&#45;quoted phrases and the filters type&#58;&#44; kind&#58;&#44; path&#58;&#44; key&#58;&#44; since&#58;&#44; before&#58; and history&#46; Anything else&#44; including engine syntax&#44; is matched as text&#46; |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;query&#47;maxLength | 1024 |
| &#47;components&#47;schemas&#47;SearchRequest&#47;properties&#47;query&#47;type | string |
| &#47;components&#47;schemas&#47;SearchRequest&#47;required&#47;0 | query |
| &#47;components&#47;schemas&#47;SearchRequest&#47;type | object |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;candidates&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchCandidate |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;candidates&#47;type | array |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;completeness&#47;type | string |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;current&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;more&#47;type | boolean |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;selection&#47;description | The vericairn&#46;search&#45;selection&#47;1 record of the search&#44; with its own hash&#46; |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;selection&#47;type | object |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;SearchResponse&#47;properties&#47;trust&#47;type | string |
| &#47;components&#47;schemas&#47;SearchResponse&#47;required&#47;0 | text |
| &#47;components&#47;schemas&#47;SearchResponse&#47;required&#47;1 | candidates |
| &#47;components&#47;schemas&#47;SearchResponse&#47;required&#47;2 | current |
| &#47;components&#47;schemas&#47;SearchResponse&#47;required&#47;3 | more |
| &#47;components&#47;schemas&#47;SearchResponse&#47;type | object |
| &#47;components&#47;schemas&#47;SearchSegment&#47;properties&#47;audience&#47;type | string |
| &#47;components&#47;schemas&#47;SearchSegment&#47;properties&#47;documents&#47;type | string |
| &#47;components&#47;schemas&#47;SearchSegment&#47;properties&#47;passages&#47;type | integer |
| &#47;components&#47;schemas&#47;SearchSegment&#47;properties&#47;records&#47;type | string |
| &#47;components&#47;schemas&#47;SearchSegment&#47;required&#47;0 | audience |
| &#47;components&#47;schemas&#47;SearchSegment&#47;required&#47;1 | passages |
| &#47;components&#47;schemas&#47;SearchSegment&#47;required&#47;2 | records |
| &#47;components&#47;schemas&#47;SearchSegment&#47;required&#47;3 | documents |
| &#47;components&#47;schemas&#47;SearchSegment&#47;type | object |
| &#47;components&#47;schemas&#47;SectionBriefResponse&#47;properties&#47;brief&#47;type | object |
| &#47;components&#47;schemas&#47;SectionBriefResponse&#47;properties&#47;presentation&#47;type | object |
| &#47;components&#47;schemas&#47;SectionBriefResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;SectionBriefResponse&#47;type | object |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;properties&#47;advisory&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;properties&#47;disposition&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;properties&#47;repository&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportTriageRequest&#47;type | object |
| &#47;components&#47;schemas&#47;SecurityReportsPollRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportsPollRequest&#47;type | object |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;held&#47;type | boolean |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;reads&#47;type | array |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;reports&#47;type | array |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;properties&#47;triage&#47;type | object |
| &#47;components&#47;schemas&#47;SecurityReportsResponse&#47;type | object |
| &#47;components&#47;schemas&#47;SignedRecordRequest&#47;properties&#47;device&#47;type | string |
| &#47;components&#47;schemas&#47;SignedRecordRequest&#47;properties&#47;plan&#47;type | string |
| &#47;components&#47;schemas&#47;SignedRecordRequest&#47;properties&#47;renderedHash&#47;type | string |
| &#47;components&#47;schemas&#47;SignedRecordRequest&#47;properties&#47;signature&#47;type | string |
| &#47;components&#47;schemas&#47;SignedRecordRequest&#47;type | object |
| &#47;components&#47;schemas&#47;StandingOutputRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;StandingOutputRequest&#47;properties&#47;body&#47;type | object |
| &#47;components&#47;schemas&#47;StandingOutputRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;StandingOutputRequest&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;StandingOutputRequest&#47;type | object |
| &#47;components&#47;schemas&#47;StopDrillRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;StopDrillRequest&#47;properties&#47;graceSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;StopDrillRequest&#47;properties&#47;limitSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;StopDrillRequest&#47;type | object |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;containedAt&#47;type | string |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;graceSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;lastWriteAt&#47;type | string |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;limitSeconds&#47;type | integer |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;passed&#47;type | boolean |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;requestedAt&#47;type | string |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;stopToContainedMilliseconds&#47;type | integer |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;stopToLastWriteMilliseconds&#47;type | integer |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;properties&#47;verification&#47;type | object |
| &#47;components&#47;schemas&#47;StopDrillResponse&#47;type | object |
| &#47;components&#47;schemas&#47;TakeoverRequest&#47;properties&#47;assignment&#47;type | string |
| &#47;components&#47;schemas&#47;TakeoverRequest&#47;properties&#47;basis&#47;type | string |
| &#47;components&#47;schemas&#47;TakeoverRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;TakeoverRequest&#47;properties&#47;contributor&#47;type | string |
| &#47;components&#47;schemas&#47;TakeoverRequest&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;TakeoverRequest&#47;type | object |
| &#47;components&#47;schemas&#47;TakeoverResponse&#47;properties&#47;assignment&#47;type | object |
| &#47;components&#47;schemas&#47;TakeoverResponse&#47;properties&#47;message&#47;type | string |
| &#47;components&#47;schemas&#47;TakeoverResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;TakeoverResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;TakeoverResponse&#47;properties&#47;stops&#47;type | array |
| &#47;components&#47;schemas&#47;TakeoverResponse&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;bytes&#47;type | integer |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;cohesion&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;complete&#47;type | boolean |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;declaration&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;declarationHash&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;fidelity&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;options&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;problem&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;purpose&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;quality&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;role&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;roleBrief&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;section&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;sources&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;properties&#47;template&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateBriefDto&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateCheckDto&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateCheckDto&#47;properties&#47;outcome&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateCheckDto&#47;properties&#47;summary&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateCheckDto&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateDto&#47;properties&#47;definition&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateDto&#47;properties&#47;pin&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateDto&#47;type | object |
| &#47;components&#47;schemas&#47;TemplatePinDto&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;TemplatePinDto&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;TemplatePinDto&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;TemplatePinDto&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRecordReference&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRecordReference&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRecordReference&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRecordReference&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;adoption&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;authored&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;candidate&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;contextPins&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;depth&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;explanation&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;maxBytes&#47;type | integer |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;subject&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;properties&#47;template&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderRequest&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;properties&#47;bytes&#47;type | integer |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;properties&#47;checks&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;properties&#47;text&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;properties&#47;use&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateRenderResponse&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;checks&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;cohesion&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;contentHash&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;definition&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;reasons&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;required&#47;type | boolean |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;requiredFidelity&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;review&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;sourceDigest&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;sources&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;state&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;properties&#47;writer&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSectionDto&#47;type | object |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;bytes&#47;type | integer |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;content&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;hash&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;id&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;identity&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;records&#47;type | array |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;properties&#47;status&#47;type | string |
| &#47;components&#47;schemas&#47;TemplateSourceDto&#47;type | object |
| &#47;components&#47;schemas&#47;TemplatesResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;TemplatesResponse&#47;properties&#47;templates&#47;type | array |
| &#47;components&#47;schemas&#47;TemplatesResponse&#47;type | object |
| &#47;components&#47;schemas&#47;TriggeredCheckpoint&#47;properties&#47;skipped&#47;type | string |
| &#47;components&#47;schemas&#47;TriggeredCheckpoint&#47;properties&#47;trigger&#47;type | string |
| &#47;components&#47;schemas&#47;TriggeredCheckpoint&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;TriggeredCheckpoint&#47;required&#47;0 | trigger |
| &#47;components&#47;schemas&#47;TriggeredCheckpoint&#47;type | object |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;channel&#47;type | string |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;check&#47;type | boolean |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;clientBuild&#47;type | string |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;from&#47;type | string |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;line&#47;type | string |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;UpgradeRequest&#47;type | object |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;properties&#47;expectedTarget&#47;type | string |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;properties&#47;expectedWork&#47;type | object |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;properties&#47;to&#47;type | string |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;properties&#47;version&#47;type | string |
| &#47;components&#47;schemas&#47;WorkMovePlanRequest&#47;type | object |
| &#47;components&#47;schemas&#47;WorkMovePlanResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;WorkMovePlanResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;WorkMovePlanResponse&#47;properties&#47;written&#47;type | array |
| &#47;components&#47;schemas&#47;WorkMovePlanResponse&#47;type | object |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;after&#47;description | Work&#45;order record ids this work starts after&#59; omitted means no dependencies&#46; |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;after&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;after&#47;type | array |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;deliverables&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;deliverables&#47;type | array |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;exitQuestion&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;fromPossibility&#47;description | From 0&#46;9&#46;4&#58; an open possibility to adopt&#59; its draft work order supplies the fields left out&#44; and its adopting revision is stored with the work order&#46; Without it&#44; key&#44; title&#44; intent&#44; scope&#44; exitQuestion and deliverables are required&#46; |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;fromPossibility&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;inputs&#47;description | Input references as type&#58;id&#59; omitted means an empty list&#46; |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;inputs&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;inputs&#47;type | array |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;intent&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;key&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;kind&#47;default | ordinary |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;kind&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;scope&#47;items&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;scope&#47;type | array |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;properties&#47;title&#47;type | string |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;required&#47;0 | by |
| &#47;components&#47;schemas&#47;WorkNewRequest&#47;type | object |
| &#47;components&#47;schemas&#47;WorkPlaceRequest&#47;properties&#47;backlog&#47;type | string |
| &#47;components&#47;schemas&#47;WorkPlaceRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;WorkPlaceRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;WorkPlaceRequest&#47;properties&#47;expectedSelection&#47;type | string |
| &#47;components&#47;schemas&#47;WorkPlaceRequest&#47;properties&#47;releasePlan&#47;type | string |
| &#47;components&#47;schemas&#47;WorkPlaceRequest&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;at&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;attempt&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;completed&#47;type | boolean |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;phase&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;description | A contributor claim&#44; never worker liveness or acceptance&#46; Integer percentages are always estimates&#46; |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;done&#47;maximum | 9007199254740991 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;done&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;done&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;description | Labelled best&#45;effort estimate&#46; |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;maximum | 100 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;total&#47;maximum | 9007199254740991 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;total&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;total&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;type&#47;enum&#47;0 | accurate |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;unit&#47;maxLength | 100 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;unit&#47;minLength | 1 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;unit&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;required&#47;1 | done |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;required&#47;2 | unit |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;0&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;description | Labelled best&#45;effort estimate&#46; |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;maximum | 100 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;type&#47;enum&#47;0 | best&#45;effort |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;required&#47;1 | percent |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;1&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;2&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;2&#47;properties&#47;type&#47;enum&#47;0 | not&#45;measurable |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;2&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;2&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;oneOf&#47;2&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;progress&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;record&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;statusText&#47;description | Nonblank status sentence on one line&#59; required when the effective progress request says so&#46; |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;statusText&#47;maxLength | 500 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;statusText&#47;minLength | 1 |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;properties&#47;statusText&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressClaim&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;attempt&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;completed&#47;type | boolean |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;note&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;phase&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;description | A contributor claim&#44; never worker liveness or acceptance&#46; Integer percentages are always estimates&#46; |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;done&#47;maximum | 9007199254740991 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;done&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;done&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;description | Labelled best&#45;effort estimate&#46; |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;maximum | 100 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;estimatePercent&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;total&#47;maximum | 9007199254740991 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;total&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;total&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;type&#47;enum&#47;0 | accurate |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;unit&#47;maxLength | 100 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;unit&#47;minLength | 1 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;properties&#47;unit&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;required&#47;1 | done |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;required&#47;2 | unit |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;0&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;description | Labelled best&#45;effort estimate&#46; |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;maximum | 100 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;minimum | 0 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;percent&#47;type | integer |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;type&#47;enum&#47;0 | best&#45;effort |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;required&#47;1 | percent |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;1&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;2&#47;additionalProperties | false |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;2&#47;properties&#47;type&#47;enum&#47;0 | not&#45;measurable |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;2&#47;properties&#47;type&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;2&#47;required&#47;0 | type |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;oneOf&#47;2&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;progress&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;statusText&#47;description | Nonblank status sentence on one line&#59; required when the effective progress request says so&#46; |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;statusText&#47;maxLength | 500 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;statusText&#47;minLength | 1 |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;properties&#47;statusText&#47;type | string |
| &#47;components&#47;schemas&#47;WorkProgressRequest&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressResponse&#47;properties&#47;claim&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkProgressClaim |
| &#47;components&#47;schemas&#47;WorkProgressResponse&#47;properties&#47;ok&#47;type | boolean |
| &#47;components&#47;schemas&#47;WorkProgressResponse&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressResponse&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;WorkProgressResponse&#47;type | object |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;properties&#47;checkpoint&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TriggeredCheckpoint |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;properties&#47;notices&#47;type | array |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;properties&#47;problem&#47;type | object |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;properties&#47;revocationReach&#47;items&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RevocationObserver |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;properties&#47;revocationReach&#47;type | array |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;properties&#47;written&#47;type | object |
| &#47;components&#47;schemas&#47;WriteOutcome&#47;type | object |
| &#47;components&#47;schemas&#47;WritingExceptionRemoveRequest&#47;properties&#47;basis&#47;type | object |
| &#47;components&#47;schemas&#47;WritingExceptionRemoveRequest&#47;properties&#47;by&#47;type | string |
| &#47;components&#47;schemas&#47;WritingExceptionRemoveRequest&#47;properties&#47;expected&#47;type | string |
| &#47;components&#47;schemas&#47;WritingExceptionRemoveRequest&#47;properties&#47;reason&#47;type | string |
| &#47;components&#47;schemas&#47;WritingExceptionRemoveRequest&#47;type | object |
| &#47;components&#47;securitySchemes&#47;deviceSignature&#47;description | Required on loopback and the local network&#58; an ECDSA P&#45;256 signature by an admitted device over the request &#40;scheme vericairn&#45;request&#47;1&#41;&#44; with Vericairn&#45;Device and Vericairn&#45;Signed&#45;At&#46; |
| &#47;components&#47;securitySchemes&#47;deviceSignature&#47;in | header |
| &#47;components&#47;securitySchemes&#47;deviceSignature&#47;name | Vericairn&#45;Signature |
| &#47;components&#47;securitySchemes&#47;deviceSignature&#47;type | apiKey |
| &#47;info&#47;description | One versioned API that every client uses&#46; Authority is evaluated by the runtime behind it&#59; a client presents&#44; requests and observes&#46; Every response is what the runtime observed&#44; never what a client assumed&#46; Problems carry a stable code &#40;refused&#44; rejected&#44; not&#45;found&#44; invalid&#44; denied&#44; provider&#44; conflict&#44; reconcile&#45;required&#41;&#44; a message with the permitted next action and&#44; for rejected records&#44; the findings&#46; Transports&#58; a local socket &#40;Unix domain socket&#44; or a named pipe on Windows&#41; authenticated by operating&#45;system identity&#44; and loopback TLS pinned to the runtime certificate where every request is signed by an admitted device &#40;headers Vericairn&#45;Device&#44; Vericairn&#45;Signed&#45;At&#44; Vericairn&#45;Signature&#59; scheme vericairn&#45;request&#47;1&#41;&#46; From 0&#46;6&#46;0&#44; when the operator configures an address&#44; the local network&#58; mutual TLS&#44; where a paired device presents a certificate its device key issued&#44; has the runtime identity it pinned at pairing sign the runtime certificate&#39;s fingerprint for each connection &#40;GET &#47;v1&#47;runtime&#47;identity&#44; scheme vericairn&#45;runtime&#45;identity&#47;1&#41;&#44; and signs every request&#59; the device must be admitted now and permitted the local&#45;network profile&#44; and acts for its own principal&#46; A device pairs with a code an administrator issues &#40;POST &#47;v1&#47;pairings&#41;&#44; over POST &#47;v1&#47;pairing&#47;hello and POST &#47;v1&#47;pairing&#47;confirm &#40;scheme vericairn&#45;pairing&#47;1&#41;&#46; |
| &#47;info&#47;title | Vericairn API |
| &#47;info&#47;version | 1 |
| &#47;openapi | 3&#46;0&#46;3 |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;operationId | getAsks |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;parameters&#47;0&#47;description | The principal asked&#44; by id&#59; every principal when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;parameters&#47;0&#47;name | to |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1asks&#47;get&#47;summary | What waits on a principal &#40;to&#41;&#44; or on every principal&#58; the asks still open or notified&#44; oldest first&#44; at most three delivered to each with the recommendation first and the consequence of leaving it unanswered&#44; the rest waiting in order &#40;vericairn&#46;asks&#47;1&#41;&#46; Reading it answers nothing&#58; an ask is answered by a decision of the principal it is put to that names it&#44; never by waiting&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;operationId | getAttention |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;parameters&#47;0&#47;description | The requesting principal&#59; defaults to the device principal or local operator&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;parameters&#47;0&#47;name | principal |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionResponse |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;responses&#47;200&#47;description | Principal&#45;scoped presentation state only&#46; Acknowledgment signs no record&#44; never resolves or hides an item&#44; and requires the current notice revision&#46; A paired write is kept in the local&#45;network ledger without requiring a presence&#45;free signer&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#47;get&#47;summary | Observe the requesting principal&#39;s attention&#44; including acknowledged items&#44; with source freshness and independent presentation state&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;operationId | postAttentionAcknowledge |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionAcknowledgeRequest |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttentionAcknowledgeResponse |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;responses&#47;200&#47;description | Principal&#45;scoped presentation state only&#46; Acknowledgment signs no record&#44; never resolves or hides an item&#44; and requires the current notice revision&#46; A paired write is kept in the local&#45;network ledger without requiring a presence&#45;free signer&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1attention&#126;1acknowledge&#47;post&#47;summary | Acknowledge the exact current notice for the requesting principal&#46; Stores unsigned presentation state&#44; never a record or a resolution&#59; retained in the local&#45;network write ledger&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;operationId | postChangesMerge |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesMergeRequest |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1merge&#47;post&#47;summary | Record intent and checks&#44; refuse missing or unsuccessful checks&#44; merge pinned to the head&#44; and observe the target run&#46; A failure raises an operator ask&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;operationId | postChangesObserve |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesObserveRequest |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1observe&#47;post&#47;summary | Observe a change at its original provider and head&#44; cancel its intent&#44; or resume a stopped intent with a rendered operator approval&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;operationId | postChangesOpen |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesOpenRequest |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1open&#47;post&#47;summary | Record intent and open a pull request from an exact head with a recorded successful scanned push&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;operationId | postChangesPush |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangesPushRequest |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ChangeResponse |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;responses&#47;200&#47;description | ChangeResponse&#58; recorded intent&#44; observed effect and exact&#45;head evidence&#59; uncertainty never authorizes retry&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1changes&#126;1push&#47;post&#47;summary | Record intent&#44; scan exactly the commits&#44; then push the pinned head with a remote lease and record its observed outcome&#46; Requires repository&#45;write authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1check&#47;get&#47;operationId | getCheck |
| &#47;paths&#47;&#126;1v1&#126;1check&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1check&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1check&#47;get&#47;summary | Validate and run the repository checks&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;operationId | getCommunication |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;0&#47;name | recipient |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;1&#47;name | assignment |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;2&#47;name | progress |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;3&#47;name | status |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;4&#47;name | decision |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;5&#47;name | result |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;6&#47;name | handoff |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;get&#47;summary | The effective recipient profile with every contributing revision&#44; conflicts and freshness&#46; Query values override this view only&#46; No record is authored&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;operationId | postCommunication |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CommunicationSetRequest |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#47;post&#47;summary | Replace or reset one scoped communication profile with its expected prior hash&#46; Only its owner or an explicit delegate may change it&#59; stale edits return conflict&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;operationId | postCommunicationDelegations |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CommunicationDelegateRequest |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1communication&#126;1delegations&#47;post&#47;summary | A person grants or revokes permission to change one scope of their communication setting&#44; with the expected prior hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#47;get&#47;operationId | getCompanions |
| &#47;paths&#47;&#126;1v1&#126;1companions&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionsResponse |
| &#47;paths&#47;&#126;1v1&#126;1companions&#47;get&#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#47;get&#47;summary | Installed readable coverage&#44; exact collection snapshots and declared destinations&#59; no adoption is inferred&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;operationId | getCompanionsCompare |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;0&#47;description | item or nested list at a revision&#59; current or all&#45;revisions at a snapshot&#46; Comparison selects a declaration or destination&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;0&#47;name | selection |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;1&#47;description | Exact retained source commit for a declared repository item&#59; no clone&#45;head substitution&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;1&#47;name | commit |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;2&#47;description | Internal by default&#46; A requested audience grants no access&#59; unsupported audiences are unavailable&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;2&#47;name | audience |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionComparison |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1compare&#47;get&#47;summary | Fresh byte and membership comparison without repair&#44; generated pins or authored clearance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;operationId | getCompanionsRender |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;0&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;0&#47;name | generator |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;1&#47;description | item or nested list at a revision&#59; current or all&#45;revisions at a snapshot&#46; Comparison selects a declaration or destination&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;1&#47;name | selection |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;1&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;2&#47;description | Exact immutable record revision&#59; never follows a successor&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;2&#47;name | revision |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;3&#47;description | Exact record or manifest snapshot returned by coverage&#46; Refresh and select again if unavailable&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;3&#47;name | snapshot |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;name | page |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;schema&#47;default | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;4&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;5&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;5&#47;name | field |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;6&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;6&#47;name | index |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;7&#47;description | Internal by default&#46; A requested audience grants no access&#59; unsupported audiences are unavailable&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;7&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;7&#47;name | audience |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;7&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;7&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;name | contract |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;schema&#47;default | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;8&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;9&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;9&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;9&#47;name | declaration |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;9&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;9&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;10&#47;description | Exact retained source commit for a declared repository item&#59; no clone&#45;head substitution&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;10&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;10&#47;name | commit |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;10&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;parameters&#47;10&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionResponse |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1render&#47;get&#47;summary | Render one explicitly selected authorized item or collection&#59; currentness describes its exact basis&#44; not acceptance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;operationId | getCompanionsSources |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;0&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;0&#47;name | generator |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;1&#47;description | item or nested list at a revision&#59; current or all&#45;revisions at a snapshot&#46; Comparison selects a declaration or destination&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;1&#47;name | selection |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;1&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;2&#47;description | Exact immutable record revision&#59; never follows a successor&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;2&#47;name | revision |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;3&#47;description | Exact record or manifest snapshot returned by coverage&#46; Refresh and select again if unavailable&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;3&#47;name | snapshot |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;name | page |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;schema&#47;default | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;4&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;5&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;5&#47;name | field |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;6&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;6&#47;name | index |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;7&#47;description | Internal by default&#46; A requested audience grants no access&#59; unsupported audiences are unavailable&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;7&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;7&#47;name | audience |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;7&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;7&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;name | contract |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;schema&#47;default | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;8&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;9&#47;description | Explicit reader input&#59; inspect the installed contract through coverage&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;9&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;9&#47;name | declaration |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;9&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;9&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;10&#47;description | Exact retained source commit for a declared repository item&#59; no clone&#45;head substitution&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;10&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;10&#47;name | commit |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;10&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;parameters&#47;10&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CompanionResponse |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;responses&#47;200&#47;description | A versioned read result with explicit unavailable&#44; historical&#44; current or different basis&#46; Generation grants no authority or authored clearance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1companions&#126;1sources&#47;get&#47;summary | Read the exact permitted source basis without invoking a generator&#59; local inspectors stay local&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;operationId | postContextBrief |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;BriefContextRequest |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;BriefResponse |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;responses&#47;200&#47;description | BriefResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;responses&#47;404&#47;description | No work order has that key or id&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1brief&#47;post&#47;summary | BriefResponse&#58; the measured agent brief with up to five searches&#44; as POST &#47;v1&#47;context&#47;prepare adds them&#46; Writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;operationId | getContextOriginalPin |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;parameters&#47;0&#47;name | pin |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1original&#126;1&#123;pin&#125;&#47;get&#47;summary | ContextReadResponse&#58; self&#45;contained pinned identity and exact bytes from immutable records or a matching working&#45;tree document&#46; Rechecks access and hashes&#59; writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;operationId | postContextPrepare |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ContextRequest |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ContextResponse |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;responses&#47;200&#47;description | ContextResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1prepare&#47;post&#47;summary | ContextResponse for a work order with up to five searches&#58; the top three new candidates of each become optional sources pinned by exact hash&#44; after the explicit selection&#44; and the manifest &#40;vericairn&#46;context&#45;manifest&#47;2&#41; records every selection&#46; Grants no authority&#59; writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;operationId | getContextWorkKey |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;description | Optional context allocation in canonical payload bytes&#44; separate from a run spending cap&#46; Mandatory originals&#44; manifest and accounting must fit or the package is refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;name | maxBytes |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#47;get&#47;summary | ContextResponse&#58; compute a deterministic work context package and exact originals&#59; writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;operationId | getContextWorkKeyBrief |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;name | recipient |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;name | assignment |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;name | progress |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;name | status |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;name | decision |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;name | result |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;name | handoff |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;7&#47;description | Optional context allocation in canonical payload bytes&#44; separate from a run spending cap&#46; Mandatory originals&#44; manifest and accounting must fit or the package is refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;7&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;7&#47;name | maxBytes |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;7&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;7&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;7&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;summary | BriefResponse&#58; measured agent brief&#59; mandatory originals inline&#44; named optional sources withheld unless a context allocation is given and they fit&#46; Writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;operationId | getContextManifestSourcesSource |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;0&#47;name | manifest |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;1&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;1&#47;name | source |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;1&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1context&#126;1&#123;manifest&#125;&#126;1sources&#126;1&#123;source&#125;&#47;get&#47;summary | ContextReadResponse&#58; legacy manifest handles return original&#45;unavailable after access checking&#59; prepare again for a self&#45;contained pin&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#47;get&#47;operationId | getDecisions |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#47;get&#47;summary | Current decisions&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;operationId | getDecisionsBasis |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;parameters&#47;0&#47;description | A full local commit of the estate repository to compare with&#59; the head observed now when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;parameters&#47;0&#47;name | base |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionBasisResponse |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;responses&#47;200&#47;description | DecisionBasisResponse&#58; the base&#44; the head and every design document changed since the base with its content hash&#44; or an unavailable problem&#46; Reading writes nothing&#59; a device&#45;signed answer must state the basis the runtime observes when it is prepared and written&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1basis&#47;get&#47;summary | The estate&#39;s current basis for an answer&#58; the repository&#39;s head commit and the design documents changed since a base commit&#44; or since the head&#46; Reads the repository only&#59; writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;operationId | postDecisionsNew |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionNewRequest |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionNewResponse |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;responses&#47;200&#47;description | DecisionNewResponse&#58; decision and pin receipts&#44; or a refusal&#46; A problem with receipts requires reconciliation before retrying&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;responses&#47;400&#47;description | The request cannot bind to DecisionNewRequest&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;responses&#47;422&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DecisionNewResponse |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;responses&#47;422&#47;description | DecisionNewResponse&#58; decision and pin receipts&#44; or a refusal&#46; A problem with receipts requires reconciliation before retrying&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1new&#47;post&#47;summary | Record an operator answer with its words&#44; answer time and exact changed design document pins&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;operationId | getDecisionsId |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1decisions&#126;1&#123;id&#125;&#47;get&#47;summary | One decision by the id of any of its revisions&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;get&#47;operationId | getDevices |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;get&#47;summary | Devices known to the estate and whether this machine holds their keys&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;operationId | postDevices |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceCreateRequest |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#47;post&#47;summary | Create a device on the runtime&#39;s machine&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;operationId | postDevicesAdmit |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AdmitRequest |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1admit&#47;post&#47;summary | Admit a device&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;operationId | postDevicesRecovery |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRecoveryRequest |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1recovery&#47;post&#47;summary | Make the operator&#39;s recovery device&#58; its key is written once&#44; encrypted&#44; for offline keeping&#44; and an admitted device of the operator admits it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;operationId | postDevicesRename |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRenameRequest |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rename&#47;post&#47;summary | Rename a device&#44; keeping its identity&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;operationId | postDevicesRevoke |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RevokeRequest |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1revoke&#47;post&#47;summary | Revoke a device&#39;s admission from now on&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;operationId | postDevicesRotate |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRotateRequest |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1rotate&#47;post&#47;summary | Give a device a new key&#44; keeping its identity&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;operationId | getDevicesIdRevocation&#45;reach |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DeviceRevocationReachReport |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;responses&#47;200&#47;description | The serving runtime&#39;s observations of exact revocation revisions for this device&#46; An empty list means this copy holds no revocation records for it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;responses&#47;401&#47;description | A device&#45;signed request must be signed by an admitted device acting for an operator or a principal with the administer scope &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;responses&#47;404&#47;description | This copy has no device with that identity or revision id&#46; |
| &#47;paths&#47;&#126;1v1&#126;1devices&#126;1&#123;id&#125;&#126;1revocation&#45;reach&#47;get&#47;summary | Read the serving runtime&#39;s revocation observations for a device&#46; On signed profiles this is an administrator&#39;s read&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#47;get&#47;operationId | getDocuments |
| &#47;paths&#47;&#126;1v1&#126;1documents&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#47;get&#47;summary | The declared living documents with their derived state&#58; current&#44; due with every trigger newer than the latest clearance&#44; or unavailable with the contributions no installed pack provides&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;operationId | postDocumentsAdopt |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentAdoptRequest |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentAdoptResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1adopt&#47;post&#47;summary | Preview or attach an exact template to existing authored bytes&#46; Expected content and declaration hashes guard adoption&#59; existing checks&#44; history and migration review requirements remain in force&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;operationId | postDocumentsNew |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentNewRequest |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentNewResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1new&#47;post&#47;summary | Create a document and its living declaration from an exact template version&#46; Records all effective choices and explicit overrides&#59; existing files are never overwritten&#46; A receipt with a problem requires reconciliation before retrying&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;operationId | getDocumentsPassVersion |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;0&#47;name | version |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;1&#47;description | Product id or slug&#59; required when the version is ambiguous&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;1&#47;name | product |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;responses&#47;200&#47;description | Typed response&#44; including refusals&#46; Inspect ok and problem&#59; assignment receipts alongside a problem require reconciliation before retrying&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#47;get&#47;summary | The documents still due for this exact publication&#44; their covered paths and release changes&#44; assignments and proposed front&#45;document patches&#46; Reads records and local registered clones&#59; writes&#44; fetches and commits nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;operationId | postDocumentsPassVersionAssignments |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;parameters&#47;0&#47;name | version |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassAssignRequest |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPassAssignResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;responses&#47;200&#47;description | Typed response&#44; including refusals&#46; Inspect ok and problem&#59; assignment receipts alongside a problem require reconciliation before retrying&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pass&#126;1&#123;version&#125;&#126;1assignments&#47;post&#47;summary | Assign the exact displayed selection to a reviewer through an ordinary work order and assignment&#44; validated together&#46; Rechecks current publication and due declarations&#59; clears no document and applies no patch&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;operationId | postDocumentsPin |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPinRequest |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPinResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;responses&#47;200&#47;description | DocumentPinResponse&#58; the stored record receipt and revision&#46; A problem with a receipt requires reconciliation before retrying&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;responses&#47;400&#47;description | The request cannot bind to DocumentPinRequest&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;responses&#47;422&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentPinResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;responses&#47;422&#47;description | DocumentPinResponse&#58; no record or revision&#44; with the refusal and findings&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1pin&#47;post&#47;summary | Pin exact estate document bytes as the next revision&#44; superseding the current pin&#46; Unchanged bytes&#44; generated documents&#44; stale expected record ids and forked current pins refuse without writing&#46; Does not edit the document&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;operationId | postDocumentsIdReviews |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentReviewRequest |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1reviews&#47;post&#47;summary | Review a living document by its declaration&#58; the runtime reads the content&#44; records the covered paths&#39; identity and the triggers the review answers&#44; runs the declared checks&#44; and refuses a clearance a failed check or the declaration&#39;s clearedBy forbids&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;operationId | getDocumentsIdSections |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;1&#47;description | Exact source commit for a document in another repository&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;1&#47;name | commit |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DocumentSectionsResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#47;get&#47;summary | Each section&#39;s derived state&#44; required fidelity&#44; exact sources&#44; checks and evaluator judgments&#46; A passed check grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;operationId | getDocumentsIdSectionsSectionBrief |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;name | section |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;description | Exact source commit for a document in another repository&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;name | commit |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;description | Allocation for the complete canonical JSON brief&#46; Overflow returns an incomplete problem and retains every original without truncation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;name | maxBytes |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SectionBriefResponse |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1documents&#126;1&#123;id&#125;&#126;1sections&#126;1&#123;section&#125;&#126;1brief&#47;get&#47;summary | The complete measured section brief&#46; Optional maxBytes refuses overflow without truncating required originals&#59; commit selects the external repository revision&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;get&#47;operationId | getEstate&#45;policies |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;get&#47;summary | PolicyResponse&#58; declarations&#44; exception history and findings at recorded time&#44; with the explicit basis&#59; creates no record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;operationId | postEstate&#45;policies |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#47;post&#47;summary | PolicyDeclare&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;operationId | getEstate&#45;policiesAccess |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;parameters&#47;0&#47;description | Acting principal whose current policy action admission is inspected&#59; exact bounds are rechecked for every write&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;parameters&#47;0&#47;name | principal |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1access&#47;get&#47;summary | PolicyAccess&#58; admitted policy actions&#44; with exact target bounds rechecked at submission&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;operationId | getEstate&#45;policiesEvaluate |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;0&#47;description | Explicit canonical UTC preview time&#46; Never authorizes submission&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;0&#47;name | asOf |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;1&#47;description | Exact release record id selecting its product&#44; version and commit&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;1&#47;name | release |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1evaluate&#47;get&#47;summary | PolicyResponse evaluated from server sources&#44; with optional canonical UTC asOf and exact release record preview&#59; never authorizes submission&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;operationId | postEstate&#45;policiesHash |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyHashRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyHashResponse |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;responses&#47;200&#47;description | PolicyHashResponse&#58; the definitionHash checked by policy approval&#44; with only top&#45;level basis omitted&#46; This POST reads only its input and writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;responses&#47;400&#47;description | The request is not valid JSON or cannot bind to PolicyHashRequest&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;responses&#47;422&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyHashResponse |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;responses&#47;422&#47;description | PolicyHashResponse with an invalid problem and no definitionHash&#58; supply a prepared policy or duty body&#44; without a record envelope&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1hash&#47;post&#47;summary | PolicyHash&#58; hash a prepared policy or duty body with only basis omitted&#46; Reads only the supplied body&#44; requires no write authority and writes nothing&#59; grants no approval&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1kinds&#47;get&#47;operationId | getEstate&#45;policiesKinds |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1kinds&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1kinds&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1kinds&#47;get&#47;summary | Installed kind versions&#44; implementation hashes&#44; supported selections&#44; sources and bounds&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;operationId | postEstate&#45;policiesKeyExceptions |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#47;post&#47;summary | PolicyExcept&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;operationId | postEstate&#45;policiesKeyExceptionsIdRevoke |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;1&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;1&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;1&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1exceptions&#126;1&#123;id&#125;&#126;1revoke&#47;post&#47;summary | PolicyRevokeException&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;operationId | postEstate&#45;policiesKeyRetire |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1retire&#47;post&#47;summary | PolicyRetire&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;operationId | postEstate&#45;policiesKeyRevisions |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1revisions&#47;post&#47;summary | PolicyRevise&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;operationId | getEstate&#45;policiesKeyView |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#45;policies&#126;1&#123;key&#125;&#126;1view&#47;get&#47;summary | PolicyResponse for a key or revision id&#44; including recurring&#45;duty deadlines&#44; completion evidence and exceptions&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;operationId | postEstateExport |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ExportRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1export&#47;post&#47;summary | Write a verified export to a path on the runtime&#39;s machine&#59; no keys or authority travel with it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;operationId | postEstateFirst&#45;authority |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;FirstAuthorityRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;FirstAuthorityResponse |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;responses&#47;200&#47;description | FirstAuthorityResponse&#58; how the estate reads its first authority and every self&#45;admission that could be it with its evidence&#59; with a device or an admission&#44; the manifest change and its plan hash&#44; written unless check was asked&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1first&#45;authority&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;operationId | postEstateUpgrade |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;UpgradeRequest |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1estate&#126;1upgrade&#47;post&#47;summary | Plan or apply an upgrade to a published release&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;operationId | getEvents |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;0&#47;description | A cursor from an event&#44; a long poll or a state read&#39;s eventsCursor&#59; the journal&#39;s head when omitted&#46; A cursor that cannot be honored answers reset&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;0&#47;name | after |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;1&#47;description | A reconnecting stream&#39;s newest id&#59; it supersedes after&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;1&#47;in | header |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;1&#47;name | Last&#45;Event&#45;ID |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;2&#47;description | The principal read for&#58; on the local socket the operating&#45;system user reads for it&#44; by default the operator&#59; a device reads only for its own principal and may omit it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;2&#47;name | principal |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;description | A long poll&#39;s longest wait in seconds&#59; it answers as soon as an event is delivered&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;name | wait |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;schema&#47;default | 20 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;schema&#47;maximum | 25 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;schema&#47;minimum | 0 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;3&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;4&#47;description | For a paired network notification stream with at least one category&#44; apply Remote delivery to the signed device&#39;s principal&#46; The response confirms it with Vericairn&#45;Event&#45;Delivery&#58; remote&#46; The optional Vericairn&#45;Event&#45;Path response header reports the authenticated path&#44; local&#45;network or relay&#46; Older runtimes omit this header&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;4&#47;name | delivery |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;4&#47;schema&#47;enum&#47;0 | remote |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;description | Event kinds&#44; repeated&#44; including due reminders and presence leases&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;explode | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;name | kind |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;0 | record |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;1 | attention |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;2 | ask |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;3 | step |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;4 | request |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;5 | due |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;6 | run |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;enum&#47;7 | presence |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;items&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;maxItems | 32 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;5&#47;schema&#47;type | array |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;description | Subject types&#44; such as record types&#44; repeated&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;explode | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;name | type |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;schema&#47;items&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;schema&#47;maxItems | 32 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;6&#47;schema&#47;type | array |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;description | Record ids&#44; repeated&#59; a goal matches its work orders&#44; steps and runs&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;explode | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;name | subject |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;schema&#47;items&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;schema&#47;maxItems | 32 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;7&#47;schema&#47;type | array |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;description | Principals concerned&#44; repeated&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;explode | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;name | to |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;schema&#47;items&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;schema&#47;maxItems | 32 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;8&#47;schema&#47;type | array |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;description | Attention categories&#44; repeated&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;explode | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;name | category |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;0 | decision&#45;needed |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;1 | blocked |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;2 | uncertain&#45;effect |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;3 | failed&#45;check |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;4 | incident |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;enum&#47;5 | information |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;items&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;maxItems | 32 |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;parameters&#47;9&#47;schema&#47;type | array |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventsResponse |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;200&#47;content&#47;text&#126;1event&#45;stream&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;200&#47;description | With Accept&#58; text&#47;event&#45;stream&#44; server&#45;sent events&#58; each message&#39;s id is the cursor after it&#44; its event the kind and its data the vericairn&#46;event&#47;1 envelope&#59; the opening message&#39;s id is where the stream starts&#44; an id&#45;only keep&#45;alive comes every 15 seconds on a fixed schedule&#44; and an event named reset &#40;data &#123;reset&#44; cursor&#125;&#41; means re&#45;read state and continue from its id&#46; A device&#45;signed stream ends after 60 minutes&#59; reconnect with Last&#45;Event&#45;ID and a fresh signature&#46; Otherwise a long poll&#58; EventsResponse after up to wait seconds&#46; Envelopes carry identities&#44; hashes&#44; kinds&#44; states and categories&#44; never content&#59; an event is a hint and never authority&#46; Events the reader may not read are dropped&#44; and no count&#44; cursor&#44; error or timing distinguishes them from none&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;400&#47;description | An unknown kind or category&#44; a malformed filter value&#44; more than 32 values in one filter&#44; a repeated single parameter or a wait outside 0 to 25 &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming another principal&#44; or a principal not known here &#40;Problem with code denied&#41;&#46; A device that loses admission&#44; its key or its profile mid&#45;stream has the stream closed before the next event&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;429&#47;description | The device already holds four streams and long polls&#44; or the runtime its limit &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;responses&#47;503&#47;description | The runtime keeps no event journal &#40;Problem with code unavailable&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#47;get&#47;summary | Follow the estate&#39;s events after a cursor&#44; as server&#45;sent events or a long poll&#44; narrowed by kind&#44; record type&#44; subject&#44; recipient and category&#46; Delivery is at least once within retention&#59; each event passes the audience check at delivery&#46; Writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;operationId | postEventsSelect |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventSelectRequest |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventSelectResponse |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;200&#47;description | EventSelectResponse&#58; the events after the cursor the reader may read&#44; each with the indices of the selections it passes&#44; and the cursor to continue from&#59; with reset&#44; re&#45;read state first&#46; A selection only narrows&#58; an event the audience check withholds passes none&#44; and no count&#44; cursor&#44; error or timing tells it from none&#46; On the local socket a read waiting for its turn&#44; or yielding its turn to another&#44; answers with no event from where it stood&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;400&#47;description | A malformed filter or selection&#44; more than 32 selections or a wait outside 0 to 25 &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming another principal&#44; or a principal not known here &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;429&#47;description | A device already holds four streams and long polls&#44; or the runtime its limit &#40;Problem&#41;&#46; The local socket&#39;s reads wait their turn instead&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;501&#47;description | The runtime keeps no event journal &#40;Problem with code no&#45;journal&#41;&#58; a follower follows nothing here&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;responses&#47;503&#47;description | The journal cannot be read now&#44; or the runtime is stopping &#40;Problem with code unavailable&#41;&#58; read again later&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1select&#47;post&#47;summary | From 0&#46;9&#46;2&#58; a long poll of the events after a cursor&#44; as GET &#47;v1&#47;events answers one&#44; that also says for each event which of up to 32 selections it passes&#44; so one read serves a follower with many interests&#44; such as an MCP session&#39;s subscriptions&#46; A device&#39;s read holds one of its own slots&#59; on the local socket a read that waits holds one of the MCP servers&#39; own four&#44; taken in turns&#46; Never streams&#59; writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;operationId | getEventsKey |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;description | An event&#39;s key&#44; sha256&#58;&lt;64 hex digits&gt;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;1&#47;description | The principal read for&#58; on the local socket the operating&#45;system user reads for it&#44; by default the operator&#59; a device reads only for its own principal and may omit it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;1&#47;name | principal |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;2&#47;description | An opaque Remote notification occurrence to recheck from the paired device&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;2&#47;name | occurrence |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EventEnvelope |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;responses&#47;200&#47;description | EventEnvelope&#58; the newest readable event with that key&#44; or the exact Remote notification occurrence when it is still current and readable&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;responses&#47;400&#47;description | An occurrence check without a paired network device&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;responses&#47;404&#47;description | No matching readable event is kept&#46; A superseded occurrence also returns 404&#46; |
| &#47;paths&#47;&#126;1v1&#126;1events&#126;1&#123;key&#125;&#47;get&#47;summary | Read an event by key or recheck a paired device&#39;s Remote notification occurrence&#46; Writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;get&#47;operationId | getGoals |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;get&#47;summary | The estate&#39;s current goals&#58; each one&#39;s current revision&#44; title&#44; status and sponsor&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;operationId | postGoals |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalProposeRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#47;post&#47;summary | Propose a goal&#44; or a revision of one &#40;supersedes&#41;&#44; from the goal record&#39;s body&#59; a proposal authorizes and funds nothing&#44; and a revision starts again from its sponsor&#39;s activation&#46; Anyone may propose a new goal&#59; a revision is recorded only by the sponsor of the revision it supersedes when the sponsor is a person&#44; and by an operator when an agent sponsors it&#46; The body&#39;s limits&#46;deadline is validated and recorded but not yet enforced&#59; goal next and goal step hold a run of a flow at limits&#46;consecutiveFailures&#44; which is otherwise validated and recorded but not enforced&#44; and a direct worker start is not held by it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;operationId | postGoalsCheck |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalProposeCheckRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalProposeCheckResponse |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;responses&#47;200&#47;description | The draft proposal&#39;s exposure and its step previews&#44; or a problem&#46; Signs&#44; records and dispatches nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1check&#47;post&#47;summary | Preview the draft goal inputs and reachable step routes&#44; assignment briefs&#44; exposure facts&#44; hand&#45;offs&#44; labels and verdicts&#46; Signs&#44; records and dispatches nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;operationId | getGoalsId |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#47;get&#47;summary | A goal by the id of any of its revisions&#58; its objective&#44; sponsor&#44; status and granted budget&#44; each condition&#39;s verdict &#40;met&#44; not&#45;met or unknown&#41; with the records it read beside its current evaluation&#39;s verdict&#44; its steps&#44; and what stands between it and its acceptance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;operationId | postGoalsIdAccept |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalAcceptRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1accept&#47;post&#47;summary | Accept a goal at its current revision&#58; by its sponsor when the sponsor is a person&#44; or the principal the sponsor delegated an ordinary goal&#39;s acceptance to&#44; and by an operator&#44; only an operator&#44; when an agent sponsors it&#59; never by its evaluator or a step&#39;s author&#44; and only once its current evaluation finds every condition met and every record predicate holds&#46; From 0&#46;9&#46;4 a reason&#44; or reasons for single steps&#44; also close the goal&#39;s run with its unsettled steps&#44; as close does&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;operationId | postGoalsIdActivate |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1activate&#47;post&#47;summary | Activate a proposed goal&#44; which grants its budget&#58; by its sponsor&#44; a person who holds the operator role or a grant of the spending scope&#44; or by an operator when an agent sponsors it&#59; an agent never activates a goal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;operationId | postGoalsIdClose |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalCloseRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1close&#47;post&#47;summary | From 0&#46;9&#46;4&#58; close a goal&#39;s run that will not complete&#44; recording each step it has not settled&#44; neither done nor off&#44; with its reason in a goal&#45;status of closed&#59; none of them counts as done&#46; By who decides for the goal&#44; a person&#59; an agent&#39;s close is refused&#46; Neither accepts nor stops the goal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;operationId | postGoalsIdDecide |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalDecideRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1decide&#47;post&#47;summary | From 0&#46;9&#46;4&#58; record the decision of a run&#39;s decision step&#58; the principal holding the step&#39;s assignment&#44; the person or the agent its role reached&#44; records the path or paths its transition takes&#44; the reasons and the evidence by hash&#44; as the result of that assignment&#44; signed by its own device&#46; Choosing a path performs nothing reserved&#59; it only makes the steps the path leads to eligible&#44; which goal step takes&#46; A decision the flow requires of a person&#44; or one never delegated&#44; is refused for an agent&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;operationId | getGoalsIdDue |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;parameters&#47;0&#47;description | The explicit UTC time the standing agent&#39;s triggers are evaluated at&#59; the runtime&#39;s clock when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;parameters&#47;0&#47;name | asOf |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1due&#47;get&#47;summary | From 0&#46;9&#46;4&#58; a standing agent&#39;s occurrences as of an explicit UTC time&#44; asOf or the runtime&#39;s clock &#40;vericairn&#46;due&#47;1&#41;&#58; its state&#44; its triggers and when each is next due&#44; its period&#39;s caps and spend&#44; its concurrency and failure pause&#44; and each occurrence with its key and state &#40;due&#44; deferred with its reason&#44; running&#44; assigned&#44; settled&#44; disposed or held&#41;&#46; Read&#45;only&#59; the same on every machine for the same records and time&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;operationId | postGoalsIdEvaluate |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalEvaluateRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1evaluate&#47;post&#47;summary | Record a goal&#39;s evaluation&#44; condition by condition&#58; the runtime&#39;s verdict for each record predicate and the evaluator&#39;s for each evidence statement&#44; with the records each read&#44; by a principal other than any step&#39;s author&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;operationId | getGoalsIdNext |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;0&#47;description | One step key or run id whose complete exposure facts are paged&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;0&#47;name | exposureStep |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;1&#47;description | Zero&#45;based fact offset in that step or run&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;1&#47;name | exposureOffset |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;1&#47;schema&#47;minimum | 0 |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;parameters&#47;1&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1next&#47;get&#47;summary | A goal&#39;s steps routed from the runtime&#39;s machine &#40;vericairn&#46;next&#47;1&#41;&#58; each step&#39;s state&#44; what holds each planned one&#44; and for each eligible one the principal its role&#39;s roster reaches &#40;an agent where a launcher for its harness&#44; its admitted key and the goal&#39;s budget allow&#44; a person where needed&#44; a reserved action only to one who holds it&#41; or why none is available&#44; with whether the budget allows it and the custody guard for an agent&#59; the goal&#39;s ledger and asks&#46; Read&#45;only&#59; it never falls back to a principal the roster does not name&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;operationId | postGoalsIdPause |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1pause&#47;post&#47;summary | Pause an active goal&#59; its sponsor&#39;s&#44; or an operator&#39;s for a goal an agent sponsors&#46; Prevents new runs but does not stop runs already in flight&#59; request each run&#39;s stop separately&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;operationId | postGoalsIdResume |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1resume&#47;post&#47;summary | Resume a paused&#44; budget&#45;limited or blocked goal&#44; which grants its budget again&#59; by whoever may activate it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;operationId | postGoalsIdStep |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalStepRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;responses&#47;200&#47;description | GoalStepResponse&#58; what was recorded and started&#59; a problem inside when nothing was dispatched&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#47;post&#47;summary | Take an active goal&#39;s next step&#44; one at a time&#44; as an operator&#44; the goal&#39;s sponsor when a person&#44; or a principal holding local&#45;engineering&#58; its first eligible step whose route acts&#44; routed from the runtime&#39;s machine&#46; An agent&#39;s step goes on with the assignment that holds it&#44; or is assigned to the agent together with its run&#39;s intent after the worker&#39;s whole preflight&#44; and its run starts through the worker&#59; every refusal before the intent&#44; custody&#44; the budget&#44; the repository&#44; the launcher or the workspace&#44; records nothing&#44; the assignment included&#46; A person&#39;s step is assigned to the person and asked of them&#44; the recommendation first&#44; the two recorded together&#59; a step no principal is available for is asked of the sponsor&#44; never given to a contributor the roster does not name&#46; It activates&#44; funds&#44; accepts and answers nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;operationId | postGoalsIdStepCheck |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalStepRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalStepResponse |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;responses&#47;200&#47;description | The current route and permitted changes for the flow run&#39;s next step&#44; or a problem&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1step&#126;1check&#47;post&#47;summary | Preview the next step of an active flow run and its assignment&#39;s permitted paths&#46; Reads the same route as goal step&#46; Signs&#44; records and dispatches nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;operationId | postGoalsIdStop |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;GoalActionRequest |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1goals&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;summary | Stop a goal&#58; its sponsor&#44; or an operator for a goal an agent sponsors&#44; ends it as abandoned and prevents new runs&#46; Runs already in flight are not stopped&#59; request each run&#39;s stop separately&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;operationId | getHandoff |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;parameters&#47;0&#47;description | Optional context allocation in canonical payload bytes&#44; separate from a run spending cap&#46; Mandatory originals&#44; manifest and accounting must fit or the package is refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;parameters&#47;0&#47;name | maxBytes |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;parameters&#47;0&#47;schema&#47;minimum | 1 |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;parameters&#47;0&#47;schema&#47;type | integer |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#47;get&#47;summary | HandoffResponse&#58; a complete deterministic hand&#45;over and measured package&#44; or a problem naming every missing or invalid source&#46; Read&#45;only&#59; all records retained&#59; no synthesis or authority&#46; Optional maxBytes refuses overflow&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;operationId | getHandoffDesktop |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;parameters&#47;0&#47;description | The acting person&#59; a paired device can read only its own handoffs&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;parameters&#47;0&#47;name | principal |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffsResponse |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;responses&#47;200&#47;description | DesktopHandoffsResponse&#58; desktop handoffs prepared for this person&#44; with observations of opening and current revision&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;get&#47;summary | DesktopHandoffsResponse&#58; desktop handoffs prepared for this person&#44; with observations of opening and current revision&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;operationId | postHandoffDesktop |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffRequest |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffResponse |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;responses&#47;200&#47;description | DesktopHandoffResponse&#58; retain exact context idempotently for Workbench without granting authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#47;post&#47;summary | DesktopHandoffResponse&#58; retain exact context idempotently for Workbench without granting authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;operationId | postHandoffDesktopOpen |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffOpenRequest |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffResponse |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;responses&#47;200&#47;description | DesktopHandoffResponse&#58; observe a Workbench opening&#44; independently of the underlying task&#39;s outcome&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1open&#47;post&#47;summary | DesktopHandoffResponse&#58; observe a Workbench opening&#44; independently of the underlying task&#39;s outcome&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;operationId | postHandoffDesktopRemove |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffRemoveRequest |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;DesktopHandoffRemoveResponse |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;responses&#47;200&#47;description | DesktopHandoffRemoveResponse&#58; remove the retained handoff and its opening from Workbench&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1handoff&#126;1desktop&#126;1remove&#47;post&#47;summary | DesktopHandoffRemoveResponse&#58; remove the retained handoff and its opening from Workbench&#46; |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;operationId | postHarness&#45;qualifications |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HarnessQualifyRequest |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1harness&#45;qualifications&#47;post&#47;summary | Machine&#45;local only&#58; an authorized human qualifies one exact installed native harness version from six local probe digests&#46; From 0&#46;9&#46;5&#44; the runtime can launch the harness with a synthetic confinement challenge&#46; The confinement probe is diagnostic in 0&#46;9&#46;5&#46; requireConfinement refuses for both shipped launchers while RUN&#45;10 takes up the confinement redesign&#46; Paired local&#45;network devices are refused before probing&#59; local socket and signed loopback retain their authority checks&#46; Raw probe output stays out of the record&#46; Remote cannot qualify a harness&#46; |
| &#47;paths&#47;&#126;1v1&#126;1health&#47;get&#47;operationId | getHealth |
| &#47;paths&#47;&#126;1v1&#126;1health&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1health&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1health&#47;get&#47;summary | The daemon&#39;s identity and what it serves&#46; |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;operationId | postHistoryCheckpoints |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HistoryCheckpointRequest |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HistoryCheckpointResponse |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;responses&#47;200&#47;description | HistoryCheckpointResponse&#58; what the checkpoint witnesses and&#44; for adoption&#44; anchors&#44; with the checkpoint written unless check was asked&#44; which signs and writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;responses&#47;409&#47;description | Not carried out &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1history&#126;1checkpoints&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1launchers&#47;get&#47;operationId | getLaunchers |
| &#47;paths&#47;&#126;1v1&#126;1launchers&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1launchers&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1launchers&#47;get&#47;summary | The coding&#45;agent launchers available to the runtime on its machine&#44; providers of vericairn&#46;launcher&#46;agent&#47;1&#44; with their settings and limitations&#59; a generic launcher is labeled as not complete agent support&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;get&#47;operationId | getObjects |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;get&#47;summary | Objects held&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;operationId | postObjects |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;requestBody&#47;content&#47;application&#126;1octet&#45;stream&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObjectBytes |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;responses&#47;413&#47;description | Above the object size limit &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#47;post&#47;summary | Store bytes as an object named by their hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1verify&#47;get&#47;operationId | getObjectsVerify |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1verify&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1verify&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1verify&#47;get&#47;summary | Verify every object against its name&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;operationId | getObjectsHash |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;name | hash |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1objects&#126;1&#123;hash&#125;&#47;get&#47;summary | An object&#39;s verified bytes&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#47;get&#47;operationId | getObservers |
| &#47;paths&#47;&#126;1v1&#126;1observers&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;paths&#47;&#126;1v1&#126;1observers&#47;get&#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#47;get&#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; the automated observers declared on the runtime&#39;s machine for this estate&#44; each with its kind&#44; interval&#44; grace&#44; latest report and state as of the runtime&#39;s clock&#46; Silence past the interval plus the grace&#44; a failed report and a report that it could not observe are each attention for the operator&#46; Reading changes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;operationId | postObserversDeclare |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserverDeclareRequest |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1declare&#47;post&#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; the operator declares an automated observer on the runtime&#39;s machine&#44; or declares it again&#44; with its kind&#44; the interval it reports at and the grace its silence is allowed&#46; Kept on that machine&#59; nothing is recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;operationId | postObserversReport |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserverReportRequest |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1report&#47;post&#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; one report of a declared observer&#58; passed&#44; failed&#44; or not&#45;observing with its reason &#40;quota&#45;exhausted&#44; schedule&#45;disabled or unavailable&#41;&#44; which is attention&#44; never a pass&#46; Kept on the runtime&#39;s machine&#59; nothing is recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;operationId | postObserversWithdraw |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserverWithdrawRequest |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ObserversResponse |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;responses&#47;200&#47;description | ObserversResponse&#58; from 0&#46;9&#46;4&#44; the automated observers declared on the runtime&#39;s machine&#44; each with its interval&#44; grace&#44; latest report and state &#40;awaiting&#44; observing&#44; failed&#44; not&#45;observing or silent&#41; as of the runtime&#39;s clock&#59; a refusal is ok false with its problem&#46; Never records&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1observers&#126;1withdraw&#47;post&#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;20&#41;&#58; the operator withdraws a declared observer with a reason&#44; so that its silence stops being attention&#46; Nothing is recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;operationId | getOperatorAct |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;parameters&#47;0&#47;description | The operator whose ready items are listed&#44; by id&#59; the root operator when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;parameters&#47;0&#47;name | by |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActListResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;responses&#47;200&#47;description | OperatorActListResponse&#58; inspect ok and problem&#46; A chosen item that changed or is no longer ready&#44; a list that changed with all&#44; a dismissal of an item that is not a request&#44; an agent or anyone but the acting operator refuses the whole act with no record&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;get&#47;summary | From 0&#46;9&#46;4&#58; every operator item whose command is ready for the operator named by by&#44; or the root operator&#58; acceptances of reviewed results&#44; answers with their recommendations&#44; a goal&#39;s&#44; a release candidate&#39;s&#44; a milestone&#39;s and a milestone result&#39;s acceptance&#44; and action requests&#39; closes&#44; each with what its signature records&#44; its exact subject and basis&#44; and whether it may be dismissed&#46; Reading signs nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;operationId | postOperatorAct |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorActResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;responses&#47;200&#47;description | OperatorActResponse&#58; inspect ok and problem&#46; A chosen item that changed or is no longer ready&#44; a list that changed with all&#44; a dismissal of an item that is not a request&#44; an agent or anyone but the acting operator refuses the whole act with no record&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1act&#47;post&#47;summary | From 0&#46;9&#46;4&#58; sign the operator&#39;s chosen items in one reviewed act on their own admitted device&#58; each item chosen to sign&#44; wait or&#44; for a request&#44; dismiss with a reason&#59; the records of the signed and dismissed items are authored completely&#44; signed under one presence session whose announced list names each record where sessions apply&#44; and stored together&#59; nothing outside the choices is signed&#46; A changed item refuses the whole act&#59; all also pins the complete list&#46; Only a person holding the operator role performs it&#59; never through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;operationId | getOperatorActions |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;0&#47;name | recipient |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;1&#47;name | assignment |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;2&#47;name | progress |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;3&#47;name | status |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;4&#47;name | decision |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;5&#47;name | result |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;6&#47;name | handoff |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;responses&#47;200&#47;description | OperatorActionsResponse&#58; text in the selected communication settings&#44; complete canonical JSON &#40;vericairn&#46;operator&#45;actions&#47;1&#41;&#44; and hasErrors&#46; Items retain their sources&#44; reasons&#44; waitsOn&#44; inspection command and record&#45;authoring commands with argument arrays and required JSON bodies&#59; null body fields require operator input&#46; No signing or provider access occurs&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1actions&#47;get&#47;summary | Every open operator ask&#44; pending operator acceptance and recorded waiting reserved action&#44; with reasons&#44; dependencies&#44; exact record&#45;authoring commands and required JSON input &#40;vericairn&#46;operator&#45;actions&#47;1&#41;&#46; Text follows communication settings&#44; defaulting to the estate&#39;s root operator&#59; JSON always contains the complete queue&#46; Record errors suppress authoring commands&#46; This read neither signs nor records&#44; inspects keys or calls providers&#46; Not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;operationId | getOperatorAnswers |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;parameters&#47;0&#47;description | The principal asked&#44; by id&#59; every principal when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;parameters&#47;0&#47;name | to |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerCandidatesResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;responses&#47;200&#47;description | OperatorAnswerCandidatesResponse&#58; inspect ok and problem&#46; A changed ask or recommendation&#44; a changed membership with all&#44; an agent or anyone but the operator the asks are put to refuses the whole act with no decision&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;get&#47;summary | From 0&#46;9&#46;4&#58; every ask waiting on an operator&#44; or on the one named by to&#44; that an act may answer with its recommendation&#58; the exact ask revision&#44; its recommendation and that recommendation&#39;s SHA&#45;256 first&#44; then the question&#44; the consequence of leaving it unanswered&#44; its options and state&#46; Reading answers nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;operationId | postOperatorAnswers |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorAnswerResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;responses&#47;200&#47;description | OperatorAnswerResponse&#58; inspect ok and problem&#46; A changed ask or recommendation&#44; a changed membership with all&#44; an agent or anyone but the operator the asks are put to refuses the whole act with no decision&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1answers&#47;post&#47;summary | From 0&#46;9&#46;4&#58; answer the exact displayed asks with their recommendations in one act signed by the operator&#39;s own admitted device&#58; one decision for each ask naming the act&#44; decidedAt the act&#39;s time&#44; stored together&#46; A changed ask or recommendation refuses the whole act&#59; all also pins the complete membership of the asks waiting on the operator&#46; Only the operator the asks are put to&#44; a person&#44; performs it&#59; never through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;operationId | postOperatorAsksIdCarry |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestCarryRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1asks&#126;1&#123;id&#125;&#126;1carry&#47;post&#47;summary | Carry one exact open ask into a request&#44; preserving its wording&#44; requester and hash&#46; The original remains readable and its decision semantics are unchanged&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;get&#47;operationId | getOperatorClose |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseCandidatesResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;get&#47;responses&#47;200&#47;description | OperatorCloseCandidatesResponse&#58; inspect ok and problem&#46; A changed selection&#44; missing passing review or non&#45;operator refuses the whole batch without acceptances&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;get&#47;summary | Read every current work order whose latest result is completed&#44; has current passing reviews and has no acceptance of that exact result&#46; Includes the exit question&#44; result summary&#44; review summaries and independence&#44; and exact record hashes&#46; Reads sign and write nothing&#46; Not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;operationId | postOperatorClose |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorCloseResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;responses&#47;200&#47;description | OperatorCloseResponse&#58; inspect ok and problem&#46; A changed selection&#44; missing passing review or non&#45;operator refuses the whole batch without acceptances&#46; Storage interruptions retain written receipts and require reconciliation&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1close&#47;post&#47;summary | Close the exact displayed selections with the operator&#39;s admitted signing device&#46; Each acceptance pins its result and names every displayed passing review as its basis&#46; All also pins complete candidate membership&#46; Changed evidence&#44; missing passing reviews and non&#45;operators refuse the whole action without writes&#46; Custody checks presence per signature&#44; or from 0&#46;9&#46;4 once for an announced list of up to 16 acceptances under a presence session where the release helper and the macOS version allow it and neither the charter nor the device&#39;s owner asks per signature&#46; Not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;operationId | postOperatorRecord |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRecordRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRecordResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;responses&#47;200&#47;description | OperatorRecordResponse&#58; the signed record&#44; retained branch and head&#44; last recorded change and exact recovery step&#46; Only ok with completed means the pinned merge and target checks passed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1record&#47;post&#47;summary | Sign the operator&#39;s own record on their admitted device&#44; commit that record alone on a new estate branch&#44; and scan&#44; push&#44; open&#44; wait and merge through recorded changes operations&#46; Requires a clean repository&#45;synced estate at record format 3 and declared checks&#46; Identical input resumes the original action&#59; uncertain effects are observed before retry&#46; waitSeconds bounds each check phase from 0 to 240 &#40;default 120&#41;&#46; Synchronous only&#59; not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;operationId | getOperatorRequests |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;parameters&#47;0&#47;description | The principal asked&#44; by id&#59; every principal when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;parameters&#47;0&#47;name | to |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestsResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;responses&#47;200&#47;description | Every open request identity&#44; with up to three delivered bodies and the rest queued in order&#46; Reading writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;get&#47;summary | Every open operator request&#44; oldest first&#59; at most three complete requests delivered with the recommendation first&#44; and all remaining identities queued in order&#46; Reading writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;operationId | postOperatorRequests |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestWriteRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#47;post&#47;summary | Record an operator request or a superseding draft with exact content hashes&#44; destination and work or release subject&#46; Revisions require the expected predecessor hash&#46; Nothing is dispatched&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;operationId | postOperatorRequestsIdDismiss |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestCloseRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1dismiss&#47;post&#47;summary | Record one signed dismissal for an exact open request&#44; with a reason&#46; An agent cites the addressed operator&#39;s verbatim words&#46; Prior records are retained&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;operationId | postOperatorRequestsIdDone |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRequestCloseRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1requests&#126;1&#123;id&#125;&#126;1done&#47;post&#47;summary | Record one signed done outcome for an exact open request&#46; An agent cites the operator&#39;s verbatim words&#46; A publication retains its observed link&#46; No acceptance&#44; publication or other external effect occurs&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;get&#47;operationId | getOperatorUnfinished |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorUnfinishedResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;get&#47;responses&#47;200&#47;description | OperatorUnfinishedResponse&#58; this clone&#39;s unfinished operator action with its record&#44; branch&#44; head&#44; pull request&#44; stage&#44; recorded merge&#44; latest target&#45;run observation&#44; whether its records alone can finish it and what finishing needs&#59; null when none&#46; Reading writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;get&#47;summary | Read this clone&#39;s unfinished operator action from its local checkpoint and its records&#58; the signed record&#39;s id&#44; type and subject&#44; branch&#44; head&#44; pull request and stage&#44; the recorded merge and latest target&#45;run observation&#44; whether its records alone can finish it&#44; and what finishing it needs&#46; Reading signs&#44; observes and writes nothing&#46; Not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;operationId | postOperatorUnfinished |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorFinishRequest |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OperatorRecordResponse |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;responses&#47;200&#47;description | OperatorRecordResponse&#58; completed when the recorded merge&#39;s target checks passed&#59; otherwise the action is retained as it was&#44; with what finishing it needs&#46; Nothing is signed&#44; branched&#44; committed&#44; pushed&#44; opened or merged&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1operator&#126;1unfinished&#47;post&#47;summary | Finish this clone&#39;s unfinished operator action from its own records&#58; once its merge is recorded&#44; a passing target run at the merge commit&#44; already recorded or observed now under the merge&#39;s original identity&#44; completes it and clears the clone&#39;s unfinished mark&#46; Nothing is signed&#44; branched&#44; committed&#44; pushed&#44; opened or merged&#59; any other action is refused with what finishing it needs&#46; waitSeconds bounds the wait for pending target checks from 0 to 240 &#40;default 120&#41;&#46; Not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;operationId | getOverlaps |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;parameters&#47;0&#47;description | A repository resource&#39;s id or estate&#59; every repository when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;parameters&#47;0&#47;name | repository |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#47;get&#47;summary | From 0&#46;9&#46;4&#58; the overlap check&#39;s view &#40;vericairn&#46;overlaps&#47;1&#41;&#58; the active assignments by repository&#44; each with its effective permitted paths &#40;its interpretable patterns less its exclusions&#44; and in the estate&#39;s own repository less records&#47; and objects&#47;&#41; and why it is active&#44; and every overlap of two of them with its patterns&#44; witnesses &#40;up to 20 tracked paths at the registered clone&#39;s main line&#44; else the shortest valid path either could create&#41;&#44; resolution and the concurrent&#45;paths policies whose selection it meets&#46; Read&#45;only&#59; the clone&#39;s answers are this machine&#39;s&#44; labeled so&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;operationId | postOverlapsPreview |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;OverlapPreviewRequest |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1overlaps&#126;1preview&#47;post&#47;summary | From 0&#46;9&#46;4&#58; a draft brief&#39;s overlaps with the active assignments before it is recorded&#44; as the overlap check&#39;s view shows them&#46; Records nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;operationId | postPackagesDeprecate |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesDeprecateRequest |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesResponse |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;responses&#47;200&#47;description | PackagesResponse&#58; exact registry observations&#44; or the original account&#45;holder intent with its latest outcome and manual step&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1deprecate&#47;post&#47;summary | Record exact deprecation intent and return the account holder&#39;s nuget&#46;org step&#46; Observe the original operation afterwards to record the outcome&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;operationId | postPackagesObserve |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesObserveRequest |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesResponse |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;responses&#47;200&#47;description | PackagesResponse&#58; exact registry observations&#44; or the original account&#45;holder intent with its latest outcome and manual step&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1observe&#47;post&#47;summary | Record nuget&#46;org public API state and response digests for a product&#39;s packages or an original account&#45;holder intent&#46; An absent version is not found&#44; never unlisted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;operationId | postPackagesUnlist |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesUnlistRequest |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PackagesResponse |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;responses&#47;200&#47;description | PackagesResponse&#58; exact registry observations&#44; or the original account&#45;holder intent with its latest outcome and manual step&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1packages&#126;1unlist&#47;post&#47;summary | Record unlisting intent and return the exact nuget&#46;org step for the account holder&#46; An identical rerun keeps the original intent&#59; no registry write or API key is used&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;operationId | postPairingConfirm |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PairingConfirm |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;responses&#47;200&#47;description | PairingCompleted&#58; the device record and the admission&#44; with the runtime&#39;s MAC over the exchange&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;responses&#47;401&#47;description | No such exchange is open&#44; the code expired or was used&#44; or the confirmation does not match the code &#40;Problem with code denied&#41;&#59; nothing is recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;responses&#47;422&#47;description | The device&#39;s signature does not verify&#44; or the estate refused its records &#40;Problem&#44; with findings when rejected&#41;&#59; nothing is recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1confirm&#47;post&#47;summary | Complete a pairing&#58; the device&#39;s key&#44; descriptive identity and signature of its record&#44; with its MAC with the code&#39;s device key&#59; the runtime records the device and its admission&#44; and answers with its MAC over the whole exchange&#46; From 0&#46;9&#46;0 a confirmation may also carry the presence device the challenge offered&#44; which is recorded and admitted with it under the same code&#44; or neither is&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;operationId | postPairingHello |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PairingHello |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;responses&#47;200&#47;description | PairingChallenge&#58; the runtime&#39;s identity&#44; the certificate on this connection and the device record to sign&#44; with the runtime&#39;s MAC&#59; uses one of the code&#39;s attempts&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;responses&#47;401&#47;description | The code is unknown&#44; expired&#44; used or out of attempts&#44; or the request did not come over the local network &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;responses&#47;422&#47;description | A hello without a handle or a nonce &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairing&#126;1hello&#47;post&#47;summary | Start a pairing over the local network with a code&#39;s handle and a nonce&#58; the runtime answers with its identity&#44; the certificate on this connection&#44; the device record it will write&#44; and its MAC with the code&#39;s runtime key&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;operationId | postPairings |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PairingIssueRequest |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;responses&#47;200&#47;description | PairingIssued&#58; the code&#44; shown once&#44; with the principal&#44; the profiles&#44; the expiry&#44; the attempts&#44; the address and the runtime identity&#39;s fingerprint&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;responses&#47;409&#47;description | No local&#45;network profile is served&#44; or too many codes wait &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;responses&#47;422&#47;description | Refused&#58; an unknown principal or profile&#44; no administrator&#39;s authority&#44; or no admitted device of the administrator here to sign the admission &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1pairings&#47;post&#47;summary | Issue a pairing code under an administrator&#39;s authority &#40;the operator&#44; or a principal with the administer scope whose admitted device here signs the admission&#41; for a principal and the connectivity profiles its device will be permitted&#58; 16 characters&#44; 80 secret bits&#44; for ten minutes&#44; five attempts and one device&#46; On the runtime&#39;s own machine only&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;operationId | getPresence |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;parameters&#47;0&#47;description | One principal&#39;s sessions&#59; every principal&#39;s when omitted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;parameters&#47;0&#47;name | principal |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceResponse |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;responses&#47;200&#47;description | PresenceResponse&#58; the sessions this runtime registered&#44; live and lapsed&#44; each with the assignments it holds and the asks its lapse raised&#59; never a lease identity&#46; A local observation&#44; never a record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;get&#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; the sessions this runtime registered&#44; live and lapsed&#44; beside liveness and progress claims as a separate fact&#59; never a lease identity&#46; Reading writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;operationId | postPresence |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceRegisterRequest |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceLeaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;responses&#47;200&#47;description | PresenceLeaseResponse&#58; the lease after the operation&#44; with its expiry and heartbeat interval &#40;a third of the lease&#41;&#44; or a problem&#58; not&#45;found for a lease the requester does not hold &#40;lapsed and dropped&#44; released or never made&#41;&#44; which the transport answers by registering again&#59; refused for a person&#44; whom no connection tracks&#44; or bounds outside their limits&#59; unavailable when the runtime keeps no presence or holds its limit of sessions&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#47;post&#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; register an agent or service principal&#39;s session and return its lease &#40;90 seconds by default&#44; 30 to 900&#41; and heartbeat interval&#44; a third of the lease&#46; Its transport renews it&#44; never its model&#59; a person is never tracked by a connection&#46; A device registers only its own principal&#46; Runtime state&#44; never a record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;operationId | postPresencePrompts |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresencePromptsRequest |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresencePromptsResponse |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;responses&#47;200&#47;description | PresencePromptsResponse&#58; the presence notices after the position given&#44; oldest first&#44; and the position to continue from&#46; Each operator action that signs with a key needing its owner&#39;s presence on this machine announces every record it will sign before the first prompt&#44; names which signature of how many each prompt is and what it signs&#44; announces any it adds before their prompts&#44; and says how many it signed when it ends&#46; A position newer than the runtime&#39;s delivers every notice it keeps&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;responses&#47;400&#47;description | A wait outside 0 to 25 &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;responses&#47;401&#47;description | A device&#45;signed request&#58; presence notices are read over the runtime&#39;s local socket only &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1prompts&#47;post&#47;summary | From 0&#46;9&#46;3 &#40;FIX&#45;124&#41;&#58; read the presence notices of operator actions on this machine after a position&#44; waiting up to 25 seconds for one&#58; each action&#39;s announcement of every record it will sign&#44; &#34;Signature k of n&#34; with what each prompt signs&#44; any signatures it adds and how many it signed&#46; From 0&#46;9&#46;4 an action&#39;s presence session announces its terms before the check&#44; then its nonce&#44; each signature under it&#44; any renewal and its end&#46; Local socket only&#59; writes nothing&#46; Not exposed through MCP&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;operationId | deletePresenceLease |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;parameters&#47;0&#47;description | The lease identity registration returned&#44; which only its holder knows&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;parameters&#47;0&#47;name | lease |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceLeaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;responses&#47;200&#47;description | PresenceLeaseResponse&#58; the lease after the operation&#44; with its expiry and heartbeat interval &#40;a third of the lease&#41;&#44; or a problem&#58; not&#45;found for a lease the requester does not hold &#40;lapsed and dropped&#44; released or never made&#41;&#44; which the transport answers by registering again&#59; refused for a person&#44; whom no connection tracks&#44; or bounds outside their limits&#59; unavailable when the runtime keeps no presence or holds its limit of sessions&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#47;delete&#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; release a lease when its session ends&#44; by its holder only&#59; a release is no lapse&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;operationId | postPresenceLeaseHeartbeat |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;parameters&#47;0&#47;description | The lease identity registration returned&#44; which only its holder knows&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;parameters&#47;0&#47;name | lease |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PresenceLeaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;responses&#47;200&#47;description | PresenceLeaseResponse&#58; the lease after the operation&#44; with its expiry and heartbeat interval &#40;a third of the lease&#41;&#44; or a problem&#58; not&#45;found for a lease the requester does not hold &#40;lapsed and dropped&#44; released or never made&#41;&#44; which the transport answers by registering again&#59; refused for a person&#44; whom no connection tracks&#44; or bounds outside their limits&#59; unavailable when the runtime keeps no presence or holds its limit of sessions&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;responses&#47;401&#47;description | As every request on its profile&#59; and a device naming a principal other than its own &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1presence&#126;1&#123;lease&#125;&#126;1heartbeat&#47;post&#47;summary | From 0&#46;9&#46;4 &#40;ID&#45;11&#41;&#58; renew a lease&#44; by the principal and device that registered it only&#46; A lapsed lease the runtime still keeps is restored&#44; and the asks its lapse raised are withdrawn&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#47;get&#47;operationId | getProgress |
| &#47;paths&#47;&#126;1v1&#126;1progress&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#47;get&#47;summary | The progress report&#58; where the estate stands&#44; the work orders by state&#44; each published release and what it contained&#44; what comes next by release&#44; the next eligible work and what waits on the operator&#59; text and canonical JSON with compact current attention references&#46; Record&#45;derived sections agree for the same records&#59; repository checks&#44; latest local agent claims and worker observations are labelled separately and can differ by runtime&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;operationId | getProgressId |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RequestedProgress |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;responses&#47;200&#47;description | RequestedProgress&#58; the agent&#39;s claim and freshness beside independent worker liveness&#46; Overdue never stops a run&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1progress&#126;1&#123;id&#125;&#47;get&#47;summary | Read the current agent claim&#44; request and freshness for an attempt or run&#44; beside worker liveness&#46; Missing requested updates yield progress&#45;overdue attention and never stop a run&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;operationId | getPrompts |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;0&#47;name | person |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;1&#47;name | category |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;2&#47;name | role |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;3&#47;name | favorites |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;3&#47;schema&#47;type | boolean |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;4&#47;name | includeUnavailable |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;parameters&#47;4&#47;schema&#47;type | boolean |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptsResponse |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;responses&#47;200&#47;description | PromptsResponse&#58; offers grouped by category with source&#44; version and preference state&#59; reads write nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;get&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;operationId | postPrompts |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptSaveRequest |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;operationId | postPromptsCopy |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptCopyRequest |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1copy&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;operationId | postPromptsPreferences |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptPreferenceRequest |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1preferences&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;operationId | postPromptsUse |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptUseRequest |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PromptUseResponse |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;responses&#47;200&#47;description | PromptUseResponse&#58; exact recorded use or a refusal&#59; text is returned only with a successful recorded target&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1prompts&#126;1use&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1providers&#47;get&#47;operationId | getProviders |
| &#47;paths&#47;&#126;1v1&#126;1providers&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1providers&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1providers&#47;get&#47;summary | The provider and adapter implementations available to the runtime on its machine&#44; with their declared settings&#44; destinations and served locations&#58; release providers&#44; source adapters&#44; coding&#45;agent launchers and workspace providers&#46; |
| &#47;paths&#47;&#126;1v1&#126;1reconcile&#47;get&#47;operationId | getReconcile |
| &#47;paths&#47;&#126;1v1&#126;1reconcile&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1reconcile&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1reconcile&#47;get&#47;summary | Reconcile tasks left by diverged copies&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;operationId | getRecords |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;parameters&#47;0&#47;description | A record type&#44; for example work&#45;order&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;parameters&#47;0&#47;name | type |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;get&#47;summary | The current records of one type&#44; oldest first&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;operationId | postRecords |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;NewRecordRequest |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#47;post&#47;summary | Author a record&#59; signed with the author&#39;s admitted device on the runtime&#39;s machine&#59; rejected with findings when the estate would be invalid&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;operationId | postRecordsPrepare |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;NewRecordRequest |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RecordPrepareResponse |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;responses&#47;200&#47;description | RecordPrepareResponse&#58; the plan&#44; exact unsigned record&#44; and for a cut the complete canonical rendering and its intended presence device&#46; Preparing writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1prepare&#47;post&#47;summary | Prepare a record for the requesting device or an admitted presence device of the same principal named in signingDevice&#46; The runtime fixes its id&#44; time and form&#59; writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;operationId | postRecordsSigned |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SignedRecordRequest |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1signed&#47;post&#47;summary | Write a prepared record with the requesting device&#39;s signature or that of an admitted presence device of the same principal named in device&#46; When preparation named a signingDevice&#44; the signature must be from that device&#46; A cut acknowledges its exact renderedHash&#46; The runtime rechecks required presence and the rendering before storing the record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;operationId | getRecordsId |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1records&#126;1&#123;id&#125;&#47;get&#47;summary | A record by id&#46; |
| &#47;paths&#47;&#126;1v1&#126;1recover&#126;1inspect&#47;get&#47;operationId | getRecoverInspect |
| &#47;paths&#47;&#126;1v1&#126;1recover&#126;1inspect&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1recover&#126;1inspect&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1recover&#126;1inspect&#47;get&#47;summary | What this copy holds&#44; for recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;operationId | getRelease&#45;basesHash |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;name | hash |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;responses&#47;200&#47;description | ReleaseBasisResponse&#58; complete retained evidence&#44; or null evidence with a release&#45;basis&#45;unavailable problem naming every failed reference&#46; Historical evidence grants no submission authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;responses&#47;404&#47;description | No supported retained release basis has this hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1release&#45;bases&#126;1&#123;hash&#125;&#47;get&#47;summary | Read retained exact release&#45;admission inputs and findings&#59; historical evidence grants no new authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#47;get&#47;operationId | getReleases |
| &#47;paths&#47;&#126;1v1&#126;1releases&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#47;get&#47;summary | Current release records&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;operationId | postReleasesCheck |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseSubmitRequest |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;responses&#47;200&#47;description | ReleaseResponse with check details and every objection&#59; no signature&#44; record&#44; retained basis or dispatch&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1check&#47;post&#47;summary | Evaluate every submission objection and its next action at the exact commit and product hash&#46; Signs&#44; records&#44; retains and dispatches nothing&#44; and requires no presence&#46; A check grants no submission authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;operationId | postReleasesObserve |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseObserveRequest |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;responses&#47;200&#47;description | ReleaseResponse&#58; what was recorded and what the provider showed&#59; a problem inside when nothing could proceed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1observe&#47;post&#47;summary | Observe a release&#39;s run&#44; draft and publication and record what settled &#40;the operation revision&#44; the candidate&#44; the observed publication&#41;&#59; or cancel an intent that had no effect&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;operationId | postReleasesSubmit |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseSubmitRequest |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;responses&#47;200&#47;description | ReleaseResponse&#58; what was recorded and what the provider showed&#59; a problem inside when nothing could proceed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1submit&#47;post&#47;summary | Submit a release as intent before effect&#58; the operation record is written&#44; then the build is dispatched through the provider the request names or the product declares&#59; nothing is published&#44; and a provider with no implementation here is refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;operationId | postReleasesWithdraw |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseWithdrawRequest |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseResponse |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;responses&#47;200&#47;description | The complete result&#44; including refusal findings or receipts from an interrupted batch&#46; No records are stored on a stale preparation or validation refusal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1withdraw&#47;post&#47;summary | ReleaseWithdraw&#58; validate the exact candidate withdrawal and draft&#45;deletion intent together&#46; Deletion remains the operator&#39;s step&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;operationId | getReleasesVersionReview&#45;brief |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;0&#47;name | version |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;1&#47;name | product |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;2&#47;name | decision |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseReviewBriefResponse |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;responses&#47;200&#47;description | ReleaseReviewBriefResponse&#58; complete record&#45;derived text and hash&#44; assignment brief and Reviewer&#44; or a typed refusal&#46; POST rechecks the hash before recording an assignment&#59; neither route launches a worker&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;get&#47;summary | Prepare a full or focused review brief from exact release&#44; merge&#44; review and operator&#45;decision records&#46; Writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;operationId | postReleasesVersionReview&#45;brief |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;parameters&#47;0&#47;name | version |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseReviewAssignRequest |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ReleaseReviewBriefResponse |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;responses&#47;200&#47;description | ReleaseReviewBriefResponse&#58; complete record&#45;derived text and hash&#44; assignment brief and Reviewer&#44; or a typed refusal&#46; POST rechecks the hash before recording an assignment&#59; neither route launches a worker&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1releases&#126;1&#123;version&#125;&#126;1review&#45;brief&#47;post&#47;summary | Assign the exact prepared brief to the Reviewer after rechecking its hash&#46; Starts no worker or provider effect&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resources&#47;get&#47;operationId | getResources |
| &#47;paths&#47;&#126;1v1&#126;1resources&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResourcesResponse |
| &#47;paths&#47;&#126;1v1&#126;1resources&#47;get&#47;responses&#47;200&#47;description | ResourcesResponse&#58; estate read access is rechecked&#59; no record&#44; signing or write ledger&#46; Refusals return no content&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resources&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resources&#47;get&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;operationId | postResourcesRead |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResourceRequest |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResourceResponse |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;responses&#47;200&#47;description | ResourceResponse&#58; estate read access is rechecked&#59; no record&#44; signing or write ledger&#46; Refusals return no content&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resources&#126;1read&#47;post&#47;summary |  |
| &#47;paths&#47;&#126;1v1&#126;1resume&#47;post&#47;operationId | postResume |
| &#47;paths&#47;&#126;1v1&#126;1resume&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;HandoffPackage |
| &#47;paths&#47;&#126;1v1&#126;1resume&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1resume&#47;post&#47;responses&#47;200&#47;description | ResumeResponse&#58; every difference&#44; or an invalid&#45;handoff problem&#46; This POST is a read&#59; it authors no record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resume&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1resume&#47;post&#47;summary | Compare a retained hand&#45;over with current records&#44; including every addition and supersession&#44; missing or changed originals&#44; the full estate pin and observed state&#46; The world may have moved&#59; grants no authority and restarts nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;get&#47;operationId | getRuns |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;get&#47;summary | The agent runs&#44; each with its cap recorded before it started&#44; its observed usage once settled&#44; what it is charged &#40;its cap for every unit not reported&#44; and while in flight&#41;&#44; a stop&#39;s facts and worker&#45;observed signals with severity and attention references&#59; and the ledger of every goal with a run or active now&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;post&#47;operationId | postRuns |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunStartRequest |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;post&#47;responses&#47;200&#47;description | RunResponse&#58; what was recorded and launched&#59; a problem inside when nothing was launched&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#47;post&#47;summary | Start a coding agent&#39;s run on an assignment &#40;vericairn&#46;worker&#47;1&#41;&#58; refused while the goal is not active or its budget is spent&#44; when the worker can reach a person&#39;s unattended key or an unattended key whose owner is unknown&#44; and before anything is recorded when the launcher cannot run&#46; From 0&#46;9&#46;5&#44; a custody exception leaves the launch guard in force&#46; On admission&#44; the runtime prepares the workspace&#44; records the intent with the cap&#44; launches the harness and observes and settles the run&#46; The principal recording the run &#40;by&#41; is the operator&#44; the goal&#39;s sponsor when the sponsor is a person&#44; or a principal with the local&#45;engineering scope&#46; Nothing is accepted&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;operationId | postRunsDrill |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;StopDrillRequest |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;StopDrillResponse |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;responses&#47;200&#47;description | StopDrillResponse&#58; from 0&#46;9&#46;4&#44; what the stop drill measured of its scratch run &#40;the stop&#44; the observed containment&#44; the last write and the milliseconds from the stop to each&#41; and the stop&#45;drill verification it recorded&#59; passed is false when containment did not come within the limit&#46; A refusal is ok false with its problem and starts nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1drill&#47;post&#47;summary | From 0&#46;9&#46;4 &#40;OPS&#45;21&#41;&#58; the timed stop drill&#46; The runtime&#39;s worker starts a scratch run that ignores the stop it is sent&#44; asks it to stop as POST &#47;v1&#47;runs&#47;&#123;id&#125;&#47;stop does with the grace given&#44; and records the milliseconds from the stop to the observed containment and to the run&#39;s last write as a stop&#45;drill verification of the estate&#44; signed by the acting principal&#39;s device held on the runtime&#39;s machine&#46; Containment not within the limit &#40;60 seconds by default&#41; fails the drill&#44; which is required attention&#59; the drill then escalates the stop itself&#46; Local socket only&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1prepare&#47;post&#47;operationId | postRunsPrepare |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1prepare&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunStartRequest |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1prepare&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1prepare&#47;post&#47;responses&#47;200&#47;description | RunResponse&#58; status prepared and the workspace&#39;s location on the runtime&#39;s machine&#44; with no operation and no cap&#59; a problem inside when it was refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1prepare&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1prepare&#47;post&#47;summary | Prepare a run&#39;s workspace alone&#44; on the runtime&#39;s machine&#44; so that a person can install dependencies before the agent starts&#58; the same refusals as a run&#39;s start before anything is recorded&#44; then the workspace prepared and registered with the brief exported&#44; and nothing more&#58; no harness probe&#44; no setup command&#44; no record&#44; no dispatch&#46; A later run of the same assignment and branch takes the workspace up and refuses before its intent when something changed there outside the assignment&#39;s permitted changes or a new link appeared&#46; Refused over the local network&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;operationId | postRunsReconcile |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunReconcileRequest |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunReconcileResponse |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;responses&#47;200&#47;description | RunReconcileResponse&#58; the number of open unconfined runs and each eligible run&#39;s exit observation and process liveness&#44; or the prepared or written record for the exact batch&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1reconcile&#47;post&#47;summary | Omit settlements to preview open unconfined runs whose recorded processes the runtime observes gone&#46; Each row reports the liveness check and who wrote the exit observation&#46; Supply the complete exact list to reconcile under one verified presence check on a device unlisted by every open unconfined run&#46; A paired client supplies its presenceDevice to prepare the exact observation for device signing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;operationId | postRunsIdSettle |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunSettleRequest |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunSettleResponse |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;responses&#47;200&#47;description | RunSettleResponse&#58; the recorded settlement&#44; or a problem explaining why recovery was refused or remains unresolved&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1settle&#47;post&#47;summary | Settle an exited run from the worker&#39;s retained local observation&#44; by whoever may stop it&#46; Records observed usage and releases the branch&#46; In&#45;flight and already&#45;settled runs are refused&#59; missing&#44; unreadable or insufficient observations remain unresolved with a reason&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;operationId | postRunsIdStop |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;RunStopRequest |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;200&#47;description | RunStopResponse&#58; the stop&#39;s facts as observed&#59; a problem inside when no stop was asked&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runs&#126;1&#123;id&#125;&#126;1stop&#47;post&#47;summary | Ask a run to stop&#58; the request&#44; its transmission to the harness&#44; the harness&#39;s acknowledgment&#44; an escalation after the grace period and the observed containment are separate facts&#59; a stop that is not observed is reported as requested&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;operationId | postRuntimeCertificate |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;CertificateRotateRequest |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;responses&#47;200&#47;description | CertificateRotated&#58; the new certificate&#39;s fingerprint and expiry&#44; the replaced one&#39;s&#44; whether open connections were closed&#44; and the new identity&#39;s fingerprint when it was replaced&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;responses&#47;409&#47;description | The daemon serves no TLS profile&#44; or no identity to replace &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1certificate&#47;post&#47;summary | Replace the runtime certificate now&#58; paired devices keep working&#44; since the runtime identity signs the new one&#59; for a compromise every other open connection is closed too&#44; and identity replaces the runtime identity as well&#44; after which every device pairs again&#46; On the runtime&#39;s own machine only&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;operationId | getRuntimeIdentity |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;parameters&#47;0&#47;description | 32 random bytes&#44; base64url&#44; fresh for each connection&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;parameters&#47;0&#47;name | nonce |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;responses&#47;200&#47;description | RuntimeIdentityProof&#58; the identity key&#39;s signature over the estate&#44; the certificate on this connection and the nonce&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;responses&#47;404&#47;description | The runtime has no identity&#58; it serves no local&#45;network profile &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;responses&#47;422&#47;description | No nonce of 16 to 64 bytes &#40;Problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1identity&#47;get&#47;summary | The runtime identity&#39;s proof for a nonce&#58; its signature over the estate&#44; the certificate this connection presented and the nonce&#44; which a paired device checks before any other request&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;operationId | postRuntimeMcpAuthorize |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;McpAuthorizeRequest |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;McpApprovalIssued |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;responses&#47;200&#47;description | The one&#45;time approval&#44; returned only at issuance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;responses&#47;401&#47;description | Only the runtime&#39;s local socket or named pipe may issue approvals&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;responses&#47;409&#47;description | No public MCP listener is running&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;responses&#47;422&#47;description | The administrator&#44; token device&#44; principal&#44; scope or duration was refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1runtime&#126;1mcp&#126;1authorize&#47;post&#47;summary | Issue one administrator&#39;s approval code for an MCP token device&#46; Local socket only&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;operationId | postSearch |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchRequest |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchResponse |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;responses&#47;200&#47;description | SearchResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#47;post&#47;summary | SearchResponse&#58; keyword search of the machine&#45;local index&#44; only of the segments the reader may read&#44; with the vericairn&#46;search&#45;selection&#47;1 record of it&#46; Candidates are untrusted data&#59; writes no record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;operationId | postSearchIndex |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchIndexRequest |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchIndexResponse |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;responses&#47;200&#47;description | SearchIndexResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1index&#47;post&#47;summary | SearchIndexResponse&#58; bring the machine&#45;local index up to date with the records and pins&#44; or rebuild it&#59; the segments the caller may read&#46; Writes no record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;operationId | postSearchReplay |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchReplayRequest |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SearchReplayResponse |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;responses&#47;200&#47;description | SearchReplayResponse&#58; the complete typed result&#44; including any refusal in its problem&#46; This POST is a read&#59; it authors no record&#44; and search results are untrusted content that grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1search&#126;1replay&#47;post&#47;summary | SearchReplayResponse&#58; rerun recorded selections on exactly their basis&#44; this copy&#39;s or their commit&#39;s from local history&#44; and compare&#59; otherwise say why&#44; never approximating&#46; Writes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;operationId | postSecurity&#45;reportsPoll |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportsPollRequest |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportsResponse |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;responses&#47;200&#47;description | SecurityReportsResponse&#58; the operator&#39;s view of each declared repository&#39;s latest read and each observed advisory revision by identifier&#44; state&#44; severity and content hash&#44; never its text&#59; held says whether releases wait&#46; Any other principal receives the same refusal whatever exists&#46; |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1poll&#47;post&#47;summary | Read every repository a product&#39;s security&#45;reports declaration names now&#44; through its reader&#44; as the operator&#59; nothing is recorded or posted&#46; Keeps each advisory&#39;s identifier&#44; state&#44; severity and response hash on this machine&#44; never its text&#46; |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;operationId | postSecurity&#45;reportsTriage |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportTriageRequest |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;SecurityReportsResponse |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;responses&#47;200&#47;description | SecurityReportsResponse&#58; the operator&#39;s view of each declared repository&#39;s latest read and each observed advisory revision by identifier&#44; state&#44; severity and content hash&#44; never its text&#59; held says whether releases wait&#46; Any other principal receives the same refusal whatever exists&#46; |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1security&#45;reports&#126;1triage&#47;post&#47;summary | Record the operator&#39;s triage of one observed advisory revision&#44; named by identifier&#44; repository and content hash&#44; with its disposition and reason&#46; A changed revision needs triage again&#46; |
| &#47;paths&#47;&#126;1v1&#126;1shutdown&#47;post&#47;operationId | postShutdown |
| &#47;paths&#47;&#126;1v1&#126;1shutdown&#47;post&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1shutdown&#47;post&#47;responses&#47;202&#47;description | The daemon will stop&#46; |
| &#47;paths&#47;&#126;1v1&#126;1shutdown&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1shutdown&#47;post&#47;summary | Ask the daemon to stop&#59; closing a client never stops it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;operationId | postStandingOutputs |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;StandingOutputRequest |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1standing&#126;1outputs&#47;post&#47;summary | From 0&#46;9&#46;4&#58; record one output of a standing agent&#39;s occurrence&#44; a possibility&#44; an ask or a publication request&#44; by the contributor of the assignment that carries it&#59; the runtime names what raised it&#44; and another principal disposes of it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;operationId | getStatus |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;parameters&#47;0&#47;description | Include summaries of closed run exposure intervals&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;parameters&#47;0&#47;name | runHistory |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;parameters&#47;0&#47;schema&#47;type | boolean |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; From 0&#46;9&#46;2 the response adds eventsCursor&#44; the event journal&#39;s position as of this read sealed for the reader&#44; when the runtime keeps a journal&#58; GET &#47;v1&#47;events from it leaves no gap&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#47;get&#47;summary | Current status as human text and canonical JSON&#46; Its compact attention references are derived from records alone&#46; Run exposure intervals and stops also use this runtime&#39;s local evidence&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;operationId | postStatusObservations |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;EstateObserveRequest |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1status&#126;1observations&#47;post&#47;summary | Record a person&#39;s explicit observation of estate status&#44; with runtime&#45;supplied timestamp and hashes of the record set&#44; pin and status&#46; Agents cannot author it&#59; ordinary reads remain read&#45;only&#46; |
| &#47;paths&#47;&#126;1v1&#126;1templates&#47;get&#47;operationId | getTemplates |
| &#47;paths&#47;&#126;1v1&#126;1templates&#47;get&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TemplatesResponse |
| &#47;paths&#47;&#126;1v1&#126;1templates&#47;get&#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1templates&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1templates&#47;get&#47;summary | Available exact template contracts&#46; Installing or reading a template grants no authority&#46; |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;operationId | postTemplatesRender |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TemplateRenderRequest |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TemplateRenderResponse |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;responses&#47;200&#47;description | The complete typed result&#44; including any refusal&#44; incomplete context or stored receipt requiring reconciliation&#46; Inspect Problem before using it&#46; |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1templates&#126;1render&#47;post&#47;summary | Read&#45;only preparation or checking against a separately bound exact subject and recorded adoption&#59; complete required content at every depth&#44; without review or acceptance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1validate&#47;get&#47;operationId | getValidate |
| &#47;paths&#47;&#126;1v1&#126;1validate&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1validate&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1validate&#47;get&#47;summary | Validate every record and the manifest&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;operationId | postWorkAmend |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AmendRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1amend&#47;post&#47;summary | Request an amendment&#59; it authorizes nothing&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;operationId | postWorkAssign |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AssignRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1assign&#47;post&#47;summary | Delegate a work order to a contributor under a brief&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;operationId | postWorkAttempt |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;AttemptRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1attempt&#47;post&#47;summary | Record the start of an attempt&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;operationId | postWorkNew |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkNewRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1new&#47;post&#47;summary | Create a work order from fields&#44; with the same validation&#44; refusals and author signing as POST &#47;v1&#47;records for work&#45;order&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;operationId | postWorkProgress |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkProgressRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkProgressResponse |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;responses&#47;200&#47;description | WorkProgressResponse&#58; the latest agent claim&#44; a written record only for a completed phase&#44; or a problem when refused&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1progress&#47;post&#47;summary | Publish the contributor&#39;s latest progress claim on its own attempt&#46; Active notes replace local state&#46; A completed phase is recorded once&#44; and an identical retry returns its record&#46; For a withheld MCP completion&#44; retry through the bound run&#44; unbound stdio session or authenticated network device that wrote it&#46; Claims never establish worker liveness&#44; scope or acceptance&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;operationId | postWorkResult |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResultRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1result&#47;post&#47;summary | Submit a result with exact duty proof bindings&#59; a duty result requires the current attempt hash and an admitted signature&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;operationId | postWorkReview |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;ResultReviewRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1review&#47;post&#47;summary | Review the expected exact result revision with its evidence read&#44; signed as the acting principal&#59; no acceptance is recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1takeover&#47;post&#47;operationId | postWorkTakeover |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1takeover&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;TakeoverRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1takeover&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1takeover&#47;post&#47;responses&#47;200&#47;description | TakeoverResponse&#58; the hand&#45;over recorded and the stops asked&#59; a problem inside when nothing was recorded&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1takeover&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1takeover&#47;post&#47;summary | Hand a step an agent holds over to a person&#58; a new assignment of the step to the person&#44; carrying the agent&#39;s brief with the agent&#39;s assignment among its sources&#44; which holds the step from then on&#59; every run of the agent&#39;s assignment still in flight is asked to stop&#44; each stop&#39;s facts reported as observed&#46; Recorded by a person only&#44; the one taking the step over&#44; the sponsor of its goal or an operator&#44; never by an agent&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;operationId | getWorkKey |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#47;get&#47;summary | What an observer sees of a work order&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;operationId | getWorkKeyBrief |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;name | recipient |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;name | assignment |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;1&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;name | progress |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;2&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;name | status |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;3&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;name | decision |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;4&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;name | result |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;5&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;in | query |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;name | handoff |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;required | false |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;parameters&#47;6&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1brief&#47;get&#47;summary | The brief of a work order&#58; everything a contributor needs&#44; from the records alone&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;operationId | postWorkKeyMove&#45;plan |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkMovePlanRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkMovePlanResponse |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;responses&#47;200&#47;description | The complete result&#44; including refusal findings or receipts from an interrupted batch&#46; No records are stored on a stale preparation or validation refusal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1move&#45;plan&#47;post&#47;summary | WorkMovePlan&#58; compare the complete expected planned&#45;work membership and all hashes&#44; validate every successor&#44; then store the batch&#46; No writes on a conflict or validation refusal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;operationId | postWorkKeyPlacement |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;parameters&#47;0&#47;name | key |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WorkPlaceRequest |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1work&#126;1&#123;key&#125;&#126;1placement&#47;post&#47;summary | WorkPlace&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;get&#47;operationId | getWriting&#45;exceptions |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;get&#47;summary | WritingExceptionsResponse&#58; registry history&#44; authors&#44; reasons&#44; scopes&#44; counts and exact warning and excepted locations with the basis&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;operationId | postWriting&#45;exceptions |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;PolicyChangeRequest |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#47;post&#47;summary | WritingExceptionAdd&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;operationId | getWriting&#45;exceptionsId |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;responses&#47;200&#47;description | What the runtime observed&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;responses&#47;404&#47;description | Nothing has that id&#44; key or hash&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#47;get&#47;summary | WritingExceptionsResponse for one entry identity&#44; including removal history and current matches&#59; creates no record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;operationId | postWriting&#45;exceptionsIdRemove |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;parameters&#47;0&#47;in | path |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;parameters&#47;0&#47;name | id |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;parameters&#47;0&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;parameters&#47;0&#47;schema&#47;type | string |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;requestBody&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WritingExceptionRemoveRequest |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;requestBody&#47;required | true |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;responses&#47;200&#47;content&#47;application&#126;1json&#47;schema&#47;&#36;ref | &#35;&#47;components&#47;schemas&#47;WriteOutcome |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;responses&#47;200&#47;description | WriteOutcome with written &#40;path&#44; id&#44; hash&#41;&#58; the record was stored&#46; An interrupted companion publication also carries a reconcile&#45;required problem with its recovery action&#59; retain both and never resubmit the stored record&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;responses&#47;401&#47;description | On loopback&#58; the request is not signed by a device admitted now&#46; On the local network&#58; also when the device is not permitted that profile&#44; the connection&#39;s client certificate is not one its key issued&#44; the request names another principal&#44; or it acts on the runtime&#39;s own machine &#40;Problem with code denied&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;responses&#47;404&#47;description | The subject named does not exist &#40;WriteOutcome with a not&#45;found problem&#41;&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;responses&#47;422&#47;description | Refused or rejected &#40;WriteOutcome with written null and a problem&#59; a rejection carries findings&#41;&#46; A reconcile&#45;required problem without written holds further writes until recovery&#46; |
| &#47;paths&#47;&#126;1v1&#126;1writing&#45;exceptions&#126;1&#123;id&#125;&#126;1remove&#47;post&#47;summary | WritingExceptionRemove&#58; validate the expected hash and all source evidence&#44; then sign as the acting principal&#46; |

## Generation basis

Build commit: `531c72b7fb2ef1d87b478d4388ce59a79a43531b`.

Generator: `vericairn.software/api-reference/1`; implementation: `vericairn.software.companions/1`; source digest: `sha256:8051f72e0ab3f1c701a6815a44352bfdf7a1b99f0cda1d07f7d3241217b422b1`.

Input digest: `sha256:d83f38214b8e528765324ae06785c4c61c472693ac8f0f9beb44ebe2c681ecbd`.

| Input | SHA-256 | Bytes |
|---|---|---|
| inputs&#47;openapi&#46;json | `sha256:c3144cf86d4167f1e3b493cf1c02e1fded6329b24881a775811cc904ad27da1b` | 438529 |
