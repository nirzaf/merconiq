---
title: Merconiq Framework
description: The .NET-native, low-code framework goal and its current implementation boundaries.
---
# Merconiq Framework

**Merconiq Framework** is the long-term open-source, metadata-driven,
low-code enterprise application framework in C# and .NET. It targets
comprehensive Frappe functional parity through native .NET equivalents,
not execution of Frappe packages or automatic migration of DocTypes.

Today, the reusable foundation ships inside the Merconiq application.
There is no independently released framework SDK or production-ready low-code builder.

## Hybrid architecture

<ol class="flow" aria-label="Proposed metadata execution flow">
  <li><strong>01 · Define</strong> Version a document schema or form, including permitted fields and transitions.</li>
  <li><strong>02 · Render</strong> Build an authorized form or report from that metadata.</li>
  <li><strong>03 · Execute</strong> Pass validated intent to typed C# services for protected operations.</li>
  <li><strong>04 · Record</strong> Commit business state and retain auditable outcomes in PostgreSQL.</li>
</ol>

Dynamic documents and custom fields will carry configurable information.
Canonical journals, valuation entries and stock movements stay strongly typed.
Metadata must not bypass tenant and company authorization, fiscal-period
checks, posting rules, concurrency or an audit trail.

## Frappe capability comparison

| Capability | Where Merconiq is today | Target |
| --- | --- | --- |
| Document definitions and custom fields | **Planned** as reusable metadata; current persisted business entities are typed | Versioned document and field definitions with safe validation and upgrades |
| Form designer and workflows | **Partial**: Blazor screens and domain-specific transitions exist; no general builder is claimed | Permission-aware declarative forms, states, approvals and transitions |
| Roles and tenancy | **Implemented** in the application for existing scopes and capability checks | Apply those boundaries to dynamic documents, workflows and extensions |
| Reports and print | **Partial**: existing authored reports and PDF output are not a report/print designer | Permission-aware report builder, configurable print formats and dashboards |
| Notifications and automation | **Partial**: versioned API and webhook delivery exist; no general automation designer is claimed | Configurable events, retry-safe actions and audit evidence |
| Custom applications and extensions | **Planned** as a public SDK; one in-process extension fixture demonstrates a limited seam | Versioned SDK and application lifecycle with upgrade checks |

The [architecture](ARCHITECTURE.md) documents the current process and dependency
map. The [developer guide](DEVELOPERS.md) shows what contributors can extend
today; the [parity dashboard](PARITY_DASHBOARD.md) tracks specific evidence.
