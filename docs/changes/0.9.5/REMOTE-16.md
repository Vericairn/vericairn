# REMOTE-16: Remote navigation, layout and review accessibility

## docs/operator-guide.md

### In "19. Pairing, local-network connections and revocation", update the Remote navigation and review description

> From 0.9.5 (REMOTE-16), Remote's Home shows the selected estate and a compact connection row. Expand the row to inspect the connection, refresh or switch estates. Open the labeled drawer to reach Attention, Work, Products, Nodes, Handoffs and Preferences. Notification permission, access and Communication are under Preferences. Back returns to the preceding screen and restores the originating row and scroll. When you open a work notice from Attention, Back restores that notice’s Open subject action and scroll position.
>
> Decision reviews show the question and choices, exact target, complete evidence, answer and stake, estate basis and proposed record in reading order. Editing the answer or stake clears confirmation. If a live recheck finds a changed revision before submission, the proposed record is rebuilt for that revision and the confirmation explains why it must be given again. Declining presence also clears confirmation and explains why beside it. Intervention reviews show the acting account and runtime, exact target revision, dispatch state, effect, reversibility and uncertainty. Sign and submit, Refresh review, Reconcile, Defer and Request changes each show feedback below their own action. Reconcile request does the same in the intervention review and Work. Attention acknowledgment feedback follows the exact notice revision. Screen readers announce these outcomes. If a reconciliation read fails, both screens keep the last observation alongside the read result.
>
> When a decision has an exact approval rendering, Sign and submit opens that material on its own screen. Confirm the exact approval to continue to the presence prompt. Back discards the preparation and restores the originating signing row and scroll position. Choosing a drawer destination also discards the preparation. Signing status and the outcome appear beside Sign and submit on the decision.
>
> To ask the worker to stop a run, select it under **Intervene on a run**, choose **Review stop** and inspect the **Stop run** review. The original request remains available for reconciliation and shows the runtime's recorded state. Remote uses stop wording in new and retained outcomes.
>
> Selection indicators for the drawer and offered answers meet AA contrast in both themes. Multiline fields grow with the draft and scroll with the page.
>
> The intervention run picker shows and speaks each run's label, including its last observed state. TalkBack receives the native button role for Remote actions. VoiceOver reads picker purpose and selected value and gives expanded or collapsed state in the hint. TalkBack gets the picker label, selected value and current expanded or collapsed state in its spoken description. Disabled rows and actions preserve the current selection or value when a screen reader sends an activation. Open work actions speak both the key and title of their row. Spoken action descriptions include the visible name before any extra hint.
