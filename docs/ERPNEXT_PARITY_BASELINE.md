---
title: "ERPNext parity baseline"
---
# ERPNext parity baseline

This is the source inventory for the comprehensive parity goal. It does not certify compatibility or completeness. The [previous v16.0.0 capability statement](ERPNEXT_PARITY.md) is historical implementation evidence, not an exclusion list for this goal.

## Pinned sources

| Source | Reference | DocType definition paths | Report definition paths |
| --- | --- | ---: | ---: |
| ERPNext | [v16.63.0](https://github.com/frappe/erpnext/tree/316a03a7b660b672b40f23c75c920128a924669e) | 535 | 194 |
| Frappe Framework | [v16.65.0](https://github.com/frappe/frappe/tree/314dec450f578db4f4cd1987b152563648b32010) | 333 | 9 |
| Frappe HR | [v16.60.3](https://github.com/frappe/hrms/tree/5853ecbd9564134305cd8ea47323f2c273f4840a) | 161 | 25 |
| Frappe CRM | [v16.8.0](https://github.com/frappe/crm/tree/b625726a5a02a1610c8e4d79ddc907a5a7220638) | 55 | 0 |
| Frappe Helpdesk | [v16.3.0](https://github.com/frappe/helpdesk/tree/937f42f453c59e0ab4267360a50b687f6d5b3f45) | 36 | 5 |
| Frappe Webshop | [version-16 source snapshot](https://github.com/frappe/webshop/tree/5d14c61f4a771587ebdc0b6a1fec2c8921cf60bf) (no upstream tagged release found) | 9 | 0 |

Counts come from complete recursive trees at the linked commits. For each DocType or report, count only direct definitions matching `doctype/<name>/<name>.json` or `report/<name>/<name>.json`. Zero means no path matched the convention, not absence of equivalent functions. These counts are not feature counts or denominators. Verify dependency compatibility and license separately before reproducing behavior; do not copy incompatible implementation code.

## Evidence rules

Record one row per independently observable capability with an upstream reference, dependencies, Merconiq entry points and status. Use **Unassessed**, **Missing**, **Partial**, **Implemented (unverified)** and **Verified**. A verified row links to passing exact-candidate acceptance evidence, including browser and real PostgreSQL workflows where applicable, with tenant isolation, audit, reconciliation, security, deployment compatibility and performance checked where relevant. Entries with ambiguous requirements or missing fixtures remain unverified. Pin effective dates and authoritative sources separately for each jurisdiction.

## First capability to qualify

| Capability | Comparator | Current Merconiq status | Executable acceptance contract |
| --- | --- | --- | --- |
| FIN-CF-001: general-ledger cash-flow statement | [ERPNext cash flow](https://github.com/frappe/erpnext/tree/316a03a7b660b672b40f23c75c920128a924669e/erpnext/accounts/report/cash_flow) | **Partial**: a separate reviewed direct report reads posted cash and explicit decisions in PostgreSQL; the legacy estimate is unchanged. The indirect method, broader comparison options, reporting dimensions and reviewer provisioning remain open. | Post borrowing, internal cash transfers and a noncash financed asset into a synthetic PostgreSQL ledger. Verify financing movement once, exclude internal transfers and noncash acquisitions, reconcile opening plus cash movements to closing, and verify dated boundaries, reversals and cross-company/tenant exclusion. Qualify the authorized report workflow in the browser before marking verified. |

## Coverage still to map

- Core: Accounting, Inventory, Purchasing, Sales, CRM, Manufacturing/MRP, POS, Assets, Projects, Quality, Support, HR, Payroll, Subscriptions, E-commerce and regional statutory features.
- Framework: metadata-driven forms and documents, fields and apps, roles and permissions, workflows, report builders, print designers, automation, notifications, dashboards, localization and extension SDK.
- Companion apps: map HR, CRM, Helpdesk and Webshop independently of overlapping ERPNext screens. Trace cross-app workflows and identity and permissions boundaries.

Merconiq implements equivalent behavior independently on .NET 11/C# 15, Blazor/MudBlazor and PostgreSQL, with MIT licensing and the modular monolith retained.

## Cash-flow acceptance breakdown

The internal `LedgerCashClassification` calculator accepts explicit, caller-reviewed IDs from an evidence snapshot, excludes genuine internal transfers, and retains both gross amounts for unclassified lines even when their net is zero. It rejects assignments outside that snapshot. This does not implement approval persistence, a stored historical cash policy, or the customer-facing report. The internal `LedgerCashScopePolicy` resolver requires one supplied approved revision covering the full reporting period for the exact tenant and company. It rejects gaps, overlaps, and cross-boundary reports rather than silently treating a changed account list as cash movement. Persisting approval, validating account eligibility against the database, and reconciling movements across policy boundaries remain open.

Source baseline: [cash-flow behavior and its tests](https://github.com/frappe/erpnext/tree/316a03a7b660b672b40f23c75c920128a924669e/erpnext/accounts/report/cash_flow), [account type definitions](https://github.com/frappe/erpnext/blob/316a03a7b660b672b40f23c75c920128a924669e/erpnext/accounts/doctype/account/account.json), and [posted general ledger](https://github.com/frappe/erpnext/tree/316a03a7b660b672b40f23c75c920128a924669e/erpnext/accounts/report/general_ledger). The rows below refine FIN-CF-001; they do not replace the wider upstream inventory.

| Acceptance ID | Behavior to demonstrate | Evidence bar |
| --- | --- | --- |
| FIN-CF-001A | Start with 500 in opening cash. Post a 120 cash sale, 1,000 borrowing proceeds, a 75 internal bank-to-cash transfer and a 300 noncash asset purchase financed by debt. | On real PostgreSQL, report operating 120, investing 0, financing 1,000, net cash change 1,120 and closing cash 1,620. Accrual net income is computed independently from the P&L, not assumed to equal operating cash. |
| FIN-CF-001B | Reconcile dated movements using authorized company cash-equivalent mappings and immutable ledger postings. | A loan posted in one month and reversed the next appears on each posting date with opposite sign; January closes into February. Unrelated companies and tenants contribute nothing. Internal cash-equivalent movements never inflate classified totals. |
| FIN-CF-001C | Make classifications explicit and auditable. | Ordinary trade payables are not debt. Mixed or unmapped movements are not silently assigned to operating or financing. Historical results retain their effective account classification, and an unresolved amount cannot be presented as fully classified. |
| FIN-CF-001D | Deliver the authorized report workflow with the agreed upstream reporting options. | Independently verify browser access, source and date filters, report reconciliation and required permissions against real PostgreSQL. Track indirect-method adjustments, comparative periods, dimensions and report templates separately until each has passing evidence. |
| FIN-CF-001E | Resolve authorized cash scope from explicit, effective company policy, not all asset accounts or their labels. | The financed equipment asset in FIN-CF-001A is ineligible for official cash scope despite being a same-company asset ledger. An inactive bank explicitly designated for the historical period remains included for that period. Changing a later designation must not rewrite earlier results, distort cash movements at the boundary, or broaden scope to another company or tenant. |
| FIN-CF-001F | Separate gross cash events within one posted journal. | Extend FIN-CF-001A with a 40 borrowing receipt and separate 40 equipment cash payment in one journal. With approved per-line evidence, expect operating 120, investing −40, financing 1,040, net cash change 1,120 and closing 1,620. Without approvals, report the unresolved receipt and payment separately even though they net to zero. Do not treat the compound journal as the genuine 75 internal transfer. |

The first synthetic PostgreSQL trial used the existing posting service and confirmed the current report returned zero for operating, financing and net cash movement despite the journal activity. This is a confirmed gap, not passing parity evidence. The draft trial does not yet verify opening and closing balances or the browser workflow.

The first implemented slice is `IBankingFeedService.ReconcileLedgerCashAsync`. It returns opening and closing balances and net movement in base currency for an explicit set of company asset ledger accounts, without assigning cash-flow categories or using today's role configuration to guess historical scope. The PostgreSQL fixture `CashReconciliation_UsesExplicitAccountsAndExcludesInternalAndNoncashTransfers` checks the 500 → 1,620 balance, internal/noncash exclusion, next-day boundaries, and rejects invalid company/tenant account selections. `CashReconciliation_UsesReversalPostingDateWithoutRewritingOriginalPeriod` proves a later reversal affects its own date, preserves the original period and is not counted twice on retry. This is reconciliation evidence, not verification of the reversal’s operating, investing or financing classification. `ReadLedgerCashEvidenceAsync` returns grouped cash debit and credit by journal and the original journal ID for reversals from the same ledger snapshot as opening cash. Net-zero journals keep both cash legs as evidence. A journal is wholly within the selected cash scope only when those legs equal its full posted totals. The PostgreSQL fixture distinguishes a 75 bank-to-till transfer from a zero-net compound journal with 40 in cash legs and 80 in total journal debits. The same snapshot retains the stable cash-line ID, original order, selected ledger account, and separate debit and credit for each cash line. Real PostgreSQL tests verify that the compound journal retains both cash legs and that original and reversal journals have distinct cash-line IDs. Reversal evidence links an exact mirrored leg to the original line in the same tenant and company, even when the original is outside the reporting period. The regression includes two identical cash amounts in one journal to prove that line order, rather than amount alone, binds each leg. The link provides evidence only: classification still needs approved per-line evidence. This method neither decides cash scope nor classifies journals. `LedgerCashClassification.CalculateReviewed` can consume already-approved line assignments only when their tenant, company and scope revision match a tenant-bound ledger snapshot with the exact approved account set and reporting window. Tests reject duplicate, foreign, out-of-scope and internal-transfer assignments. Missing approvals remain unclassified; this is not an approval store, workflow or automatic reversal classification. The local decision-history projector resolves already-authorized per-line corrections and withdrawals at an explicit recorded-time cutoff. It rejects incomplete or forked histories, does not infer reversal classifications, and has no approval or persistence authority. An integration check applies that review cutoff to real PostgreSQL ledger evidence: a correction changes the category without changing reconciled balances, and linked reversal lines stay unclassified without their own decisions. The cutoff governs reviews, not historical reconstruction of the ledger itself. The comparison reader accepts two ordered, nonoverlapping periods for the same company with identical sealed account membership, even if their scope revisions differ. It reads both periods at one review cutoff under one PostgreSQL repeatable-read snapshot. PostgreSQL integration fixtures verify that a decision committed between the two reads appears only on the next request, that historical review cutoffs leave ledger balances unchanged, and that differing, missing or foreign scopes are rejected. The Reviewed cash flow screen can display a second, earlier period with balances, separate gross receipts and payments, and selected-minus-earlier differences. It checks current company View permission before and after loading the pair; the existing API and legacy report are unchanged. The separate Reviewed cash flow screen shows this direct view for the selected company and date range. The internal accrual-basis reader obtains the existing posted P&amp;L and reviewed cash in the same PostgreSQL snapshot. A PostgreSQL fixture distinguishes uncollected revenue, accrued expense, borrowing and unclassified cash. The reader does not assign depreciation or working-capital adjustments, infer treatment from labels, or publish an indirect report. The legacy report is unchanged. FIN-CF-001 remains **Partial** pending indirect-method, comparison and dimension support, integrated review workflows, and complete acceptance coverage.

The indirect bridge evidence reader may load up to 100 exact, distinct posted income or expense line IDs from wholly noncash journals in the same company, period and snapshot. It reports the line's signed contribution to profit and the current account class. Mixed cash journals, non-P&L lines and missing or foreign IDs are refused. These facts neither infer a category from source labels nor constitute review approval; no adjustment is posted or applied to the report. Historical account class, durable classification, working-capital adjustments and final indirect presentation remain open.

The read-only bridge preview applies only exact, unchanged, explicitly selected evidence, reversing each selected line's signed profit contribution. It shows the remaining difference to classified operating cash and the two gross unclassified sides separately. A zero difference is not evidence of approval or completeness. No approved-adjustment writer, historical classification, working-capital calculation or published indirect statement is delivered by this preview.

New fixed-asset depreciation postings record a durable, company- and tenant-bound journal origin receipt in the posting transaction. Existing journals, including an identical generic journal returned by replay, do not acquire receipts. The bridge evidence reader surfaces the receipt for the posted debit expense leg only, under the same company, tenant, cash scope and ledger snapshot. An internal cursor-paged reader lists these receipt-backed debit lines in an exact published scope and period, without computing the entire statement. An exact-line lookup now rechecks the same discovery policy for a later review step; it rejects legacy lookalikes, counter-legs and foreign records. This is origin evidence only; it does not approve or apply any indirect cash-flow adjustment. A separate append-only store can hold an approval or rejection tied to an exact receipt, journal line and published scope. PostgreSQL rejects ineligible evidence and forked or duplicate reviews and records its own timestamp. An internal writer requires the stored depreciation-reviewer role and an active company approval grant, rechecks evidence in the same transaction, and records a separate audit receipt. Replaying an exact request requires current authority and reuses the original review. No role provisioning, public write endpoint or report integration is provided.

### Working-capital acceptance cases (not implemented)

The [pinned ERPNext cash-flow report](https://github.com/frappe/erpnext/blob/316a03a7b660b672b40f23c75c920128a924669e/erpnext/accounts/report/cash_flow/cash_flow.py)
treats receivables, payables and stock as separate operating rows. It sums
period-bounded posted credits less debits for each mapped account set. Merconiq
must establish equivalent historical evidence before applying those movements.
Current posting roles and caller-supplied journal source labels do not establish
provenance. Purchases also cross goods received not invoiced (GRNI): a receipt
posts inventory against GRNI, and the supplier invoice clears GRNI into payables.

New sales-invoice postings now retain an append-only receipt linking the invoice,
journal and original receivable account in the same tenant and company. Exact
retries do not add receipts, and historical invoices are not backfilled. A
disposable PostgreSQL migration test verifies that an empty downgrade is safe
and that a populated downgrade refuses to discard the receipt. This is source
evidence only, not an applied receivables adjustment.

New purchase-invoice postings likewise preserve the exact payable credit and
GRNI clearing debit account identities with the invoice and journal. They do
not prove the origin of the earlier goods receipt or a later payment and do not
apply an adjustment. The PostgreSQL tests use a posted receipt and invoice to
verify both legs, and verify retry, tenant filtering and populated downgrade
refusal.

New valued goods receipts also retain the exact inventory debit and GRNI
credit accounts with the goods receipt and journal. The source remains distinct
from the later supplier-invoice clearing event. No historical inference,
matching or working-capital adjustments are added by this write path.

Allocated supplier payments and customer receipts now record the posting-time
tender and settlement accounts as append-only journal evidence. Advances and
internal transfers do not acquire a settlement receipt. This is not approval or
classification of cash flows, evidence spanning older postings, or an adjustment
applied to the report.

Newly valued sales deliveries retain the original COGS debit and inventory
credit in append-only evidence bound to the posted delivery and journal.
Replays and zero-value deliveries add no new evidence; this does not
reconstruct earlier postings or alter the cash-flow report.

| Acceptance ID | Posted facts | Required result |
| --- | --- | --- |
| FIN-CF-001G | From zero, receive stock worth 60, invoice all of it from the supplier and pay 35. Deliver stock with cost 20, invoice the customer 120 and collect 70. Classify both external cash lines as operating. | Accrual profit 100; receivables increase 50, inventory increases 40, payables increase 25, and GRNI net change is zero. The indirect total is 35 and equals reviewed operating cash. Do not count the receipt and invoice as two liabilities. |
| FIN-CF-001H | Put the receipt and its matching supplier invoice in successive periods, with no payment. In the first period receive 60; in the second period clear all 60 into trade payables. | Period one shows inventory +60 and pending trade accrual +60; period two transfers that amount into payables. Each period has zero operating cash. A missing or unverified match remains visible and does not become a fabricated cash adjustment. |
| FIN-CF-001I | Include a later posted reversal, an unrelated financing or FX line, foreign-company evidence and a journal without verified origin. | Keep reversals in their own posted period. Do not infer trade origin from a matching account class, amount or description. Never pool tenants or companies; unsupported evidence remains unapplied and visibly unresolved. |

A passing test must use posted source documents and journals in real PostgreSQL,
then independently verify the authorized report against them. These cases are
acceptance criteria only; the current bridge applies approved depreciation, not
working-capital movements. The synthetic PostgreSQL case in
[CoreErpScenarioPostgreSqlTests](https://github.com/nirzaf/merconiq/blob/master/tests/Merconiq.Tests/Integration/CoreErpScenarioPostgreSqlTests.cs)
reconciles six distinct trade posting origins to their actual journal legs and
cross-checks the resulting movement against the ledger and profit. This verifies
posting evidence, not application of working capital in the authorized report.
The internal period reader pages exact-company retained origins without reading
current account roles. It flags reversals and conflicting evidence without
applying amounts, and does not expose a new endpoint.
An exact reversal detail read can verify the retained original and its swapped
journal legs without moving the reversal to the original date. It leaves
unverified or unsupported originals unapplied, and does not grant approval. A
PostgreSQL fixture proves that a balanced manual reversal without trade
provenance stays unresolved and that another company in the same tenant
cannot read the original company's reversal.

### Effective cash scope persistence

The ledger cash scope schema stores dated company-scoped revisions and explicit
account IDs. It starts empty, and does not backfill from current account roles or
connect the existing cash-flow report to those records. PostgreSQL binds revision
and account membership to the same tenant/company, rejects overlapping published
periods, requires a nonempty set that is sealed in one transaction, and prevents
editing or appending to a published revision. The migration refuses downgrade if
scope facts exist.

The internal publisher requires a current server-authenticated session, a
stored `CashScopePublisher` role, and an explicit active company `Approve` grant.
Tenant administrators cannot bypass that grant. Scope, memberships and audit
receipt commit together. Retries by the same currently authorized actor with the
same effective dates and account set return the existing sealed revision without
another receipt. No role provisioning, HTTP endpoint, report migration, or change
to the existing cash-flow output is provided by this slice.

### Durable cash classification history

The cash decision schema starts empty. A recorded decision belongs to one
published scope and one same-tenant, same-company journal line. PostgreSQL
rejects a noncash, out-of-period or wholly in-scope transfer line. Each line
in a scope has one original classification and at most one successor per
record. Corrections and withdrawals append facts; an already withdrawn
decision cannot be withdrawn again. PostgreSQL records the timestamp and
refuses edits, deletion or downgrade while recorded decisions exist.

The database retains attribution but does not decide whether an operator may
classify cash. No legacy backfill or automatic reversal classification is enabled.

The internal `CashDecisionService` records approved per-line decisions only for a
current, tenant-bound Identity user with the stored `CashLineClassifier` role and
the exact company's active approval grant. A durable request ID binds one
actor, company and command. An exact retry returns the original immutable
decision ID even after a correction; conflicting retries and stale predecessors
are refused. The decision and audit receipt commit together. Existing unkeyed
history is retained, and downgrade refuses to discard recorded request IDs.
This is not a public role, API, browser workflow or change to the cash-flow report.

The repository-level read combines a covering sealed scope, its cash accounts,
ledger lines, and recorded review history in one PostgreSQL repeatable-read
snapshot. It never selects today's account mappings as a fallback or classifies
an unkeyed legacy decision chain. Missing, withdrawn or unverified classifications
remain visible as gross unclassified receipts and payments. The review cutoff is
not a historical journal snapshot. The read-only company statements API exposes these totals to authorized viewers.
The existing report and browser workflow remain unchanged.

For future reviewer workflows, `ReadCashLineReviewEvidenceAsync` reads one exact posted line in a published scope and distinguishes an internal transfer from an unreviewed, classified, withdrawn, or legacy-history line. This internal lookup does not grant access, expose review notes, or provide a review screen or command.

The internal classifier preview checks the stored classifier role and exact-company approval grant before and after its evidence snapshot. A revocation observed after the read prevents evidence from being returned. This adds no reviewer screen, public endpoint, or role provisioning.

Internal reviewer selection reads authorized companies and their sealed periods
in bounded pages. Company choices use the same stored role and active company
approval grant as the writer and exclude inactive companies or memberships.
Period selection rechecks the company grant and excludes unpublished scopes.
Neither listing grants access, changes report output, or adds a browser screen.

Internal cash-line selection returns bounded pages of posted debit and credit
lines in the selected sealed cash scope and period. It rechecks the company
grant before returning the page. A listed line is evidence only: use the exact
line preview to distinguish an internal transfer or legacy history before
considering any decision. This does not add a public API or review screen.

The separate `/Finance/CashLineReview` workspace lets a current cash classifier
choose an authorized company, sealed period, and posted cash line. It shows
debit and credit separately, and names internal transfers, legacy histories,
and active classifications without exposing private reviewer notes. For an
unreviewed line, the classifier can select a category and reason, review the
exact submission, explicitly confirm, and see a durable decision receipt. A
retry reuses the same request ID and payload. If a classification appeared after
the preview, the original submission cannot replace it. For an actively
classified line, the reviewer can explicitly correct the category or withdraw
the classification. Both require a reason and confirmation against the exact
displayed predecessor. A competing decision makes that predecessor stale; the
workspace cannot overwrite it. A withdrawal leaves the posted cash amount
unchanged and unclassified in the reviewed report. Legacy histories, internal
transfers, and already withdrawn lines remain read-only in this workspace.
Role provisioning, indirect reporting and the legacy report are unchanged.


The Reviewed cash flow screen accepts an optional explicit UTC cutoff for the
recorded decisions. A blank value uses the current time. Invalid or future
timestamps are refused. A historical cutoff changes the selected review facts,
not the posted ledger, cash scope membership, or reconciled balances.
