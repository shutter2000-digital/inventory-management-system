# IMS — UI/UX Design and Frontend Specification

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Implemented Gate 1 screens and company-informed release design\
**Canonical path:** `docs/design/ui-ux-design.md`  
**Design decision:** Use shadcn/ui with React, TypeScript, Vite and Tailwind CSS.  
**Authority:** [SRS](../requirements/SRS.md) · [Business rules](../requirements/business-rules.md) · [Roles and permissions](../requirements/roles-and-permissions.md) · [Use cases](../requirements/use-cases.md) · [System architecture](../architecture/system-architecture.md) · [Domain model](../architecture/domain-model.md) · [Database design](../architecture/database-design.md) · [REST API design](../architecture/api-design.md)

## 1. Purpose and design principles

IMS uses an English responsive web interface for desktop/laptop store work and mobile Director review. Keep quantities and units, approved allocations, verified evidence and exact action outcomes readable. Customer, website, purchasing, payment and accounting remain external. Offline and native mobile are outside scope.

Use shadcn/ui as the component foundation, not as a prebuilt business application. Keep copied component source in the repository, customize through shared semantic tokens, and compose feature-specific workflows around it. Use one application shell and one design system. Favor accessible native controls, dense but readable data tables, explicit units and direct actions over decorative charts or oversized cards. The approved design must remain usable with keyboard and mouse on typical office computers. A successful interaction is a committed business action, not merely a successful button click.

The [company register](../requirements/company-validation.md) records device/use context and pending role, print and workflow policies. Use independently fabricated examples. Existing business screens include Gate 1 catalogue, opening, receipt and stock reads. Job, approval extensions, reports and audit viewers below are release designs.

## 2. Frontend technology and component strategy

| Concern | Choice |
|---|---|
| Application | React + TypeScript (strict) + Vite SPA |
| UI primitives | shadcn/ui Radix Lyra, Mist and Lucide from preset `b7C9wSgHS` |
| Styling | Tailwind CSS and semantic CSS variables; consistent light theme; dark mode optional |
| Routing | React Router; protected nested route layouts |
| Data fetching | TanStack Query; server state, pagination, explicit invalidation |
| Tables | shadcn Table + TanStack Table; controlled server-side filtering/sorting/pagination |
| Forms | React Hook Form + Zod; use shadcn Field/Label/Input composition compatible with selected registry |
| API | Typed generated client from reviewed OpenAPI; `lib/api/client.ts` handles cookies, CSRF and Problem Details |
| Icons | Lucide; visible labels for important actions |
| Dates and quantities | `Intl` for presentation; exact decimal strings for quantity input and transport; exact arithmetic only for optional previews |
| Tests | Vitest, React Testing Library, Playwright; keyboard and accessibility verification |

Use the committed Radix component source and the pinned `shadcn` CLI from the existing Vite project. Keep `components.json`, theme, package manifest and lockfile in sync. Use the `@/` alias in TypeScript and Vite. Add only components required by the current feature and review registry changes before applying them. Use the Table primitive and TanStack Table with feature-owned column definitions. Reserve charts for optional trends. [Canonical design system](design-system.md)

### 2.1 Visual system

The canonical light theme uses Mist and locally bundled Noto Sans Variable. Use a 4 px spacing scale, semantic tokens, subdued borders and tabular numerals for quantities. Validate rendered contrast and keep status labels visible. Distinguish low stock, failed transactions, a pending stock baseline and confirmed zero availability. Company branding and staff validation remain open. [Theme, typography and component states](design-system.md)

| Semantic label | Presentation |
|---|---|
| Normal / committed / posted | Positive icon and explicit label |
| Low stock / pending review / unresolved waste | Warning icon and label |
| Rejected / blocked / invalid | Error or neutral terminal label appropriate to reason |
| Draft / cancelled / archived | Neutral badge with exact state |
| Uninitialized / threshold not configured | Neutral explanation, never fabricated quantity or green normal status |
| Outcome unknown | Persistent warning, operation ID and recovery action |

## 3. Information architecture and role-specific navigation

The route map describes frontend navigation. IMS-010 implements session entry at `/`, public sign-in at `/login`, password change at `/app/change-password`, the authenticated workspace at `/app` and account summary at `/app/account`. Recovery remains a planned route subject to the approved one-time enrollment or reset contract. The password-change route uses the standalone authentication layout. The account menu provides account summary, password change and sign-out. Resolve authority through `/auth/me` before showing protected content. Business destinations below remain planned.

```mermaid
flowchart TD
    L[Login / recovery] --> S[Session bootstrap]
    S --> P{Password change required?}
    P -->|Yes| C[Change password and sign in again]
    P -->|No| A[Permission-aware application shell]
    A --> D[Dashboard]
    A --> I[Inventory]
    I --> B[Stock balances]
    I --> H[Movements and stock posting]
    I --> M[Materials and catalogue]
    A --> J[Jobs and reservations]
    A --> U[Suppliers]
    A --> R[Reconciliation and opening stock]
    A --> T[Reports and business audit]
    A --> X[Account administration and security audit]
```

| Navigation group / destination | Frontend route | Required capability (API also enforces resource scope) |
|---|---|---|
| Overview | `/app/dashboard` | `reports.read` |
| Stock balances | `/app/inventory/balances` | `stock.balance.read` AND `materials.read` |
| Stock movements | `/app/inventory/movements` | `stock.movements.read` |
| Materials | `/app/materials` | `materials.read`; restricted view for operational-only account |
| Categories and units | `/app/catalogue` | `catalogue.configure` |
| Jobs | `/app/jobs` | `jobs.read` |
| Suppliers | `/app/suppliers` | `suppliers.read` |
| Counts | `/app/reconciliation/counts` | `counts.read` |
| Adjustments | `/app/reconciliation/adjustments` | `adjustments.read` |
| Corrections (proposed) | `/app/reconciliation/corrections` | Scoped requester or independent review capability and authorized sources |
| Opening stock | `/app/opening-stock` | `opening.prepare` OR `opening.approve` |
| Reports | `/app/reports` | `reports.read` |
| Business audit | `/app/audit/business` | `audit.business.read` |
| Users and roles | `/app/admin/users` | `users.read` |
| Security audit | `/app/audit/security` | `audit.security.read` |

Gate 1 receipt, balance, history and opening navigation use the implemented capabilities. Future issue/return, write-off request and decision, post-issue waste and job exception screens use separate reviewed grants and resource scope. Restricted action context does not confer general movement history, supplier records or reports.

| Company responsibility | Target navigation and actions |
|---|---|
| Management Approver | Authorized stock, contacts and reports plus independent opening/count decisions and applicable write-off/waste approval. Dedicated mobile review and scoped business audit. |
| Factory Manager | Catalogue/suppliers and contacts, reports, routine posting, preparation, BOM sign-off, priority and reallocation. Business audit remains under review. |
| Authorized Storekeeper / designated Assistant Manager | Routine receipt/issue and only delegated opening, return or maintenance. Use minimal supplier selection and scoped operation result/recovery. No implicit report, priority or approval grant. |
| Production / Site Supervisor | Restricted active-stock availability and selected job allocations. No supplier, full movements, posting, audit or reports. Exact job/field scope awaits review. |
| System Administrator | Named account management and separately scoped security audit. Separate authorization required for any business role. |

The [Gate 1 bundle matrix](../requirements/roles-and-permissions.md#4-permission-catalogue-and-role-matrix) records exact current roles. Staff Viewer is broad read-only, while Operational Viewer supplies active availability. Company Supervisor scope needs a restricted job projection. Drive navigation from live effective grants and server-authorized DTO shapes. Deny direct URL and unsupported actions appropriately. On sign-out, revocation or account switching, clear prior protected data and pending form context and scope operation recovery to the authenticated actor.

## 4. Application shell and layout

Use shadcn `SidebarProvider`, `Sidebar` and `SidebarInset` (adapt to selected preset). Sidebar grouped into Overview, Operations, Control, Reporting and Administration, with empty groups omitted. Desktop sidebar around 240px, collapsible to icon rail; use tooltip and accessible names. On narrower viewports use a sheet/menu. Top bar includes sidebar trigger, breadcrumb, identity menu; avoid global search unless a scoped endpoint is actually defined. Use a page header with title, description, contextual primary action and optional secondary actions. Main content scrolls with sticky table header where useful; avoid nested scrolling except table overflow. Footer is unnecessary for ordinary operational pages. If a dashboard is wide, use responsive 2–4 column stat cards rather than charts filling the screen. Target Chrome and Edge on common desktop sizes (proposed 1280x720 and 1440x900), verify 1024px and narrow layouts for graceful reflow. Use a narrow review layout for mobile Director approvals. Keep evidence, quantity/unit, request actor and approve/reject controls available with readable reflow, touch targets and focus.

### 4.1 Low-fidelity dashboard wireframe (synthetic)

```text
+----------------------+-----------------------------------------------------+
| Shutter 2000 Plus    | Overview / Dashboard               [Account menu]  |
| Inventory Management | Dashboard                                           |
|                      | Stock and material readiness     [Refresh]           |
| Overview             | [Active items] [Low stock] [Uninitialized] [Jobs*]  |
|  Dashboard           |                                                     |
| Operations          | Low stock                        [View balances]    |
|  Stock balances     | Code       Material       Available     Unit        |
|  Movements          | MTR-001    Motor          2             pcs         |
|  Materials          | SLT-001    Slat           7.250         m           |
|  Jobs               |                                                     |
|  Suppliers          | Recent movements              [View movements]     |
| Control             | Time      Type      Material      Delta      Ref    |
|  Reconciliation     |                                                     |
|  Opening stock      | Job material shortages             [View jobs]       |
| Reporting           | Job ref    Material     Unallocated     Shortage    |
|  Reports            |                                                     |
+----------------------+-----------------------------------------------------+
```

*Show only summary values supplied by `GET /dashboard`; if a count of affected jobs is unavailable, omit it or label bounded list count explicitly. No fabricated totals.* Quick actions (Receive stock, Issue stock, New job, Record count) are conditional on exact permissions. Display freshness/as-of and distinguish a stale cached view from current data. No global total of pieces plus meters plus litres.

### 4.2 Stock balance wireframe (synthetic)

```text
Stock balances                                           [Refresh]
Search materials...   [Category v] [Stock status v] [Active v] [Clear]
As of: 01 Dec 2026, 10:00 (Sri Lanka)                     [Receive stock]*
+----------+----------------+------+---------+----------+-----------+---------+
| Code     | Material       | Unit | On hand | Reserved | Available | Status  |
| MTR-001  | Roller motor   | pcs  | 10      | 3        | 7         | Normal  |
| SLT-001  | Slat           | m    | 7.250   | 0        | 7.250     | Low     |
| PNT-001  | Paint          | L    | —       | —        | —         | Pending |
+----------+----------------+------+---------+----------+-----------+---------+
Showing 1–3 of 3                                             [Prev] [Next]
```

*Receive stock button visible only to authorized operator. Pending means opening stock not established; display explanatory badge, not zero.* Detail link permitted for authorized material view. Operational Viewer variant excludes movement links, supplier/contact data, job context, revision values and exports.

## 5. Screen specification and API traceability

API routes below are relative to `/api/v1`. [Generated OpenAPI](../architecture/openapi.json) identifies implemented routes. Planned routes and scopes follow the [API design](../architecture/api-design.md). List screens expose supported filters and scoped detail plus loading, empty and error states.

| ID | Screen and priority | Core content and interaction | API / trace |
|---|---|---|---|
| UI-01 | Login, recovery, password change (M) | Named account sign-in, generic errors, secure enrollment/reset completion, forced change before business navigation | `/auth/csrf`, `/auth/login`, `/auth/me`, `/auth/logout`, `/auth/change-password`, `/auth/complete-recovery`; UC-07/08 |
| UI-02 | Dashboard (M) | Scoped item counts, low stock, recent movements and actionable shortage list; refresh; role-specific actions | GET `/dashboard`; FR-RPT-01 |
| UI-03 | Stock balance and restricted lookup (M) | Scoped H/R/A with threshold/opening status, or approved active code/name/unit/available lookup | Stock balances/lookup and future Supervisor projection, UC-06 |
| UI-04 | Material list, detail and form (M) | Code/name/category/base unit/precision/threshold/notes; archive confirmation, version check; no editable balance | `/materials`, `/materials/{id}`, archive command; FR-MAT-01–04 |
| UI-05 | Categories and units (M) | Approved codes/names, unit symbol and precision; immutable historical meaning, controlled archive | `/categories`, `/units`, respective write/archive routes; FR-ADM-01 |
| UI-06 | Supplier list and form (M) | Code/name/approved contacts, notes, archive; restricted fields | `/suppliers`, detail/update/archive; FR-SUP-01 |
| UI-07 | Receipt posting (M) | Verified usable quantities, applicable supplier or emergency reason, delivery reference, review and recovery. Plan scoped duplicate/date feedback | POST `/stock/receipts`, UC-01 and Q-08/12 |
| UI-08 | Issue posting (M) | Active job/requirement/reservation or approved non-job purpose, exact allocations and quantity | POST `/stock/issues`; UC-03 |
| UI-09 | Returns and waste (M) | Source issue and disposition capacity, separate write-off request/review, reason and applicable approvals | Proposed disposition/write-off workflows, UC-04 and Q-06 |
| UI-10 | Movement history and details (M) | Date/material/type/job/supplier filters, signed delta, posting/reference/actor; no edit/delete | GET `/stock/movements`, `/stock/postings/{id}`; FR-STK-04/07 |
| UI-11 | Job list/create/detail (M) | External job reference, short title, original approved BOM, later versions and material readiness, with restricted Supervisor projection | Proposed jobs and sign-off workflow, UC-10 |
| UI-12 | Initial allocation, reserve and release (M) | Review immediate partial reservation, per-line shortages, available quantity, explicit priority and release reason | Proposed job reservations and activation, UC-02 |
| UI-13 | Job completion or cancellation (M) | Installation/handover evidence or cancellation reason, reconcile explicit issues/waste and release unused reservation | Proposed completion/cancel, UC-11 |
| UI-14 | Physical count (M) | Start count with server physicalVersion, observed quantity, discrepancy and recount guidance | `/stock/balances/{materialId}`, `/stock/counts`; UC-05 |
| UI-15 | Adjustment queue/detail (M) | Pending/posted/rejected, observation, requester, independent decision, posting reference | `/stock/adjustments`, detail/approve/reject; UC-05 |
| UI-16 | Correction queue/detail (M, constrained) | Original target, amount, reason, supported compensation and review; no arbitrary reversal | `/stock/corrections`, detail/approve/reject; UC-13 |
| UI-17 | Manual opening (M) | Category batch, signed count-sheet reference, independent mobile Director review, separate dates and verified zero | Opening batches and decisions, UC-12 |
| UI-18 | Reports (M, format priority pending) | Eight authorized Q-09 areas, current/range first, explicit historical basis, scoped output if selected | Proposed reports, UC-14 and Q-09 |
| UI-19 | User and role administration (M) | Account metadata, create/activate/deactivate, role bundles and recovery initiation | `/users`, detail/status/roles/password-reset, `/roles`; UC-07 |
| UI-20 | Audit viewers (M) | Business and security events in separate authorized routes; typed redacted detail, actor/action/time filters | `/audit/business`, `/audit/security`; UC-14 |
| UI-21 | Import preview (S) | CSV upload, row/field errors, validation preview, create catalogue or prepare opening draft; no silent merge | `/imports/opening/preview`, `/imports/catalogue/preview`, `/imports/catalogue/commit`; FR-IMP-02 |
| UI-22 | Operation recovery (M, contextual) | Unknown outcome warning, check status, retry identical request, review committed result | GET `/operations/{clientOperationId}`; BR-15, NFR-09 |
| UI-23 | Bound job decision (conditional M) | Review exact requirement reduction, exceptional closure, replacement or overrun with quantity, revision, authority and reason | Proposed IMS-028/030 request and decision, API-D06 |

Enable UI-23 and write-off/waste decisions only after reviewed request persistence and scoped read/decision contracts. Show the exact evidence, affected job/material and approver role. Keep unsupported variants unavailable and retain useful routine flows.

## 6. Core operational interaction patterns

### 6.1 Receipt and issue forms

Use full pages for multi-line posting, not small modals. Use a two-stage editable form and review summary on the same page; the user can return to edit before submission. Simple master-data changes may use a dialog or sheet if focus and error handling are clear. Proposed layout:

```text
Receive stock
Supplier [Select approved supplier]   Delivery reference [__________]
Business date: 01 Dec 2026 (server current date)      Notes [________]

Lines
#   Material (search code/name)       Unit     Quantity     Action
1   MTR-001 / Roller motor            pcs      [10     ]    [Remove]
2   SLT-001 / Slat                    m        [7.25   ]    [Remove]
[+ Add line]                 All quantities in approved base units

Review summary: 2 material lines · atomic posting · no unlike-unit total
[Cancel]                                            [Review receipt]
```

Show reviewed supplier, reference, date, exact unit and only usable received quantities. Require established materials and a written reason for a genuine supplier-less emergency. Staff convert before posting. On narrow Storekeeper grants use only authorized supplier options and own operation evidence. Enforce exact decimal strings, per-material precision, stable line order and current 100-line/128 KiB limits. For new operations implement scoped duplicate feedback after Q-08 review. Keep current Colombo date default and validation until Q-12. A later approved date flow shows effective date and reason independently of recorded and approval times. Existing uncertain outcomes use original operation recovery.

The issue screen supports reserved job, unreserved job and approved internal-purpose lines in the same ordered posting. Select an active job and approved requirement for a job line. Reserved lines name each applicable reservation and confirm its exact quantity and version. Unreserved job lines display unallocated demand and free stock independently. Internal issues capture a meaningful purpose and work with the applicable stock grants alone. Confirmation displays the reviewed sources, quantities and optional posting evidence. The original result shows committed lines, consumed events and balances alongside links to current history. [Stock issues ADR](../adr/021-source-aware-stock-issues.md)

### 6.2 Returns, waste and corrections

Find the original committed issue by material, effective date or an authorized job. Dispositions show the original unit, issued quantity, returned quantity, recorded waste and current capacity. Staff record a reason and confirm physical suitability for each exact return. The 1.00 m remnant guidance applies to fit and condition checks for rails, bars and slats. A capacity conflict retains the entered evidence for another review. An archived or incompatible source is referred to the Factory Manager. [Reusable returns ADR](../adr/023-reusable-returns-and-issue-dispositions.md)

IMS-022 enables the conservative write-off and post-issue waste APIs. Existing issue history displays approved waste and the reduced return capacity. Job readiness shows net issued and recorded waste separately, with the applicable settlement blocker. The dedicated request, review and history screens follow in IMS-031. A controlled write-off review shows exact proposed stock effects and directs an authorized user to the separate allocation workflow when necessary. [Implementation and UI handoff](../testing/ims-022-waste-writeoff.md)

### IMS-031 controlled request and decision handoff

Develop these screens after the corresponding policies and APIs are reviewed. Use the existing shadcn/Radix shell, permission-aware navigation, record pickers, labeled fields, cards and tables. Page the user’s scoped queue with pending, posted and rejected states. Authorize the direct routes and queries on the server for each named requester or reviewer. Use material codes, units, job card and evidence references, named staff labels when disclosed and **Staff member** when a name is unavailable.

| Review surface | Staff interaction |
| --- | --- |
| In-stock damage | From an authorized material, record exact damaged quantity, reason and verification evidence. Review current on hand, reserved and available alongside the intended deduction. Show which quantity competes with protected allocations, and link to ordinary allocation workflows only for staff who can perform them. After a change, the Director can reject outdated evidence and ask for a fresh request. |
| Original-issue waste | Select an authorized eligible issue. Show issued quantity, effective reusable returns, recorded waste, source capacity and linked job. Review the exact waste and its effect on source capacity and readiness. Keep the verified-return form separate. |
| Correction | Pick one supported typed target per line and show its original event, independently derived effect, remaining capacity, dependent records and any reviewed reservation treatment. Expose choices only for approved variants. Show a clear blocked state when a later commitment prevents correction. Link authorized physical reconciliation when appropriate. |
| Bound job effects | Distinguish replacement against verified waste, additional consumption on existing scope, a genuine approved BOM revision, and exceptional closure. Compare the immutable first BOM, current revision, exact quantities and reservation effects. For closure show each reviewed obligation, verified installed or retained quantity, waste and authorized approval evidence. Prompt for independent confirmation after operational evidence is entered. |

The review detail presents the original submitted basis, current authorized observations and exact changes to physical stock, reservations, available stock, requirements and history. Use an accessible `AlertDialog` for approval and rejection, with visible reason, separate action text, unambiguous cancel control, keyboard focus return and a responsive summary on mobile. A stale approval leaves immutable evidence visible, with clear conflict feedback and rejection under permitted authority. A replacement request starts with fresh evidence and a new confirmation.

After commit, show the original posting, disclosure-scoped operation references and closure/decision evidence. Show refreshed stock, readiness and history separately through current authorized queries. Keep the existing actor-scoped query keys and business-operation store. For uncertainty preserve the exact key and payload in memory, verify status under the original actor and allow unchanged replay only when authorized. Surface **Copy operation reference** for support. Keep UUIDs, opaque versions and approval tokens out of ordinary labels and error messages. [Proposed HTTP and access contracts](../architecture/exception-correction-proposal.md) · [Component, browser and database verification](../testing/ims-028-acceptance-design.md)

### 6.3 Jobs and material allocation

Find jobs by external reference or title and filter by lifecycle. Job details show the current draft or approved requirements in their recorded units. First and current approval links open one recorded revision on demand, with actor, timestamp, reason and external sign-off when supplied. Draft editors can add or change one positive requirement with a reason. New material selection requires separate catalogue access. The restricted Supervisor projection awaits Q-03 review.

The read-only preview displays required, free, proposed and short quantities by material, with pending opening, inactive material, actor permission and plan eligibility. Verified zero is an explicit quantity. The shadcn AlertDialog confirms the exact server plan and versions with a required activation reason and optional external sign-off. A stale plan refreshes while retaining evidence for renewed confirmation. [Confirmed activation ADR](../adr/022-confirmed-job-activation-and-sign-off.md)

Reservations show approved material commitments and a filtered, paged list of reservations. Staff can expand one reservation’s attributed event history. Each reserve or release reviews one exact quantity. Reallocation also shows both jobs, the source remainder and the destination’s unallocated demand, then sends a single atomic command. A conflict leaves inputs available for comparison with refreshed records. An uncertain response keeps its original operation for status lookup or same-key replay. [Reservation ADR](../adr/020-stock-reservations-and-activation-gate.md)

Readiness displays server coverage and net issuance separately, with free stock and coverable shortages only when disclosed. Drafts have no approved readiness lines. Terminal jobs show current history alongside the quantities, reason and attestations recorded at closure. Ordinary closure uses separate completion and cancellation confirmations. Capture actual supervisor evidence and three affirmative attestations for completion. Cancellation can follow a full verified return to zero net issued and also applies to unapproved drafts. Review all outstanding reservations before they are released at closure. Q-06 and IMS-028 govern waste and exceptional handling. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

### 6.4 Count and independent approval

```mermaid
flowchart TD
    A[Open balance and capture physical version] --> B[Perform physical count]
    B --> C[Record observation]
    C --> D{Physical version current?}
    D -->|No| E[Explain stale evidence and recount]
    D -->|Yes| F[Show server-derived difference]
    F --> G{Difference nonzero?}
    G -->|No| H[Observation saved]
    G -->|Yes| I[Request adjustment with reason]
    I --> J[Pending independent review]
    J --> K{Reviewer eligible and evidence valid?}
    K -->|No| L[Block approval or reconcile/recount]
    K -->|Yes| M{Decision}
    M -->|Reject| N[Rejected; no balance change]
    M -->|Approve| O[Committed posting and audit reference]
```

IMS-031 increment A implements this flow with the existing shadcn components. The operator selects an authorized material with approved opening, coordinates activity, and begins the physical observation. The screen captures the current physical version and keeps it fixed through entry and confirmation. An intervening physical change requires a fresh observation and a new quantity, even when on-hand stock is numerically equal. Zero and below-reserved observations are valid. Count evidence shows the server’s expected and observed quantities and signed difference. A nonzero discrepancy can be used to request an adjustment under the corresponding grants.

The adjustment queue defaults to awaiting approval and also supports posted and rejected history. Adjustment detail keeps recorded quantities, reasons and decision evidence distinct from separately authorized current H/R/A. The underlying count read supplies the observation timestamp and observer when permitted. Current catalogue labels and posting links use their own grants. A pending request offers a reasoned decision to an authorized reviewer distinct from the persisted requester. The mobile confirmation preserves the exact reviewed request version. A reservation conflict points authorized staff to job evidence for resolution. Approval of a current count may proceed after a separate release. An independent reviewer can reject an outdated request. [Routes and staff guidance](../../frontend/README.md#counts-and-adjustments-ims-031-increment-a) · [Verification and screenshots](../testing/ims-031-reconciliation.md)

### 6.5 Opening stock and migration

Use mandatory manual category batches and optional validated draft import. Show signed count-sheet references, observation date, approved effective date and actual recording distinctly. Show Pending versus verified zero. A distinct Director can review and approve from a phone with accessible totals, actor, evidence, per-line quantities, conflicts and confirmation. Approval is atomic for a batch. Warn about the current 100-line/128 KiB limits and guide explicit split batches with separate evidence.

## 7. Common interaction and error contract

| State | Required UI behavior |
|---|---|
| Loading | Skeleton matching layout; no fake zero quantities; disable unavailable actions |
| Empty catalogue / list | Explain no records yet; creation link only if granted |
| No filtered results | Show active filters and Clear filters action |
| Background refresh | Preserve last authorized data with refreshing/stale indicator and timestamp |
| Validation 400/422 | Persistent field/line errors and summary; focus first invalid control; preserve safe draft |
| 401 | Stop protected requests, clear sensitive queries, sign in; never automatically repeat a mutation |
| 403 | Explain lack of access or self-approval restriction; clear data no longer allowed |
| 404 | Missing or unavailable resource; safe navigation; operation lookup absence does not prove failure |
| 409 stale version | Preserve edits for explicit comparison, refresh authorized state and review again; never overwrite blindly |
| 409 stock conflict | Display safe current balance/capacity if supplied, revise request; no automatic quantity reduction |
| 429 | Respect Retry-After; disable repetitive submit and retain same operation key |
| Network loss / 500 / 503 during mutation | Unknown outcome panel; keep identical envelope for recovery, not fresh-key retry |
| Committed | Persistent receipt/result, success toast supplementary, refetch affected authorized queries |

Use stable Problem Details `code` and field `path` (not English message parsing). Map traceId to support details without revealing internals. `sonner` is supplementary for transient success/feedback; critical failure, approval blockers and unknown outcomes remain visible inline. A keyboard user must not miss the only error because a toast disappears. Confirm destructive or terminal actions using AlertDialog; distinguish canceling the dialog from cancelling a job. Use explicit action labels, e.g., `Post issue`, `Approve adjustment`, `Archive material`. Unsaved form guard for accidental navigation with no secrets persisted. Avoid confirmation on every ordinary input.

### 7.1 Mutation recovery state machine

```mermaid
stateDiagram-v2
    [*] --> Editing
    Editing --> Review: Valid draft
    Review --> Editing: Revise before sending
    Review --> Submitting: Create key and immutable request envelope
    Submitting --> Committed: Authorized success response
    Submitting --> Rejected: Definitive validation or conflict
    Submitting --> Unknown: Timeout or ambiguous response
    Unknown --> Unknown: Check status not found or inaccessible
    Unknown --> Submitting: Explicit retry same key and payload
    Unknown --> Committed: Authorized status confirms commit
    Rejected --> Editing: Review current state and resolve
    Committed --> [*]: Refetch and show result
```

All non-credential mutations requiring idempotency use a UUID generated once per deliberate operation; lock submit while in flight. Keep exact submitted payload and key in memory through unknown state. Persist only approved session-scoped recovery metadata (operation ID/action/actor scope), not confidential payload, passwords or recovery tokens. Do not retry with new UUID merely because response lost. `GET /operations/{clientOperationId}` confirms committed state and permitted references; 404 does not prove failed, possibly in flight/not visible. If payload unavailable after reload, investigate scoped history and operation reference with authorized staff before submitting again. No retry under another user. After definitive rejection and reviewed revised action, use new key; do not reuse key with changed content. Credential operations are separate: reload session/account after ambiguous result; do not auto-replay. A committed status may lack complete original result; fetch permitted references or refresh, not reconstruct as if known. Clear sensitive cache on logout or permission changes while retaining only safe recovery guidance. Never use optimistic stock updates or offline queueing.

## 8. Lists, forms and reusable components

Use URL query state for safe non-sensitive filters, controlled TanStack Table manual pagination/sorting/filtering and API allowlists. Default page 25, max 100 per API; reset page on filter changes. Debounce search about 300ms (proposal) and cancel stale queries; search code/name with API-supported fields only. Dates use inclusive business dates, clearly label current vs as-of report; bounded report windows per API. Keep table semantics and accessible row actions; avoid making entire row a click target with nested interactive controls. Units next to quantities; right align numeric columns. No client-side totals over unlike units or only loaded page masquerading as full report. Export only for `reports.export` AND `reports.read`, when implemented, same scoped filters, server-generated CSV. Never export hidden unauthorized fields.

| Shared component | shadcn foundation | Responsibility |
|---|---|---|
| AppShell, AppSidebar, PageHeader | Sidebar, Breadcrumb, Button, DropdownMenu | Navigation, session menu and page actions |
| DataTable, TableToolbar, TablePagination | Table, Input, Select, Pagination | Common list states, server query controls; feature columns |
| QuantityField, MaterialPicker, JobRequirementPicker | Input, Label/Field, Popover, Command/Combobox | Exact string quantities and authorized lookup; no invented unit conversions |
| StockQuantitySummary, StatusBadge | Card, Badge, Tooltip | Explicit H/R/A, units and semantic state |
| PostingLinesEditor, PostingReview | Table, Field, Button, Card | Multi-line forms and explicit posting review |
| PermissionGate, ProtectedRoute | Application-owned components | UI visibility only, session capability handling |
| ConfirmActionDialog | AlertDialog | Terminal or exceptional action review |
| ApprovalDetail, EvidenceSummary | Card, Badge, Separator, Alert | Independent decision context and safe evidence |
| FormErrorSummary, EmptyState, QueryError | Alert, Skeleton, Button | Accessible validation, loading and retry feedback |
| OperationRecoveryPanel | Alert, Button, Card | Persistent unknown-state handling and operation reference |
| ReportBasis, DateRangeFilter | Field, Input, Select; optional Calendar | Clear report basis and inclusive date filters |

IMS-013 uses `InventoryTable` and `useListFilters` for catalogue lists. The server supplies page totals and order. The table scroll region has its own keyboard focus, and filter values that can contain private text stay out of URLs. Category and base unit pickers search active records by code and name. The material detail states whether the opening baseline is pending or established. The operational lookup shows only code, name and unit. Supplier summaries omit contact fields and notes when the current staff grants exclude that projection. [Catalogue route and permission guide](../../frontend/README.md#materials-categories-units-and-suppliers)

Keep shared UI primitives in `components/ui` and workflow components with their feature. Preserve accessible names, persistent labels, keyboard focus and status announcements. Test keyboard, zoom, reflow, contrast and actual company hardware. Use English and unambiguous Colombo business dates, with exact quantity strings for decisions.

## 9. Frontend source organization

```text
frontend/
  components.json
  src/
    app/
      router.tsx
      providers.tsx
      layouts/          # AppShell, auth layout, route/error boundaries
    components/
      ui/               # shadcn registry components
      shared/           # PageHeader, DataTable, errors, confirmation
      inventory/        # QuantityField, StockQuantitySummary (cross-feature)
    features/
      auth/
      dashboard/
      materials/
      suppliers/
      stock-movements/
      jobs/
      reconciliation/
      opening/
      reporting/
      users/
      audit/
    lib/
      api/
        generated/      # generated contracts; do not hand-edit
        client.ts
        operation-keys.ts
      auth/             # capability predicates, session handling
      query/            # query keys and invalidation helpers
      quantity/         # exact string validation/formatting
      dates/
    index.css          # shared semantic theme tokens
  tests/
```

Within each feature use pages, components, hooks, queries/mutations, schemas and tests when justified by size. Avoid redundant barrel files and custom framework abstractions. Use route-level lazy loading as appropriate. Feature form schemas validate UI input and align with generated DTO types, but must not become competing business authority. Central fetch wrapper uses same-origin cookies, CSRF bootstrap/refresh, status/code parsing and safe redaction. Use memory-only form state; do not store account credentials, bearer tokens or sensitive stock payloads in localStorage. Query keys include user/session scope as needed; cancel in-flight requests on account change, clear sensitive data before new session. Invalidate affected queries after committed mutation: balances/material details, history, job/readiness/reservations, opening/count/approval queues, dashboard/report as applicable. Use safe GET retries and explicit mutation recovery. Do not fetch forbidden data and hide via CSS. Avoid WebSocket/polling by default; explicit refresh and modest approved polling on shared stock views if needed. Use generated OpenAPI for implemented routes and synthetic mocks for planned screens. Replace mocks when the corresponding approved contract ships.

## 10. Delivery sequence and acceptance

Gate 1 already supplied login, catalogue, opening, receipt and scoped stock screens. Retest affected paths when roles or receipt rules change. Implement draft/revision review followed by Gate 2 activation/partial allocation, issue, return, approved waste and closure screens. Then add controlled approvals, role-specific reports/audit and agreed exports. Verify real phone approval, shared-device sign-out and training before go-live.

| Test | Planned verification (not executed) | Trace |
|---|---|---|
| UX-T01 | Login failure generic; forced change prevents business routes; sign out clears data | UC-08, API-T01/02 |
| UX-T02 | Each role sees only authorized navigation/actions; direct URL denied correctly | RBAC matrix, API-T03/04 |
| UX-T03 | OV stock view has only allowed fields and no report or job links | RBAC-T09 |
| UX-T04 | Material precision validation: pieces reject fraction; length/volume preserve exact strings | FR-MAT-02, API-T08 |
| UX-T05 | Opening pending distinguished from zero and blocks normal posting | UC-12, API-T18 |
| UX-T06 | Multi-line receipt review maps line errors correctly, no partial-success UI | UC-01, FR-STK-08 |
| UX-T07 | Reserved issue of 2 from H10/R3 displays committed H8/R1/A7 and refetches | UC-03, API-T10 |
| UX-T08 | Return increases stock; post-issue waste does not double deduct; source capacity shown | UC-04, API-T11 |
| UX-T09 | Concurrent stock conflict displays refresh/revise, never silently clamps or overwrites | NFR-02, API-T09 |
| UX-T10 | Job draft/active/terminal actions match state; closure releases remaining reservations | UC-10/11, API-T16 |
| UX-T11 | Count captures original physical version; stale count requires recount even after refresh | UC-05, API-T13 |
| UX-T12 | Self-approval unavailable and denied server-side; independent reviewer sees evidence | RBAC-T05–08, API-T14 |
| UX-T13 | Below-reserved adjustment shows allocation conflict; no silent release | API-T15 |
| UX-T14 | Correction preserves original history and does not offer unsupported reversal | UC-13, API-T17 |
| UX-T15 | Zero opening accepted; sign-off review and duplicate establishment error explicit | UC-12, API-T18 |
| UX-T16 | Timeout after commit, same-key retry/status recovery does not duplicate movement; 404 not treated as failure | API-T05–07, NFR-09 |
| UX-T17 | Role/status revocation clears forbidden data and prevents stale mutation | API-T20, RBAC-T19 |
| UX-T18 | Reports distinguish current/as-of; no unlike-unit totals; optional CSV scoped and matching filters | FR-RPT-02/04, API-T21 |
| UX-T19 | Account administration shows required authorization/reasons; no secret exposure or self-grant UI | UC-07, API-T04/22 |
| UX-T20 | Keyboard-only login, lookup, receipt, issue and independent review; focus and errors accessible | NFR-04 |
| UX-T21 | Chrome/Edge at target sizes; narrow viewport, zoom, responsive table/menus | NFR-08 |
| UX-T22 | Sri Lanka timestamps, stale indicators, loading/empty/error and refresh states | NFR-09/11 |
| UX-T23 | Unsupported job exception path is blocked until reviewed contract exists; approved path binds exact proposal | API-D06, API-T25 |
| UX-T24 | Supervisor sees only approved availability and job allocation. Authorized Storekeeper has scoped supplier selection and receipt recovery | RBAC-T23/24, Q-03 |
| UX-T25 | Verify Director review/decision on a phone and next-user isolation on shared workstation | Q-07/10, WF-12 |
| UX-T26 | Show repeated evidence or late-date conflict on new requests; authorized unchanged recovery preserves original result | Q-08/12, WF-13 |
| UX-T27 | Verify authorized issue slip/job summary and applicable CSV/PDF scope/filters once selected | Q-09/10, WF-14 |

Run frontend component tests, Playwright full stack scenarios against isolated test database, and authorized staff walkthroughs. Component mocks do not establish backend correctness. Capture task completion, time, errors, staff feedback and baseline comparisons; no invented usability results. Existing NFR-03 p95 2s routine API target under specified synthetic workload remains unchanged; measure end-to-end experience separately. Before handover, include screenshots from actual implementation, role-specific user guide, approved operating procedure, backup/ownership and resolved production gates. Review these designs against company terminology and hardware before finalizing.

## 11. Decisions and next steps

| ID | Proposed decision / outstanding issue | Owner action |
|---|---|---|
| UX-D01 | Project owner selected shadcn preset `b7C9wSgHS` for Radix and Vite | Use the committed Lyra theme and canonical design-system guide |
| UX-D02 | Frontend route map and permission-driven shell | Frontend/auth owners review role-code mapping and effective field scope |
| UX-D03 | Exact quantities, review-before-post and explicit uncertain-outcome recovery | Backend/frontend agree generated DTO and recovery envelope; verify with integration tests |
| UX-D04 | English responsive online UI confirmed | Verify company phone, desktop/laptop, keyboard and branding/accessibility choices in UAT |
| UX-D05 | Bound approval screens including write-off, replacements, overruns and exceptional closure | Review API-D06 and Q-06 before enabling |
| UX-D06 | Verified opening, named independent actors, company precision and single location confirmed | Rehearse category batches, signed evidence, role roster and approved cutover |
| UX-D07 | Requested Excel-compatible CSV/PDF, printable slips/summaries and historical outputs | Confirm Release 1 priority and print access. Trends and optional theme work follow reviewed priorities |

Use the [backlog](../planning/development-backlog.md#ims-001-issue-update-plan) for sequencing and the [decision register](../requirements/company-validation.md) for remaining policies. Obtain company UAT and live authorization separately.

## 12. Implementation references

The [staff guide](../release/staff-guide.md) shows the current forms. A job's [typed decisions](../architecture/api-design.md#implemented-job-decisions) show the original and proposed quantities, source evidence and any exact reservation releases. The independent reviewer checks the proposal again after changes. Stale evidence blocks approval. Closed jobs retain history and hide new exception actions. Receipt corrections offer the eligible overstatement case only. Check the [verification record](../testing/verification-update.md) for remaining role, output and device limitations.

- [shadcn/ui Vite installation](https://ui.shadcn.com/docs/installation/vite) — setup in existing Vite app.
- [shadcn/ui Sidebar (Radix)](https://ui.shadcn.com/docs/components/radix/sidebar) — application navigation foundation.
- [shadcn/ui Data Table (Radix)](https://ui.shadcn.com/docs/components/radix/data-table) — compose Table with TanStack Table.
- [shadcn/ui Alert Dialog (Radix)](https://ui.shadcn.com/docs/components/radix/alert-dialog) — explicit confirmation pattern.
- [WCAG 2.2](https://www.w3.org/TR/WCAG22/) — proposed accessibility benchmark.

## Revision history

| Version | Date | Description |
|---|---|---|
| 0.1.0 | 2026-12-01 | Proposed shadcn/ui design foundation, navigation, screen/API mapping, operational interaction patterns, wireframes, error and recovery behavior, and UI acceptance criteria. |
| 0.2.0 | 2026-12-06 | Reconciled company role and device scope, immediate reservation, controls and report outputs. |
