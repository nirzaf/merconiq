---
title: Merconiq ERP
description: Merconiq ERP module scope, current evidence and long-term goals.
---
# Merconiq ERP

**Merconiq ERP** is the application built on the shared .NET foundation,
with the long-term goal of being powered by Merconiq Framework. It targets
100% functional parity with ERPNext and includes the equivalent capabilities
of Frappe HR, CRM, Helpdesk and Webshop in its long-term scope.

That goal is not a claim that all modules are finished. The current browser
UI and the tested backend do not cover the same surface area.

| Module family | Current scope and boundary |
| --- | --- |
| Inventory and procurement | Core operator workflows cover items, locations, stock movements and purchase orders. Backend evidence covers additional reservations, valuation and procure-to-pay posting. |
| Finance and banking | Typed posting, fiscal periods, P&L and balance-sheet rollups have backend evidence. The classified cash-flow statement remains partial. |
| Sales, CRM and POS | Order-to-cash posting, a CRM pipeline and POS services have bounded backend evidence; this is not a complete operator-facing suite. |
| Manufacturing, assets and projects | Source/test evidence exists for selected manufacturing, fixed-asset and project flows. Full operator workflows and upstream coverage still need assessment. |
| HR and payroll | Selected employee, leave and payroll flows have backend evidence, not full Frappe HR parity or statutory certification. |
| Support, commerce and subscriptions | Selected service-ticket behavior has evidence. Companion Helpdesk and Webshop coverage, storefront operations, and subscription breadth are not verified. |
| Regional compliance | Country-specific statutory requirements are tracked separately; no regional certification is claimed. |

Start with the [user guide](USER_GUIDE.md) for current screens, or the
[parity dashboard](PARITY_DASHBOARD.md) for scope and verification.
