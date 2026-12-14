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

## Run with a local .NET SDK

For Docker-based evaluation use [Quickstart](QUICKSTART.md). For a native
development setup, install the pinned SDK, PostgreSQL 16 and the EF Core command
line tool matching the project. Run these examples from the repository root
against a disposable local database:

```bash
createdb InventoryDB
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Database=InventoryDB;Username=postgres;Password=<local-password>" --project src/Merconiq.Web
dotnet user-secrets set "JwtSettings:Secret" "<unique-at-least-32-byte-local-secret>" --project src/Merconiq.Web
dotnet user-secrets set "BootstrapAdmin:TenantId" "default" --project src/Merconiq.Web
dotnet user-secrets set "BootstrapAdmin:Email" "<local-admin-email>" --project src/Merconiq.Web
dotnet user-secrets set "BootstrapAdmin:Password" "<local-admin-password>" --project src/Merconiq.Web
ASPNETCORE_ENVIRONMENT=Development dotnet ef database update \
  --project src/Merconiq.Infrastructure --startup-project src/Merconiq.Web
dotnet run --project src/Merconiq.Web --launch-profile http -- --bootstrap-admin
dotnet run --project src/Merconiq.Web --launch-profile http
```

Replace placeholders locally; never commit secrets. Open the URL printed by
the host (the HTTP development profile uses `http://localhost:5069`).
The HTTPS profile needs a trusted local certificate. For source code
navigation, [Architecture](ARCHITECTURE.md#allowed-dependency-direction)
describes all four projects and their dependency rules.

To scaffold a reviewed schema change, use the existing migration stream:

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet ef migrations add MigrationName \
  --project src/Merconiq.Infrastructure --startup-project src/Merconiq.Web
```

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


## Multi-operation transactions

Use the existing `IUnitOfWork` when multiple persistence operations form one
business action. Begin inside the owning application operation, commit once,
and roll back on failure. The commit saves pending changes before completing
the transaction. Use the ordinary save path when an operation does not require
its own broader transaction. Finance and inventory extensions must use the
existing authorized posting commands rather than write ledger or stock rows directly.

## Internal item catalogue preview

The opt-in endpoint `GET /preview/api/items` is absent by default and cannot
be enabled in Production or Staging. For a local Development evaluation only,
set `Preview__ItemCatalogue__Enabled=true`. Use the same host and an ordinary
signed-in Identity application cookie. The existing company View policy still
applies, and the tenant is determined exclusively by the configured request
host. A bearer token is not accepted on this route.

The JSON response contains `items` (`id`, `itemCode`, `description`),
`totalCount`, `page` and `pageSize`. Pagination defaults are 1 and 25, with
limits of 10,000 for the page and 100 for the page size. Invalid pagination
returns 400; missing cookie returns 401; insufficient access returns 403.
Responses are not cacheable. The endpoint does not accept edits and does not
change the existing Blazor catalogue or bearer-protected API. The Testing
environment can explicitly enable it for automated integration tests.
