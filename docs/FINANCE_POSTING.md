---
title: "Finance posting kernel"
---
# Finance posting kernel

**Status:** Implemented. Procurement, sales, payments, POS, fixed assets and expense claims post through
this kernel. Stock valuation records stay separate from journals and reconcile through the posting services.

The finance posting kernel turns Merconiq's chart-of-account configuration into an operational
general ledger. It commits immutable, balanced journals exactly once per business action, gated
by company fiscal periods, and answers statement and trial-balance reads from the posted ledger.

## What owns what

| Component | Location | Responsibility |
| --- | --- | --- |
| `JournalEntry`, `JournalLine` | `Merconiq.Core/Entities` | Posted, append-only general-ledger rows. The DbContext rejects updates and deletes; corrections are new journals, never edits. |
| `FiscalYear`, `FiscalPeriod` | `Merconiq.Core/Entities` | Company-owned posting-date gates. Closing is audited; reopening requires a recorded reason and a separate capability. Period 13 (`IsAdjustment`) is the year-end adjustment period. |
| `FiscalPeriodAccountLock` | `Merconiq.Core/Entities` | Per-period posting lock on one chart account. A locked account rejects every journal that touches it inside that period, reversals included. |
| `AccountPostingRole`, `CompanyAccountMapping` | `Merconiq.Core/Entities` | Named control-account roles mapped to company chart accounts by configuration. Roles: Inventory, GoodsReceivedNotInvoiced, AccountsPayable, AccountsReceivable, Bank, CashOnHand, CostOfGoodsSold, SalesRevenue, TaxPayable, Rounding, OpeningEquity, StockInTransit, CashOverShort, FixedAssets, AccumulatedDepreciation, DepreciationExpense, GainOnDisposal, LossOnDisposal, EmployeeExpensesPayable. |
| `JournalPostingRules` | `Merconiq.Core/Services` | Pure invariants: 2–500 lines, each line exactly one side positive, non-negative amounts already at the company currency scale, exact debit/credit equality, non-zero total, bounded source fields, and the deterministic request hash. |
| `JournalPostingService` | `Merconiq.Infrastructure/Services` | The posting transaction: validation → replay/conflict check → period gate (regular or adjustment) → account lock and account checks → journal number → commit. Also source-linked reversals and the ledger-backed trial balance. |
| `FiscalCalendarService` | `Merconiq.Infrastructure/Services` | Fiscal-year creation with monthly periods, close/reopen, the year-end adjustment period, and the open-period checks used inside the posting transaction. |
| `FiscalAccountLockService` | `Merconiq.Infrastructure/Services` | Applies and releases per-period account locks under the finance-period lock. |
| `AccountPostingPolicyService` | `Merconiq.Infrastructure/Services` | Resolves a role to an active, posting-capable account of the calling company. Posting adapters must use this instead of hard-coded or user-supplied control accounts. |
| `StatementRollupCalculator` | `Merconiq.Core/Services` | Pure hierarchy rollup for group accounts in the P&L and balance sheet. |

## Posting invariants

1. **Balanced and exact.** Sum of debits equals sum of credits exactly, at the company's declared
   currency scale (`Company.CurrencyScale`, default 2). Amounts must arrive pre-rounded; the kernel
   never rounds implicitly.
2. **Immutable.** Journal rows are append-only at the application layer (change-tracker guard) and
   carry account code/name snapshots so master-data edits never rewrite history.
3. **Exactly once per source action.** `(TenantId, CompanyId, SourceDocumentType, SourceDocumentId,
   SourceAction, SourceVersion)` is a database-unique key. A retry with the same payload replays the
   committed result (`Replayed = true`); a retry with a different payload is rejected with a conflict
   (the committed journal's `RequestHash` distinguishes the two). A request targeted at an adjustment
   period appends that target to its hash, so regular journals keep their committed hashes unchanged.
4. **Period-gated.** A journal dated on a day maps to the one regular open period that covers it. A
   journal explicitly targeted at the adjustment period must be dated on the fiscal year end and that
   period must be open. The gate runs inside the posting transaction under the same advisory-lock family
   (`finance-period:{companyId}`) as period close/reopen, so a close cannot race a posting.
5. **Company-scoped, unlocked accounts.** Every account must be company-owned, active, a posting
   (non-group) account, and not locked for the posting period. Cross-company, inactive or locked
   references fail before anything is written.
6. **Base currency only.** Journals post in the company's `BaseCurrency`.
7. **Atomic.** Journal, lines, audit rows and the document number allocation commit in one
   database transaction through the existing unit of work. A failure after the journal insert —
   including a failure in the audit phase — rolls back all effects.
8. **Reversals are journals.** `ReverseAsync` posts a new journal with swapped debit/credit lines
   that references the original (`ReversalOfJournalEntryId`) and carries a mandatory reason. A
   reversal inherits the original's adjustment-period target. Reversals cannot be reversed, and
   fixed-asset journals cannot be reversed generically (see below).
9. **Module journals key their replays.** Each adapter's journals use its own source document type, so
   a retry replays instead of posting twice. Fixed-asset and expense-claim journals are corrected through
   their own workflows, not through generic reversal.

## HTTP API

All routes are company-capability gated and versioned (`api/v1`):

| Endpoint | Capability | Behavior |
| --- | --- | --- |
| `GET /companies/{companyId}/fiscal-years` | `View` | Fiscal years with ordered periods, including `IsAdjustment`. |
| `POST /companies/{companyId}/fiscal-years` | `Administer` | Create a fiscal year and monthly periods; ranges may not overlap. |
| `POST /companies/{companyId}/fiscal-years/{fiscalYearId}/adjustment-period` | `Administer` | Create period 13 for the year; one per year, dated on the year end. |
| `POST /companies/{companyId}/fiscal-periods/{periodId}/close` | `Approve` | Close an open period. |
| `POST /companies/{companyId}/fiscal-periods/{periodId}/reopen` | `Administer` | Reopen with a mandatory reason (audited). |
| `GET /companies/{companyId}/fiscal-periods/{periodId}/account-locks` | `View` | Account lock rows for one period. |
| `POST /companies/{companyId}/fiscal-periods/{periodId}/account-locks` | `Approve` | Lock one posting account for the period with a reason. |
| `POST /companies/{companyId}/fiscal-periods/{periodId}/account-locks/{chartOfAccountId}/release` | `Administer` | Release a lock with a reason (audited). |
| `GET /companies/{companyId}/journals` | `View` | Paged journal headers, optional posting-date window. |
| `GET /companies/{companyId}/journals/{id}` | `View` | One journal with its lines. |
| `POST /companies/{companyId}/journals` | `Post` | Commit one journal for a named source action; optional `fiscalPeriodId` targets the adjustment period. Replays return `Replayed: true`. |
| `POST /companies/{companyId}/journals/{id}/reversals` | `Reverse` | Post one source-linked reversal. |
| `GET /companies/{companyId}/journals/trial-balance` | `View` | Ledger-backed trial balance; debits always equal credits. |
| `GET /companies/{companyId}/statements/profit-and-loss` | `View` | Income statement with group `rollups`. |
| `GET /companies/{companyId}/statements/balance-sheet` | `View` | Balance sheet with group `rollups`; must balance. |
| `GET/PUT /companies/{companyId}/account-posting-mappings` | `View` / `Administer` | Configure role-to-account mappings. |

Posting validation failures return `400` with the kernel's message; conflicting retries return
`409`.

## Journal numbers

Journal numbers come from the existing tenant-scoped document sequences with document type
`JournalEntry`, prefix `JV`, and period = posting year (for example `JV2026-000001`).

## Business documents wired to the ledger

| Document | Journal effect | Service |
| --- | --- | --- |
| Goods receipt (approved PO) | Dr Inventory / Cr GRNI, exact moving-average value booked to stock | `GoodsReceiptService` |
| Purchase invoice (matches receipt lines once) | Dr GRNI / Cr AP — GRNI clears to zero, payable recognized | `PurchaseInvoiceService` |
| Supplier payment (fully allocated) | Dr AP / Cr Bank or Cash | `PaymentService` |
| Customer receipt (fully allocated) | Dr Bank or Cash / Cr AR | `PaymentService` |
| Delivery (approved sales order) | Dr COGS / Cr Inventory at the exact issued moving-average value | `SalesService` |
| Sales invoice (matches delivery lines once) | Dr AR / Cr Sales revenue; blocked over a customer's credit limit unless a reviewer overrides it with a reason | `SalesService` |
| Supplier and sales credit notes | Dr AP / Cr Inventory; Dr Sales / Cr AR plus COGS reversal | `CreditNoteService` |
| POS checkout (open shift, mixed tenders) | Dr Cash/Bank per tender (card and bank transfer post to Bank) / Cr Sales revenue, plus exact COGS | `PosService` |
| POS refund (bounded by sold balance) | Dr Sales / Cr Cash, plus Dr Inventory / Cr COGS for restocked value | `PosService` |
| POS shift close variance | Dr or Cr Cash over/short against Cash on hand, once. A variance above the register's threshold is held and posts only when a reviewer approves it | `PosService`, `TillApprovalService` |
| Fixed asset capitalization | Dr Fixed assets at cost / Cr the chosen payment or payable account | `FixedAssetService` |
| Fixed asset monthly depreciation (per whole month, full-month convention) | Dr Depreciation expense / Cr Accumulated depreciation, keyed by asset and month so reruns replay | `FixedAssetService` |
| Fixed asset disposal | Dr proceeds, Dr accumulated depreciation, Dr loss / Cr cost, Cr gain; requires depreciation through the disposal date | `FixedAssetService` |
| Expense claim approval | Dr each expense account / Cr Employee expenses payable | `ExpenseClaimService` |
| Expense claim payment | Dr Employee expenses payable / Cr the chosen bank account | `ExpenseClaimService` |

Every document is immutable once posted, idempotent per `Idempotency-Key`/request key or source action,
gated by open fiscal periods and company base currency, and reserves account assignments through the
posting policy. Receipt, delivery, invoice and payment rows are append-only at the persistence layer.
Purchase-order approval, sales-order creation, CRM activity, and bank or card reconciliation never post.

## Reconciliation and reporting without postings

These read posted ledger lines or record reviewer decisions, and never write journals:

- **Bank statements:** a statement must foot before import; reviewers match statement lines to bank-account
  ledger lines one-to-one. The report shows adjusted bank and book balances and the difference.
- **Card settlements:** acquirer batches (gross, fee, net) are matched to card tenders, many-to-one, without
  exceeding the batch's gross. The report lists card tenders still awaiting settlement.
- **Statements:** P&L and balance sheet are projections; group rollups sum same-class leaves at any depth.
- **Receivables and payables aging:** open invoices less payment allocations, bucketed by days past due.
- **Customer credit exposure:** open invoices less allocations and posted sales credit notes.
- **POS receipts:** plain-text rendering of a committed sale, width-limited and control-character safe.

## Current constraints and extended posting paths

Whole-unit base stock and integral purchase factors still apply to the documented
stock path. Full-line invoice matching is distinct from advance payments:
`PaymentService` supports explicitly flagged unallocated party advances and
company-internal transfers between active posting accounts. An advance is not
an ordinary partially allocated payment. The receivables and payables reports
have separate allocation and open-balance rules.

The fixed-asset service uses straight-line whole-month depreciation. Do not
infer impairment, revaluation or custody-transfer support from the register.
Expense claims store the submitted claimant name; the separate employee
master in HR does not itself establish a claimant FK or identity binding.

Pricing and tax rules, FIFO layers, budgets, exchange rates and intercompany
data have separate implementations. None of those types guarantees the
capability applies to every posting path or has statutory/end-to-end approval.
See [Inventory valuation](INVENTORY_VALUATION.md) for the cost-path distinction
and the [parity dashboard](PARITY_DASHBOARD.md) for current limits.

<div class="callout" data-kind="warning">
  <p><strong>Warning:</strong> Do not treat the internal ledger cash reconciliation as a public classified statement. Posted cash lines can prove net movement and preserve separate gross legs, but the replacement report still needs audited classification, permissions and browser verification.</p>
</div>

## Acceptance evidence

PostgreSQL integration tests (opt-in via `RUN_POSTGRES_TESTS=true`) cover the kernel
(`FinancePostingPostgreSqlTests`), goods receipts (`GoodsReceiptPostgreSqlTests`), invoice/payment
(`PurchaseInvoicePaymentPostgreSqlTests`), order-to-cash (`SalesOrderToCashPostgreSqlTests`), period 13
(`AdjustmentPeriodPostgreSqlTests`), account locks (`FiscalAccountLocksPostgreSqlTests`), statement
rollups (`FinanceStatementRollupsPostgreSqlTests`), bank reconciliation (`BankReconciliationPostgreSqlTests`),
fixed assets (`FixedAssetPostgreSqlTests`), expense claims (`ExpenseClaimPostgreSqlTests`), CRM
(`CrmPipelinePostgreSqlTests`), and the POS receipt, card-settlement and till-approval cases in
`PosRetailPostgreSqlTests`. Pure invariants are covered in `tests/Merconiq.Tests/Core/Services/`, including
`JournalPostingRulesTests`, `JournalRequestHashCompatibilityTests`, `StatementRollupCalculatorTests`,
`FixedAssetDepreciationScheduleTests`, `BankReconciliationRulesTests`, `CardSettlementRulesTests`,
`CustomerCreditRulesTests`, `PosReceiptFormatterTests` and `ExpenseClaimRulesTests`.
The kernel suite covers balanced persistence with snapshots, unbalanced rejection with nothing persisted,
missing/closed-period rejection and authorized reopen, group/foreign-account rejection, idempotent replay,
conflicting-payload conflict, concurrent duplicate action producing exactly one journal, single source-linked
reversal with re-reversal blocked, independently calculated trial-balance fixture, append-only enforcement,
fault injection after the journal insert rolling back all effects, and tenant isolation.


## Reviewed cash flow

Open **Reviewed cash flow**, choose a company you can view, enter an inclusive date range, and select **Load report**. One published cash-account scope must cover the entire range. The screen shows opening and closing cash, net change, and separate receipts and payments for operating, investing, financing, and unclassified activity. It also lists internal cash transfers separately, outside net cash movement.

A report may include unclassified cash: the total still reconciles, but the category breakdown is not final. The screen uses review decisions recorded by the displayed UTC cutoff. This is not a reconstruction of the ledger as it existed at that time. This read-only screen does not publish a scope or approve a decision and does not replace the existing cash-flow estimate or provide an indirect statement.

The internal depreciation preview can compare accrual profit with classified operating cash. It applies only explicitly selected fixed-asset depreciation expense lines whose effective recorded decision is approval at the requested cutoff. It shows recorded rejections separately from unreviewed lines and refuses a decision whose source evidence is no longer eligible. The preview does not adjust working capital, infer other noncash activity, or expose a customer report.

Internal depreciation evidence discovery, preview, and review recording require the stored `DepreciationReviewApprover` role and explicit active `Approve` and `ReviewDepreciation` grants in that company. An approval grant in another company does not carry over the review permission. The generic tenant user role editor does not assign the separate review role.


## Depreciation evidence preview

Open **Depreciation evidence** with the dedicated reviewer role and explicit company approval and depreciation review grants. Choose an authorized company and inclusive reporting dates covered by one published cash-account scope. Select up to 50 posted lines, including across pages, and enter a UTC cutoff as `YYYY-MM-DD HH:MM:SS`.

The preview separates decisions applied at the cutoff, declined evidence and lines not yet reviewed at that cutoff. It shows net profit, the adjusted subtotal, classified operating cash, the difference and unclassified cash. It never records a decision or changes the report, and does not establish a complete reconciliation. If grants change or evidence is no longer eligible, refresh and select the evidence again.

The internal decision service distinguishes the current decision from a historical preview. It reads the exact posted line and its current decision in one snapshot, checks current reviewer authority before and after that read, and checks the predecessor again before recording a change. Use **Review line** for a separate decision: check the company, scope, journal, posted line and current decision, enter a reason, then prepare and explicitly confirm an approval or decline. An unconfirmed write can be retried with the identical request; if you reload instead, check the current decision before submitting another. The historical preview itself remains read-only and recording a decision never changes the posted journal.


On **Reviewed cash flow**, authorized depreciation reviewers can opt in to the **reviewed depreciation bridge** for a single company and period. It uses the same published cash scope, posting window, review cutoff and database snapshot as the direct cash totals. The bridge lists approved, declined and unreviewed eligible lines, adds back only approved depreciation, and flags legacy reversals separately. It is not an indirect cash-flow statement; working capital and other noncash adjustments remain unreconciled. Period comparison and the standard cash report do not expose these review totals.
