---
title: Roadmap
description: Dependency-ordered work toward Frappe and ERPNext functional parity.
---
# Roadmap

The roadmap describes goals, not committed dates or production certification.

1. **Map the upstream scope.** Inventory pinned Frappe, ERPNext, HR, CRM,
   Helpdesk and Webshop sources. Define acceptance criteria per capability
   and track what's unassessed instead of reporting a percentage.
2. **Harden shared invariants.** Verify authorization, tenant/company scope,
   financial and stock integrity, replay safety, migrations and auditability.
   Complete classified cash flow, including unresolved movements, and verify the
   authorized browser workflow.
3. **Qualify the ERP modules.** Expand operational coverage across accounting,
   inventory, procurement, sales, CRM, POS, warehouse operations, manufacturing,
   quality, assets, projects, HR, payroll, support, subscriptions and commerce.
4. **Build reusable framework features.** Deliver bounded metadata for dynamic
   documents, custom fields, forms, workflows, reports, print, permissions,
   automation, dashboards, localization and extension applications.
5. **Verify companion and regional scope.** Close gaps against the official
   companion apps and authoritative jurisdiction-specific rules; keep region,
   effective date and evidence explicit.

Read the [parity dashboard](PARITY_DASHBOARD.md) for status, the
[pinned baseline](ERPNEXT_PARITY_BASELINE.md) for source references, and
[Contributing](CONTRIBUTING.md) to choose a bounded, testable milestone.
