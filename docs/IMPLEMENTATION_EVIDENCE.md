---
title: "Merconiq ERP implementation evidence"
---
# Merconiq ERP implementation evidence

## Milestone 0: starting point

- Audit anchor: `747103468258f9aed3029dc2504ceeb4bfb24d03`.
- Source inspected initially: `4e670c17c968af3773d3805aa3ab08328da66f81` (includes the .NET 10 package and container security fixes). Rebased source: `b8086631f23bf8f2155652d9f0c9ddc860716409`, after the separately verified dependency batch and release automation.
- Runtime shape: one ASP.NET Core application, `InventoryDbContext`, and the existing EF migration stream. Historical SDK pin for this evidence: `10.0.300`. The current repository pin is in [global.json](https://github.com/nirzaf/merconiq/blob/master/global.json). Latest checked-in baseline migration: `20261011174134_AddFullErpNextParityExtensions`. No migration change in this slice.
- Comparator and exclusions: see [ERPNext capability parity statement](ERPNEXT_PARITY.md). This baseline is not a parity or production-readiness claim.

| Finding | Exact baseline evidence | Next qualification proof |
|---|---|---|
| F01 — statutory tax, partial | `StatutoryTaxService` builds statutory output from profiles and fallback estimates; the tax return summary hardcodes a country profile. It does not prove tax posted to the original immutable document and ledger. | Reconcile independently calculated invoice tax, posted tax accounts and reversals in PostgreSQL before qualifying a jurisdiction. |
| F02 / F06 — cash flow and statement formats, partial | `BankingFeedService.GenerateCashFlowStatementAsync` reads payments and asset acquisition cost, sets financing to zero and treats operating flows as net income. `ExtendedErpNextParityPostgreSqlTests` exercises supplied statement lines and component arithmetic, not raw parsing or ledger reconciliation. | Post an actual borrowing, cash-account transfer and noncash financed purchase. Require cash movement and classifications to reconcile to posted journal lines; separately prove each raw import format. |
| F05 — commercial invoice scope, partial | `CommercialLifecycleService` has service wiring through `ApplicationServiceExtensions`; no operator/API exposure is established by that registration. This slice scopes commission and dunning to posted invoices with same-company, same-tenant customers and scopes payment allocation totals. It adds input validation and focused service and PostgreSQL checks. | Execute the real PostgreSQL scope check on the exact candidate. Broader capability policies, replay/concurrency, downstream operators and other audited services remain open. |
| F10 — claims, partial | Reclassified statutory tax, bank feeds/cash flow, and commission/dunning where existing tests do not establish the advertised behavior. | Update the remaining capability matrix only after operator, authorization and posting evidence is pinned. |

## Verification boundaries

- Architecture dependency validation passed at the initial workspace. Keep the existing Core → Infrastructure → Web ownership and no new package or test-runner dependency in this slice.
- The separately validated dependency candidate `e8d183dd0303bf126a23915333068385f953007e` passed [GitHub CI](https://github.com/nirzaf/merconiq/actions/runs/49096246100): 958 tests in coverage and 302 in the separate real PostgreSQL filter, with overlap. Those counts are historical baseline evidence, not proof of new ERP work.
- The cloud workspace has no local Docker engine for the existing Testcontainers fixture. Require fresh relational verification on the candidate before treating this slice as complete. No external sends, payment capture, migrations against live data, or deployment performed.
- First local scope slice: pinned SDK restore succeeded, the Release solution build passed, the focused `CommercialInvoiceScopeTests` run passed 1/1, and `Category!=PostgreSQL` returned 651 passed, 6 skipped, 0 failed on the initial security-patched base. The added relational test compiled but was not executed in this workspace. A fresh run is required after integrating the dependency batch.
