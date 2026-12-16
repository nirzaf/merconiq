# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed

- Editing a user’s standard tenant role no longer removes separately managed review roles. The generic editor cannot assign those review roles.

- Prevent new corrections and withdrawals on older unkeyed cash decision histories that the reviewed report cannot use. Exact retries of recorded requests still return the existing decision.

### Added

- Newly valued sales deliveries preserve the original COGS and inventory accounts with the posted journal. Zero-value deliveries, historical postings and cash-flow reports are unchanged.

- Newly posted, allocated supplier payments and customer receipts preserve the tender and settlement accounts used in the journal. Advances, transfers and historical payments are not backfilled; reports are unchanged.

- Newly valued goods receipts preserve the posting-time inventory and GRNI accounts in append-only journal evidence. Existing stock values and cash-flow totals are unchanged.

- New purchase-invoice postings preserve the payable and goods-received-not-invoiced clearing accounts with the posted invoice and journal. This append-only evidence does not change reports or backfill older postings.

- New sales-invoice postings record the original receivables account with the posted invoice and journal. The evidence is append-only and does not change reports or backfill historical invoices.

- Read-only depreciation evidence screen for authorized reviewers, with paged posted lines and a UTC-cutoff preview of retained decisions.

- Scoped read-only depreciation preview applies retained approvals at an explicit UTC cutoff without exposing reviewer identity or notes.

- Read-only API for eligible depreciation evidence in a published company scope. It requires the current dedicated reviewer role and both explicit company grants; no review is written.

- Internal tenant administration can grant or revoke the dedicated depreciation reviewer role with audit and session invalidation. The role alone grants no company access. No public route or automatic assignment.

- Depreciation reviews require a separate, explicit company review permission in addition to the dedicated stored role and ordinary company approval. No permission is granted automatically.

- Internal depreciation review discovery and preview check the dedicated stored role and current company approval before reading and again before returning data. No new route or role provisioning.

- Internal partial cash-flow preview applies only selected, eligible depreciation evidence with a recorded approval at the requested cutoff. A later rejection changes future previews without rewriting history. No report or API change.

- Internal classifier scope picker reads only published periods for the exact company, in bounded pages. The same stored company approval is required before and after reading.

- Internal cash-line review preview requires the stored classifier role and an active company approval grant before and after the evidence read. No customer-facing interface is added.

- Internal cash-line evidence lookup for a published company scope. Distinguishes internal transfers, unresolved lines, active decisions, withdrawals and older untrusted review history without exposing reviewer details.

- Read-only Reviewed cash flow screen for authorized companies. Separates classified and unclassified gross movements, shows reconciled balances and excludes internal transfers from cash movement.

- Double-entry general ledger posting kernel with fiscal years, periods, account roles, and company-scoped mappings.
- Procure-to-Pay (P2P) workflow: goods receipts, purchase invoices, and payment allocations.
- Order-to-Cash (O2C) workflow: sales orders, delivery notes, and sales invoices.
- POS retail session management, sales receipts, and refunds with automated stock and ledger posting.
- Bounded supplier and customer credit notes with inventory restock and ledger adjustments.
- Ledger-backed financial statements (Profit & Loss and Balance Sheet) derived from journal lines.
- Account-hierarchy rollups on the Profit & Loss and Balance Sheet for classified group accounts.
- Year-end adjustment period (period 13) that accepts only journals explicitly targeted at the fiscal year end.
- Per-period posting locks on individual chart accounts, enforced by the posting kernel, reversals included.
- Bank statement import with reviewed one-to-one matching and a reconciliation report.
- PostgreSQL regression coverage for cash reconciliation across dated journal reversals and duplicate reversal requests. The existing cash-flow report is unchanged.
- Internal cash-ledger evidence reads retain debit and credit totals and reversal links per journal in one database snapshot. Whole-journal totals distinguish genuine cash transfers from compound postings that merely have a zero net cash effect. Individual cash-line IDs and both gross legs are retained separately. The customer-facing cash-flow workflow is unchanged.
- Internal cash-flow classification calculator reconciles explicit cash-line assignments and reports unclassified inflows and outflows separately. It does not change the public report or approve classifications.
- Internal historical cash-scope resolver requires one exact tenant/company policy revision for the reporting period. Cross-revision reports are refused rather than treating a changed scope as a cash movement.
- Cash-ledger evidence now links each exact reversal leg to its original posted line, even across reporting periods. The link does not approve or inherit a classification.
- Fixed assets: register, capitalization, monthly straight-line depreciation with replay-safe runs, and disposal with gain or loss.
- Employee expense claims: submit, approve (posts against the employee payable), reject with reason, and pay from the bank.
- Customer credit limits, with invoice blocking over the limit and reviewer overrides that record a reason.
- POS plain-text receipts, card tender settlement against acquirer batches, and till approval for cash variances above a register threshold.
- CRM leads, opportunities and activities, with stage rules and a pipeline summary.

### Fixed

- Commission accruals and dunning notices require a posted invoice for the selected tenant, company, and customer. Dunning calculations count only payment allocations in that scope. Invalid percentages, levels, and negative charges are rejected. No database migration or public API changes are required.
- The Docker build stages use the SDK pinned by `global.json` (11.0.101).

### Changed

- Clarified Framework and ERP product positioning and refreshed the Jekyll guides, navigation, and parity evidence. This is documentation only.

- Align application builds and migration tooling with the pinned .NET 11 SDK and C# 15.
- Renamed the project from Stockpile to Merconiq.
- Renamed the .NET solution, projects, assemblies, and root namespaces.
- Updated application, documentation, CI/CD, and container branding.
- Merconiq is now the platform identity; Inventory remains a business domain.
- The profit-and-loss and balance-sheet responses now carry `rollups`; existing fields are unchanged.
- Journal request hashes are unchanged for regular postings; only requests targeted at period 13 hash the target.

## [1.0.0] - 2026-06-12

### Added

- Clean Architecture solution with four projects: `Web`, `Infrastructure`, `Core`, and `Tests`.
- PostgreSQL 16 data layer with Entity Framework Core 10 and `xmin` optimistic concurrency.
- Domain entities for items, stock in hand, locations, suppliers, purchase orders, order
  details, stock transactions, audit log, and webhook subscriptions.
- Generic `Repository<T>` and `UnitOfWork` patterns.
- Service layer: `ItemService`, `StockService`, `PurchaseOrderService`, `SupplierService`,
  `LocationService`, `DemandForecastService`, and `AnomalyDetectionService`.
- MediatR-based CQRS handlers under `Core/Features` for commands and queries.
- ASP.NET Core Identity with `Admin`, `Manager`, and `Staff` roles and seeded admin user.
- Versioned REST API under `/api/v1` for items, stock, forecasting, and anomalies.
- Swagger UI in the Development environment with XML doc integration.
- MudBlazor 9 responsive UI — desktop, tablet, and mobile.
- ML.NET SSA demand forecasting per item with moving-average fallback.
- ML.NET IID spike / drop anomaly detection over stock transactions.
- QuestPDF report generation for purchase orders and stock reports.
- Webhook dispatcher for outbound event notifications.
- Automatic audit log population on every `SaveChangesAsync`.
- Global exception handler returning structured JSON error responses.
- Health checks for liveness and database connectivity.
- Rate limiting — 100 req/min for the API, 10 req/min for AI endpoints.
- Dual authentication: cookie auth for the MVC UI and JWT bearer for API calls.
- Docker and Docker Compose deployment with PostgreSQL.
- GitHub Actions CI: build, test, and publish image to GitHub Container Registry.
- Open-source governance files: `LICENSE`, `CODE_OF_CONDUCT.md`, `CONTRIBUTING.md`,
  `SECURITY.md`, issue and PR templates.
- 184 xUnit tests covering services, handlers, controllers, and integration paths.
