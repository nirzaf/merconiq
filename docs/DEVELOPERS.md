---
title: Developer onboarding
description: Build and test Merconiq and extend the current in-process application safely.
---
# Developer onboarding

Merconiq uses **.NET 11**, **C# 15**, **Blazor**, **MudBlazor**, **EF Core** and
**PostgreSQL 16** in a modular monolith. Install the exact SDK declared in
[global.json](https://github.com/nirzaf/merconiq/blob/master/global.json).

## Source-pinned toolchain

| Component | Version in this checkout |
| --- | --- |
| .NET SDK | `{{ site.data.runtime.sdk }}` |
| Target framework / C# | `{{ site.data.runtime.target_framework }}` / `{{ site.data.runtime.csharp }}` |
| PostgreSQL image | `{{ site.data.runtime.postgres_image }}` |
| EF Core / Npgsql provider | `{{ site.data.runtime.ef_core }}` / `{{ site.data.runtime.npgsql_provider }}` |
| MudBlazor | `{{ site.data.runtime.mudblazor }}` |

This table is generated from the checked-in SDK, project and Compose files.
After changing one of those pins, regenerate it with
`python3 scripts/sync-docs-runtime.py`.

## Build and test

From the repository root:

```bash
dotnet --version
dotnet restore --locked-mode
dotnet build --no-restore --configuration Release
dotnet test --no-build --configuration Release
bash scripts/validate-architecture.sh
```

For a persistence, posting, authorization or migration change, run the
real PostgreSQL phase. Docker must be running with Linux containers so the
tests can start a disposable PostgreSQL 16 database.

```bash
RUN_POSTGRES_TESTS=true dotnet test tests/Merconiq.Tests/Merconiq.Tests.csproj \
  --no-build --configuration Release --filter "Category=PostgreSQL"
```

For a runnable stack and first administrator, use the [Quickstart](QUICKSTART.md).
For a public contribution, follow [Contributing](CONTRIBUTING.md).

## Extend the codebase today

1. Find the owning capability in [Architecture](ARCHITECTURE.md).
2. Keep domain contracts in Core; keep EF and external integrations in
   Infrastructure; register the implementation in the Web composition root.
3. Use the existing authorized command or service to modify finance and
   stock. Keep company scope, validation, idempotency and audit intact.
4. Add focused tests around the extension seam and real PostgreSQL coverage
   where it depends on persistence. For evidence of a current in-process
   observer across an upgrade, see
   [ExtensionUpgradeFixturePostgreSqlTests](https://github.com/nirzaf/merconiq/blob/master/tests/Merconiq.Tests/Integration/ExtensionUpgradeFixturePostgreSqlTests.cs).

The fixture is not a supported plug-in API. Dynamic application packaging,
public extension contracts and an SDK are [framework goals](FRAMEWORK.md).
