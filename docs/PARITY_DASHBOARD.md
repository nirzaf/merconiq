---
title: Parity dashboard
description: Evidence-backed Merconiq Framework and ERP capability status without an unsupported percentage.
---
# Parity dashboard

The [pinned comparator inventory](ERPNEXT_PARITY_BASELINE.md) defines the
source baseline. This dashboard highlights specific assessed slices, not a
complete ERPNext or Frappe feature count.

**Verified** means the cited behavior passed an executable check at the cited
revision. It only applies to the described behavior, not the whole module.
**Implemented** means code exists but the full stated workflow is not independently
qualified here. **Partial** means a known gap remains. **Planned** means a product
target, not an available feature. Other areas remain unassessed.

| Product / capability | Status | Evidence and limits |
| --- | --- | --- |
| ERP · ledger cash-line evidence | <span class="status-label">Verified</span> | [Exact passing CI](https://github.com/nirzaf/merconiq/actions/runs/49208841009) and [PostgreSQL fixture](https://github.com/nirzaf/merconiq/blob/5ca1ddd16e2d33d0bf3023407aa1e878725be3e8/tests/Merconiq.Tests/Integration/FinanceStatementRollupsPostgreSqlTests.cs) cover opening/closing reconciliation, distinct gross cash lines and dated reversals. Not report parity. |
| ERP · classified cash-flow report | <span class="status-label">Partial</span> | [FIN-CF-001](ERPNEXT_PARITY_BASELINE.md) tracks the separate reviewed direct report, the unchanged legacy estimate, and the remaining review and reporting gaps. |
| ERP · inventory and procurement | <span class="status-label">Implemented</span> | [User guide](USER_GUIDE.md) and [acceptance scenarios](ACCEPTANCE_SCENARIOS.md) describe existing workflows and bounded evidence; this row does not certify the full upstream modules. |
| ERP · sales and ledger posting | <span class="status-label">Implemented</span> | [Finance posting](FINANCE_POSTING.md) describes typed transaction paths; full upstream coverage and all operator paths are not qualified here. |
| Framework · in-process extension seam | <span class="status-label">Verified</span> | [Exact passing CI](https://github.com/nirzaf/merconiq/actions/runs/49208841009) and [PostgreSQL upgrade fixture](https://github.com/nirzaf/merconiq/blob/5ca1ddd16e2d33d0bf3023407aa1e878725be3e8/tests/Merconiq.Tests/Integration/ExtensionUpgradeFixturePostgreSqlTests.cs) cover one observer on an authorized item-creation path; not a public SDK. |
| Framework · forms and workflows | <span class="status-label">Partial</span> | Typed Blazor screens and specific state machines exist. A reusable [metadata builder](FRAMEWORK.md) is not verified. |
| Framework · dynamic documents, report/print designers and extension SDK | <span class="status-label">Planned</span> | [Framework target and comparisons](FRAMEWORK.md); no independent framework package is claimed. |
| ERP · companion apps | <span class="status-label">Partial</span> | Selected HR/payroll, CRM and ticket behavior exists. Full HR, CRM, Helpdesk and Webshop scope remains to map and verify. |
| ERP · country-specific compliance | <span class="status-label">Planned</span> | [Roadmap](ROADMAP.md) requires effective-dated and jurisdiction-specific evidence; no certification is claimed. |

A parity percentage needs a stable denominator and end-to-end validation of those
criteria. This dashboard intentionally gives neither a percentage nor a date for 100%.
