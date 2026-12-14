---
title: CI/CD performance evidence
description: Compare Merconiq pipeline baselines and verification criteria.
---
# CI/CD performance evidence

## Baseline

Source: `e8d183dd0303bf126a23915333068385f953007e`, GitHub-hosted Linux runners, 13 December 2026. Runner times below are rounded wall times from the first and last timestamped job log lines, not billed minutes.

| Work | Baseline | Evidence |
| --- | ---: | --- |
| Build & Test | 5m 06s | [Job](https://github.com/nirzaf/merconiq/actions/runs/49099426705/job/151033905079) |
| Full coverage tests, including PostgreSQL | 2m 02s; 958 passed; 85% line coverage | Same CI job |
| Repeated PostgreSQL tests, without coverage | 1m 43s; 302 passed | Same CI job |
| Container vulnerability scan | 2m 24s | [Job](https://github.com/nirzaf/merconiq/actions/runs/49099426711/job/151033905082) |
| CodeQL | 5m 00s | [Job](https://github.com/nirzaf/merconiq/actions/runs/49099426711/job/151033905285) |

The three completed jobs above used about 12m 30s of runner execution in aggregate, excluding Docker and any queueing. CI restored a 524 MiB fallback NuGet cache, not an exact-key hit. The two Trivy calls each restored the same 105 MiB vulnerability database cache in one job.

## First change and acceptance

- Run the full test suite once, with real PostgreSQL still enabled and included in coverage. Verify passing TRX results for migration preservation and downgrade/concurrency tests. Keep the 70% coverage gate and publish raw TRX evidence with the coverage artifact.
- Keep both the Trivy SARIF upload and the blocking policy scan. The second invocation reuses the local disk cache instead of downloading it again. Severity and fix policy are unchanged.
- Record exact candidate Actions links, test counts, migration evidence, line coverage, runner times, cache hits and restored bytes after a hosted run. Do not claim realized savings until measured. Compare like-for-like events and cache states.
- CodeQL needs its own instrumented build. Before changing image construction, prove per-platform digest continuity from build through scan and publication. Do not reuse artifacts solely by branch name or mutable tag.
- Before introducing targeted PR checks, ensure the release gate can distinguish a full validation run from a targeted run of the same commit. Keep unknown paths full by default and require full checks for master, release tags and manual release candidates.
