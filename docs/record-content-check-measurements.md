# Record content check measurements

CODE-92 compares the repository-check phase of status, progress and estate check on an offline copy of the first-party snapshot `fe0734427e0f5fe4a3f0361ca9d86c0a504cbd37`. The snapshot has 10,482 record files and 512 eligible objects. The Release baseline was `12133ecdabc673a651e8f38c9b7fa2e94b3a7338`. The comparison candidate used the repository-check path at `9d925be24e96a18b4111b6a92a8be955a90a0f11`.

Each observation called a public route in a fresh process and timed the repository-check phase after judgment and cache preparation. Status and progress replayed a previously filled database on the candidate. A warm observation required 48 of 48 sampled first pages resident in each file tree. A cold observation used byte-identical APFS clones and required zero of 48 sampled first pages resident in each tree. The probe checked the page samples before timing and alternated the baseline and candidate order across pairs.

The timed phase excludes process startup, judgment, cache preparation, publication of staged findings and response presentation. The first fill scanned all 10,482 record texts. Candidates replayed matching digests for status and progress with zero text scans. Estate check scanned all 10,482 texts, and every pass hashed all 512 objects. The probe checked those counts and verified the same 40 ordered findings across all passes. Their serialized digest was `sha256:25103df4389b996f55a8a5f1db0783ede31aa7991bfc8af535d7991faff79ae8`.

An additional Release comparison on final production source `e1bada49` reproduced the same digest across the full estate check, the first advisory fill and a fresh runtime's replay. The fill scanned 10,482 texts and the replay scanned zero. The test build used a fixed informational-version stamp for incremental builds. The source includes the later fixes for files arriving after judgment and acknowledgments recreated in the same second.

## Repeated comparison

Times are in seconds. Each side shows the median and observed range. The last column shows the median of the paired candidate-minus-baseline differences and their range.

| Repository pass | File cache | Pairs | Baseline median (range) | Candidate median (range) | Paired difference median (range) |
| --- | --- | ---: | ---: | ---: | ---: |
| Status | Warm | 5 | 1.975 (1.572–2.471) | 1.175 (1.026–1.620) | −0.703 (−1.331 to −0.546) |
| Status | Cold | 4 | 15.078 (9.111–165.416) | 25.040 (8.555–146.555) | +0.568 (−18.861 to +18.230) |
| Progress | Warm | 5 | 1.942 (1.432–2.362) | 1.285 (1.088–1.428) | −0.710 (−1.274 to −0.052) |
| Progress | Cold | 4 | 54.141 (8.904–270.187) | 10.471 (8.234–189.046) | −43.671 (−81.141 to −0.670) |
| Estate check | Warm | 5 | 1.769 (1.592–2.247) | 1.721 (1.608–2.051) | −0.071 (−0.196 to +0.016) |
| Estate check | Cold | 4 | 13.706 (8.568–95.780) | 11.663 (8.374–114.802) | −0.048 (−4.182 to +19.022) |

The probe scored 54 passes and rejected six warm preparations before timing because the sampled pages were insufficiently resident. The sampled one-minute load ranged from roughly 5 to 149. The fourth cold round took 95–270 seconds per timed pass, with additional preparation time, so the comparison ended with four complete cold pairs for each route.

Warm status and progress were faster in every pair. Cold progress was faster in its four pairs, with wide elapsed-time variation. Cold status and estate check had paired differences in both directions. The scan counts establish the reduction in record-text work for replay.
