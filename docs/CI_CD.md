---
title: CI/CD and releases
description: Understand Merconiq build gates, exact-commit packages, GitHub Pages and release verification.
---
# CI/CD and releases

| Workflow | When it runs | What it verifies |
| --- | --- | --- |
| [CI](https://github.com/nirzaf/merconiq/blob/master/.github/workflows/ci.yml) | Pull requests and pushes to `master`; version tag pushes | Locked restore, build, architecture/Compose checks, release workflow checks, full tests with PostgreSQL and coverage. |
| [Security](https://github.com/nirzaf/merconiq/blob/master/.github/workflows/security.yml) | Pull requests and pushes to `master`; version tag pushes | CodeQL and container scanning. |
| [Docker](https://github.com/nirzaf/merconiq/blob/master/.github/workflows/docker.yml) | Pull requests and manual dry runs validate without publishing; `master`, version tags, and non-dry-run manual candidates can publish | Requires exact candidate CI for publication, native AMD64/ARM64 forecast tests, and native health smoke of both children from the same staged OCI image. Preserves its immutable digest, provenance and SBOM. |
| [Pages validation](https://github.com/nirzaf/merconiq/blob/master/.github/workflows/pages-validation.yml) and [Pages](https://github.com/nirzaf/merconiq/blob/master/.github/workflows/pages.yml) | Documentation-related pull requests and `master` pushes, respectively | Build and validate the rendered Jekyll site. Only the `master` Pages workflow publishes it. |
| [Release](https://github.com/nirzaf/merconiq/blob/master/.github/workflows/release.yml) | Version tag pushes; manual existing-tag validation | Revalidates the exact tag commit, confirms the expected image tags and creates the release. |

## Master prereleases

Each validated `master` push whose Docker publication completes produces a
GitHub prerelease named `build-<full-commit>`. Its notes record the source
SHA and the Linux multi-architecture digest. The `commit-history.md` asset
lists every reachable commit, including merges. Failed or superseded builds
do not create prereleases. Prereleases are not deployments or stable releases.

A newer `master` push can cancel the preceding Docker job, so let an active
publication finish when both commits need prereleases. Local work can continue
while GitHub runs.

## Stable version tags

Maintainers create a `vMAJOR.MINOR.PATCH` tag only for an approved release
candidate. The Docker workflow publishes the commit-specific `sha-<full-commit>`
tag and version aliases. The stable Release workflow checks the exact tag
commit and matching images before publication. A registry tag can move:
use the [immutable digest and image provenance](IMAGE_PROVENANCE.md) when deploying.

The manual Docker and Release workflows have a `dry_run` input for validation
without publication. Docker dry runs also verify an OCI copy preserves the
index digest without logging in to the package registry. Docker accepts an
existing branch or tag; Release accepts
an existing version tag. Both reject malformed or stale references.

## Evidence and Pages setup

The CI run uploads the `coverage-report` artifact, including test results (TRX),
Cobertura data and an HTML report. The full test run includes PostgreSQL, and
CI checks for passing migration evidence and at least 70% line coverage.
See [pipeline performance evidence](CI_PERFORMANCE.md) for the comparison baseline.
Use the commit SHA and Actions run to distinguish a passed check from a published
image. Verify a running deployment separately using [Deployment](DEPLOYMENT.md).

Fork owners using GitHub Pages should select **Settings → Pages → Source:
GitHub Actions** and configure the fork’s own base path. The workflows use
GitHub’s scoped `GITHUB_TOKEN`; follow the repository’s branch protection
and contribution rules rather than bypassing required checks. See
[Contributing](CONTRIBUTING.md) and [Security scanning](SECURITY_SCANNING.md).
