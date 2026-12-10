# Release notes for Vericairn 0.9.5

0.9.5 follows 0.9.4. It extends Remote and network MCP and checks what a worker can hold, read and send before dispatch.

## What the release contains

### Remote and Workbench

- Remote can review eligible goal and run interventions against the exact current subject. **Review stop** opens a review, and **Stop run** requests the intervention after approval. The displayed worker observation remains separate from the request, and an open run may still need reconciliation. A desktop handoff carries the exact selected subject, draft and reason to Workbench on the serving runtime. Permitted readable companions can also open that path when Remote cannot render the requested item. (REMOTE-04, READ-05, REMOTE-16)
- Pair on the local network. A paired connection tries the direct path and can use a configured self-run relay with a usable ticket. Remote and Workbench show the path used. The client and runtime authenticate each other within the relayed connection. (REMOTE-06, REMOTE-07)
- Remote follows private notices for the selected account while it can reach the runtime's event stream. It applies quiet hours, coalesces repeated notices and uses content-free alerts. Supervised windows can raise persistent reminders. Android asks for notification permission from the selected account's preferences. Registering and using verified Android presence requires eligible attestation. (REMOTE-05, WATCH-04, REMOTE-12, FIX-183, FIX-194)
- Remote returns to the originating row after review and exposes headings and action labels to assistive technology. (REMOTE-16, FIX-194)
- See [Remote build availability](limitations-and-platforms.md#archive-dependencies-and-remote-builds). On November 30,
  a developer-signed build on a Galaxy A16 (Android 16) exercised local-network pairing and used the phone's presence key
  to sign an answer, a result review, and gated pause and stop requests. The key can use a fingerprint or device PIN.
- On December 5, a developer build on an iPhone 15 Pro Max exercised pairing, navigation, notifications and VoiceOver
  labels. See [Remote signing limits](limitations-and-platforms.md#remote-accessibility-and-signing) for iPhone.

### Network MCP

- Signed network MCP is joined by a separate, opt-in HTTPS OAuth listener, available directly or through a configured private overlay. The administrator approves initial authorization. Read scope offers read tools, and contributor scope offers the permitted network contributor writes. Revoking the token device ends its access. The self-run gateway passes TLS through to the runtime. (MCP-04, REMOTE-10)
- Stdio and Streamable HTTP support the stateless `2026-07-28` revision alongside the session-based `2025-11-25` revision. The runtime authorizes each call. See the [MCP guide](mcp.md) for setup, limits and the client matrix. (MCP-06)
- Public OAuth accepts client metadata that supports token exchange without client authentication and allows ephemeral ports on native loopback redirects. The public listener can serve several clients and browsers sharing an address. First-time authorizations still share the [per-address OAuth request budgets](limitations-and-platforms.md#network-mcp-limits-092). When the listener can answer an overload request, it supplies `Retry-After`. (FIX-197, FIX-198)

### Runs, human review and checked changes

- `goal propose --check` previews reachable work. `goal step --check` previews dispatch and supplies its review basis. Admission checks the combination of private holds, outside reads and unattended sends, checks discoverable person-key custody, and requires a committed checkout and exact instruction-file review. Bound MCP serves the run's admitted brief and pins. An unconfined reading run remains open after exit until a person reconciles it. (CODE-85, CODE-86, CODE-88, RUN-06, RUN-07, RUN-08, DOCS-43, GOAL-15)
- A checked push, pull request opening or merge can stop for the operator. The addressed operator reviews the pinned effect, signs the exact rendered request outcome with verified presence and resumes or cancels the original operation. An uncovered incoming merge range has its own exact review route. A qualifying rendered review can also cut exposure on an individual record revision. The [holds, reads and sends guide](holds-reads-sends.md) distinguishes routes and recovery steps. (GOAL-15)
- `devices reach` lists a device's signatures and the serving runtime's observation of its revocation. The root operator can acknowledge an exact Git deletion for a record no checkpoint witnessed. Deterministic write refusals report before signing, and settled findings name their settling records. (ID-17, ID-19, FIX-151, FIX-158)

### Install, upgrade and recover

- The self-contained archives are built with SDK 10.0.405 and embed the .NET and ASP.NET Core 10.0.16 runtimes from the December 8, 2026 .NET security release. (FIX-199)
- The framework-dependent CLI can run on .NET 11. An upgrade from 0.9.4 on format 3 keeps format 3, and the rollback point includes the on-disk live store. Export and restore report linked estate entries and invalid archive metadata. On macOS, use the matching Secure Enclave helper. An unreadable Secure Enclave runtime identity is preserved until the operator chooses explicit replacement. (FIX-174, FIX-169, FIX-175, FIX-178, FIX-181, FIX-188, FIX-189)
- Runtime installation captures the selected Vericairn home. `runtime uninstall --json` gives the removed labels as an array. A progress follower keeps its comment attempt before sending so that an uncertain comment can be checked at the destination before resolution. (FIX-177, FIX-180)
- Vericairn requires an absolute per-user state directory on every platform. For example, an empty Windows local application-data path previously let estate reads create a `Vericairn` directory in the checkout. Set `VERICAIRN_HOME` to an absolute directory outside the estate when no default is available. On Linux, an empty or relative `XDG_CONFIG_HOME` falls back to the profile's `.config` directory when the profile path is absolute. (FIX-206)
- Check the upgrade with `vericairn estate upgrade --to 0.9.5 --by <principal> --check`. Follow the printed rollback and runtime steps, restart workers and upgrade every reader before using new record fields. See the [installation guide](install.md), [API compatibility notes](api-compatibility-0.9.5.md), and [platform limitations](limitations-and-platforms.md).

### Examples and references

The tally walkthrough follows a reviewed release carrier to a candidate. The starter walkthrough follows a draft, its approval, a revision that makes the approval stale, and recovery. Candidate smoke checks exercise pinned example estates. (DOCS-49, DOCS-51, CI-13)

## Known limitations

- [Language and first use](limitations-and-platforms.md#language-and-first-use)
- [Windows Smart App Control](limitations-and-platforms.md#windows-smart-app-control)
- [Packaging and installation](limitations-and-platforms.md#packaging-and-installation), including unsigned,
  unnotarized macOS and Workbench builds and the lack of qualification for a NuGet-only worker
- [Remote build availability and archive dependencies](limitations-and-platforms.md#archive-dependencies-and-remote-builds)
- [Remote accessibility and signing](limitations-and-platforms.md#remote-accessibility-and-signing), including the Android
  TalkBack focus defect on Attention cards, larger text, reduced motion, and iPhone signing
- [Remote navigation and review](limitations-and-platforms.md#remote-navigation-and-review)
- [Remote notification delivery](limitations-and-platforms.md#pairing-and-the-local-network-profile)
- [Worker launcher limits](limitations-and-platforms.md#worker-launchers-limits-and-custody). The shipped launchers
  cannot produce a confined result on macOS or Linux. The `edit` set, narrower Codex sets, and retrieval stay refused.
  Launch also requires an absolute platform profile state directory for custody inventory.
- [Network MCP limits](limitations-and-platforms.md#network-mcp-limits-092), including per-address OAuth budgets,
  tokens issued before authorization code reuse, Digest challenge parameters, and the relay's connection lifetime
- [MCP client and route qualification](limitations-and-platforms.md#mcp-client-and-route-qualification)

## Accepted work

The estate notes window runs after `2026-11-23T14:17:47Z` through `2026-12-08T03:26:06Z`. The entries below are the
accepted results in that window for work represented by this set’s 0.9.5 fragments. The acceptance record pins
the work or result and preserves its evidence and limitations.

| Work | Result | Acceptance |
|---|---|---|
| CI-13 | `01M8G9CHX2PJPNR4W0SDKRYDAN` | `01M8HDVGP67CFVBYE33PMETYR1` |
| CODE-85 | `01M8NKJDMEMSJA215ZJ7J1HP00` | `01M8NKRV0FXC5R3VYZ9NV4XFB5` |
| CODE-86 | `01M8NKKQM87BJPQ38DJP15YF2A` | `01M8NKRV0FXC5R3VYZ9NV4XFB6` |
| CODE-88 | `01M8FZQ62KEPYVJG3JM5T60PH8` | `01M8G109P8FDY8FJ2EGNZ1MQ07` |
| DOCS-43 | `01M8NKMYQPJDVPMP4826NMXWMH` | `01M8NKRV0FXC5R3VYZ9NV4XFB7` |
| DOCS-49 | `01M8Q12VZPZBGDZKDD3M18P9R1` | `01M8Q1RX3ZH1427S6Q505CQDGN` |
| DOCS-51 | `01M8GBHNMP4TKN4X108Y3HQ2PF` | `01M8HDVGP67CFVBYE33PMETYR2` |
| DOCS-63 | `01M8Q40DSHWYRX2MB43CK8NNAP` | `01M8Q820P4V7WG91S21RZVJG8W` |
| FIX-151 | `01M8FBBATSRC8HRZQT00BNAD0M` | `01M8FBRFZ0R4VN4M4YH7JMPH89` |
| FIX-158 | `01M8G2B0TS6XD95VA0AY0SG8QD` | `01M8HDVGP67CFVBYE33PMETYR3` |
| FIX-164 | `01M8791C5S08XRZ5YNBCFXTBNA` | `01M8CTYRNNNWC4B2ZK3YM7QPKA` |
| FIX-166 | `01M8FB9TGRJ7PJ6TN5Z1QRQTRM` | `01M8FBRFZ0R4VN4M4YH7JMPH8A` |
| FIX-167 | `01M8JQM9AJV4APYRYYEAT9T0PF` | `01M8K126S5ZGNTQ6M1Q0AH97P3` |
| FIX-168 | `01M88AD5ZWE0GXZYCDHP7EPQ8A` | `01M89NRKZ1QJQ6E6JSV95CEPDQ` |
| FIX-169 | `01M8D0QQFZJB9WNK4S85ZG46YF` | `01M8D4J7VM4ARGGRX38YE1BTFH` |
| FIX-173 | `01M8D1TG3SRTG67HKYJN8X3ZTS` | `01M8D4J7VM4ARGGRX38YE1BTFM` |
| FIX-174 | `01M8D6SQSS7J55FGQTTDGVZ9ZV` | `01M8D732ZFAPR7PDPPQ8V132B7` |
| FIX-175 | `01M8DBB0MS19KNDNC2WQKP3780` | `01M8DEQ4M1QKTKBQHXQPJ8060W` |
| FIX-177 | `01M8F82JXYRNANYRYG6K3YNS34` | `01M8FBRFZ0R4VN4M4YH7JMPH8B` |
| FIX-178 | `01M8F83GY1A2DWDSP17DS9PWC4` | `01M8FBRFZ0R4VN4M4YH7JMPH8C` |
| FIX-179 | `01M8GA5R9MSKXZNK7RGG6DEMK6` | `01M8HDVGP67CFVBYE33PMETYR4` |
| FIX-180 | `01M8J0PFT7YNZZVG98C0BBV9NC` | `01M8J4F1EFT2HW9MPES9R7B89T` |
| FIX-181 | `01M8KP6HZYP953B99QPVH6E9K7` | `01M8M1Z2AHJF3YQJFM9VA0K24W` |
| FIX-182 | `01M8JCFQ8E84MRPJA3M4H12TDX` | `01M8JMMR9FY845M7TBA0XJ0DEZ` |
| FIX-183 | `01M8K5KR3KE9NDE34P6THRGF4W` | `01M8K6H65WQRN4280Q0BV467B7` |
| FIX-186 | `01M8JXM418XK4MKFDYYKNHVBFA` | `01M8K126S5ZGNTQ6M1Q0AH97P4` |
| FIX-187 | `01M8KCXD846170F0H761YARNTB` | `01M8M1Z2AHJF3YQJFM9VA0K24X` |
| FIX-188 | `01M8MBKN95Q59BY23KTG8ZPMHT` | `01M8MRP4M6XVZV1JTHA4W508QW` |
| FIX-189 | `01M8MPXYHXPM6KMQFB1GVSXDS7` | `01M8MRP4M6XVZV1JTHA4W508QX` |
| FIX-190 | `01M8N1FA5QR3DDKA1H7ABJ9CA8` | `01M8N1N8BYGQXES6PCZ0HMBYNC` |
| FIX-191 | `01M8NDGAPWVZQ13MQT0DNGC7ZG` | `01M8NERRYZXZBRG9EZWQ71HBYA` |
| FIX-194 | `01M96HBSHFQWQBZ8GADHYMZ4P8` | `01M96K86310FEYM159FAMAEYXJ` |
| GOAL-15 | `01M8R8Y4GCFM6DV3PB92A8BD7X` | `01M8R9VKDNC2PJG1MNFP6B9VJ0` |
| ID-17 | `01M8FEXVP44A56VRFN5QAF0J4K` | `01M8G109P8FDY8FJ2EGNZ1MQ08` |
| ID-19 | `01M8FHS88HJ1P5C08AQDA5T1PW` | `01M8G109P8FDY8FJ2EGNZ1MQ09` |
| MCP-06 | `01M8G3JQXSMNGAQ835X7T7VH53` | `01M8HDVGP67CFVBYE33PMETYR5` |
| READ-05 | `01M8HYR21ND77RHQMYB4YNEZ13` | `01M8J4F1EFT2HW9MPES9R7B89W` |
| REMOTE-04 | `01M8GDK489EQTJHGDDT4QNDN6T` | `01M8HDVGP67CFVBYE33PMETYR6` |
| REMOTE-05 | `01M8KBYR41ZJ3BDWJKR4X9NAQC` | `01M8M1Z2AHJF3YQJFM9VA0K24Y` |
| REMOTE-06 | `01M8FZADMSTGHVWKXZM8FWQH43` | `01M8G109P8FDY8FJ2EGNZ1MQ0A` |
| REMOTE-07 | `01M8JEQDGBXYHZ75X7B92YXABZ` | `01M8JMMR9FY845M7TBA0XJ0DF0` |
| REMOTE-10 | `01M8JTBHYYQ0PPBFPHZK8QS32W` | `01M8K126S5ZGNTQ6M1Q0AH97P5` |
| REMOTE-12 | `01M8FNX7CG3F3QW5VBNBASK0J3` | `01M8G109P8FDY8FJ2EGNZ1MQ0B` |
| REMOTE-16 | `01M96KBZSP7ZYZX2JDGBZ9BW6W` | `01M96P47GNPE3GM9WZX98PVQ17` |
| RUN-06 | `01M8NKD3N737R1FMFRP8DSJ25Q` | `01M8NKRV0FXC5R3VYZ9NV4XFB8` |
| RUN-07 | `01M8NKEXD2QXMT1HNGPTYQWGM9` | `01M8NKRV0FXC5R3VYZ9NV4XFB9` |
| RUN-08 | `01M8NKGR56HRFFC74QNAF70BW6` | `01M8NKRV0FXC5R3VYZ9NV4XFBA` |
| WATCH-04 | `01M8KVJJHT5NPTZHBBQQRJJXE4` | `01M8M1Z2AHJF3YQJFM9VA0K24Z` |
