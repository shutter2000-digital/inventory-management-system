# IMS — UI/UX Design and Frontend Specification

**Version:** 0.1.0  
**Date:** 2026-12-01  
**Status:** Proposed implementation specification; not yet implemented or validated with company staff  
**Canonical path:** `docs/design/ui-ux-design.md`  
**Design decision:** Use shadcn/ui with React, TypeScript, Vite and Tailwind CSS.  
**Authority:** [SRS](../requirements/SRS.md) · [Business rules](../requirements/business-rules.md) · [Roles and permissions](../requirements/roles-and-permissions.md) · [Use cases](../requirements/use-cases.md) · [System architecture](../architecture/system-architecture.md) · [Domain model](../architecture/domain-model.md) · [Database design](../architecture/database-design.md) · [REST API design](../architecture/api-design.md)

## 1. Purpose and design principles

The IMS is a desktop-first internal application for Shutter 2000 Plus (Pvt) Ltd. Its interface should make physical stock, allocations, job requirements and recorded evidence easy to understand, without introducing the complexity of an ERP. The staff should be able to find a motor, record its receipt, issue it against an authorized job and trace the resulting transaction with minimal navigation. Use familiar business terminology rather than developer terminology. No public website, customer portal, mobile native app, automated purchasing, payment processing, accounting or offline posting is part of this design.

Use shadcn/ui as the component foundation, not as a prebuilt business application. Keep copied component source in the repository, customize through shared semantic tokens, and compose feature-specific workflows around it. Use one application shell and one design system. Favor accessible native controls, dense but readable data tables, explicit units and direct actions over decorative charts or oversized cards. The approved design must remain usable with keyboard and mouse on typical office computers. A successful interaction is a committed business action, not merely a successful button click.

The following remain proposals pending stakeholder validation: English UI, exact display sizes, colors, terminology, one stock location, role bundles, approval staffing and optional features. Use synthetic records in design and testing. Do not embed real job cards, contacts, credentials or production datasets.

## 2. Frontend technology and component strategy

| Concern | Choice |
|---|---|
| Application | React + TypeScript (strict) + Vite SPA |
| UI primitives | shadcn/ui; proposed Radix preset with Lucide icons; select once during initialization |
| Styling | Tailwind CSS and semantic CSS variables; consistent light theme; dark mode optional |
| Routing | React Router; protected nested route layouts |
| Data fetching | TanStack Query; server state, pagination, explicit invalidation |
| Tables | shadcn Table + TanStack Table; controlled server-side filtering/sorting/pagination |
| Forms | React Hook Form + Zod; use shadcn Field/Label/Input composition compatible with selected registry |
| API | Typed generated client from reviewed OpenAPI; `lib/api/client.ts` handles cookies, CSRF and Problem Details |
| Icons | Lucide; visible labels for important actions |
| Dates and quantities | `Intl` for presentation; exact decimal strings for quantity input and transport; exact arithmetic only for optional previews |
| Tests | Vitest, React Testing Library, Playwright; keyboard and accessibility verification |

Choose a single shadcn primitive family (Radix proposed) and do not mix incompatible registry implementations. Select the preset and pin CLI/tool versions in the initialization PR; commit `components.json`, Tailwind configuration/theme, package manifest and lockfile. Use `@/` alias for `src` consistently in TypeScript and Vite. Install only required components rather than copying every registry block. The current official Vite installation guide supports initializing an existing project; from the existing initialized `frontend/` directory, the initial interactive command is:

```bash
pnpm dlx shadcn@latest init
```

After selecting the preset, add the first component set (resolve/pin versions for reproducible setup):

```bash
pnpm dlx shadcn@latest add sidebar breadcrumb button card badge table input label select textarea checkbox dialog alert-dialog sheet dropdown-menu tabs separator skeleton alert tooltip pagination popover command sonner
```

Use selected registry's `field`, `combobox` or equivalent composition where appropriate. Data table is a composed pattern, not a magic generic CRUD generator; use the Table primitive and TanStack Table with feature-owned column definitions. Use charts only for optional per-material trends, not essential stock operations. Follow the current official Vite and registry documentation for setup; do not rerun initialization blindly or create a second frontend inside `frontend/`. No installation is performed by this document.

### 2.1 Visual system

Proposed neutral operations-console appearance, not approved company branding. Light mode first. Use system sans-serif or a locally bundled approved font, 14px base for desktop content, 12–13px supporting labels, 24px page titles, 16–18px section titles; tabular numerals for stock quantities. Use a 4px spacing scale, typical 8/12/16/24px spacing, 6–8px radii and subdued borders rather than heavy shadows. Use CSS semantic tokens (background, foreground, muted, border, primary, destructive, ring) and feature status tokens; avoid hardcoded colors in pages. Initial palette candidates: neutral white/slate surface, navy-blue primary, muted slate text, emerald success, amber warning, red destructive. Validate contrast with actual rendered token values before release. Status always includes text, optionally icon; do not rely on color. Low stock is a warning, not automatically a failed transaction. Use `Stock baseline pending` distinctly from `0 available`.

| Semantic label | Presentation |
|---|---|
| Normal / committed / posted | Positive icon and explicit label |
| Low stock / pending review / unresolved waste | Warning icon and label |
| Rejected / blocked / invalid | Error or neutral terminal label appropriate to reason |
| Draft / cancelled / archived | Neutral badge with exact state |
| Uninitialized / threshold not configured | Neutral explanation, never fabricated quantity or green normal status |
| Outcome unknown | Persistent warning, operation ID and recovery action |

## 3. Information architecture and role-specific navigation

Route paths below are proposed **frontend** paths, not API URLs. Use `/app` as authenticated shell and `/login`, `/recover` as public routes. Recovery completes approved one-time enrollment/reset only; no public account creation or public reset initiation. Forced password change uses `/app/change-password` with restricted navigation. Account menu: own account summary, change password, sign out. Resolve `/app` only after `/auth/me` succeeds; choose first authorized route and never flash unauthorized content.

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
| Corrections | `/app/reconciliation/corrections` | `stock.movements.read` (API's proposed mapping) |
| Opening stock | `/app/opening-stock` | `opening.prepare` OR `opening.approve` |
| Reports | `/app/reports` | `reports.read` |
| Business audit | `/app/audit/business` | `audit.business.read` |
| Users and roles | `/app/admin/users` | `users.read` |
| Security audit | `/app/audit/security` | `audit.security.read` |

Action routes are also gated: `/app/inventory/receive`, `/issue`, `/return`, `/in-stock-waste`, `/post-issue-waste` under `/app/inventory` require the respective `stock.*.post` permission. Detail, new and edit routes inherit appropriate read capability and require the corresponding action permission. An action route is not a generic permission to change balances. No independent report access through an action screen. Exception decisions are contextual to the specific job proposal and current grants.

| Role | Default landing and access |
|---|---|
| Management Approver | Dashboard, all granted operational capabilities, independent approval queues and business audit |
| Factory Manager | Dashboard, catalogue, suppliers, stock transactions, jobs, counts, adjustment/correction requests, opening preparation and reports; no approval authority by default |
| Staff Viewer | Dashboard and standard business read pages including supplier information, counts and adjustment status; no posting/export/audit actions |
| Operational Viewer | Stock balances and limited materials only; no job refs, supplier details, movements, reports, internal revisions or audits |
| System Administrator | Users and security audit; no inventory access solely because of admin role |

For multiple roles, compute navigation from current effective permissions and server-returned permitted DTO shape, not a hardcoded role selector. Deny by default. Role document uses uppercase identifiers while API proposes lowerCamelCase codes: resolve serialization mapping in the auth initialization PR; UI checks stable permission keys rather than string-comparing role codes. Display human-readable role labels. The server alone enforces conditional restrictions, including self-approval and last-admin protection. A route guard is not security enforcement. A direct URL with insufficient privileges shows an access-denied page with a safe return link; a revoked session clears cached business data.

## 4. Application shell and layout

Use shadcn `SidebarProvider`, `Sidebar` and `SidebarInset` (adapt to selected preset). Sidebar grouped into Overview, Operations, Control, Reporting and Administration, with empty groups omitted. Desktop sidebar around 240px, collapsible to icon rail; use tooltip and accessible names. On narrower viewports use a sheet/menu. Top bar includes sidebar trigger, breadcrumb, identity menu; avoid global search unless a scoped endpoint is actually defined. Use a page header with title, description, contextual primary action and optional secondary actions. Main content scrolls with sticky table header where useful; avoid nested scrolling except table overflow. Footer is unnecessary for ordinary operational pages. If a dashboard is wide, use responsive 2–4 column stat cards rather than charts filling the screen. Target Chrome and Edge on common desktop sizes (proposed 1280x720 and 1440x900), verify 1024px and narrow layouts for graceful reflow. No mobile-specific workflow promised.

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

API routes below are relative to `/api/v1`; exact DTOs, limits, permissions and mutation envelopes are in the API design. M = must-have; S = should-have optional under SRS. All list pages include server-side search/filter/pagination appropriate to supported fields, explicit empty/loading/error states and permitted detail actions. Route-level layouts may share components, not share unrestricted DTOs.

| ID | Screen and priority | Core content and interaction | API / trace |
|---|---|---|---|
| UI-01 | Login, recovery, password change (M) | Named account sign-in, generic errors, secure enrollment/reset completion, forced change before business navigation | `/auth/csrf`, `/auth/login`, `/auth/me`, `/auth/logout`, `/auth/change-password`, `/auth/complete-recovery`; UC-07/08 |
| UI-02 | Dashboard (M) | Scoped item counts, low stock, recent movements and actionable shortage list; refresh; role-specific actions | GET `/dashboard`; FR-RPT-01 |
| UI-03 | Stock balance lookup (M) | Material code/name/category/unit, H/R/A, threshold state, active/opening status, asOf | GET `/stock/balances`, `/stock/balances/{materialId}`; UC-06 |
| UI-04 | Material list, detail and form (M) | Code/name/category/base unit/precision/threshold/notes; archive confirmation, version check; no editable balance | `/materials`, `/materials/{id}`, archive command; FR-MAT-01–04 |
| UI-05 | Categories and units (M) | Approved codes/names, unit symbol and precision; immutable historical meaning, controlled archive | `/categories`, `/units`, respective write/archive routes; FR-ADM-01 |
| UI-06 | Supplier list and form (M) | Code/name/approved contacts, notes, archive; restricted fields | `/suppliers`, detail/update/archive; FR-SUP-01 |
| UI-07 | Receipt posting (M) | Supplier when applicable, delivery reference, multi-line material and quantity, review and post | POST `/stock/receipts`; UC-01 |
| UI-08 | Issue posting (M) | Active job/requirement/reservation or approved non-job purpose, exact allocations and quantity | POST `/stock/issues`; UC-03 |
| UI-09 | Return and waste posting (M) | Original issue and capacity for return/post-issue waste; in-stock damage separately; reason | `/stock/returns`, `/stock/in-stock-waste`, `/stock/post-issue-waste`, GET `/stock/issues/{movementId}/dispositions`; UC-04 |
| UI-10 | Movement history and details (M) | Date/material/type/job/supplier filters, signed delta, posting/reference/actor; no edit/delete | GET `/stock/movements`, `/stock/postings/{id}`; FR-STK-04/07 |
| UI-11 | Job list/create/detail (M) | External job reference, state, requirements, readiness, remaining reservation and material activity | `/jobs`, detail/update/activate/requirements/readiness; UC-10 |
| UI-12 | Reservation and release (M) | Requirement selection, partial allocation, remaining available and release reason | `/jobs/{id}/reservations`, `/jobs/{id}/reservations/release`; UC-02 |
| UI-13 | Job closure/cancellation (M) | Review usage and waste, release remaining reservations, reason; terminal state | `/jobs/{id}/complete`, `/cancel`; UC-11 |
| UI-14 | Physical count (M) | Start count with server physicalVersion, observed quantity, discrepancy and recount guidance | `/stock/balances/{materialId}`, `/stock/counts`; UC-05 |
| UI-15 | Adjustment queue/detail (M) | Pending/posted/rejected, observation, requester, independent decision, posting reference | `/stock/adjustments`, detail/approve/reject; UC-05 |
| UI-16 | Correction queue/detail (M, constrained) | Original target, amount, reason, supported compensation and review; no arbitrary reversal | `/stock/corrections`, detail/approve/reject; UC-13 |
| UI-17 | Opening stock batches (M) | Manual draft rows, baseline evidence, submit, independent approval with sign-off, zero baseline | `/opening/batches`, detail/update/submit/approve/reject; UC-12 |
| UI-18 | Reports (M; trends/export S) | Balance, movement, usage, discrepancy, current/as-of basis; scoped CSV when enabled | `/reports/stock-balances`, `/movements`, `/job-usage`, `/discrepancies`, optional `/material-trends`, export; UC-14 |
| UI-19 | User and role administration (M) | Account metadata, create/activate/deactivate, role bundles and recovery initiation | `/users`, detail/status/roles/password-reset, `/roles`; UC-07 |
| UI-20 | Audit viewers (M) | Business and security events in separate authorized routes; typed redacted detail, actor/action/time filters | `/audit/business`, `/audit/security`; UC-14 |
| UI-21 | Import preview (S) | CSV upload, row/field errors, validation preview, create catalogue or prepare opening draft; no silent merge | `/imports/opening/preview`, `/imports/catalogue/preview`, `/imports/catalogue/commit`; FR-IMP-02 |
| UI-22 | Operation recovery (M, contextual) | Unknown outcome warning, check status, retry identical request, review committed result | GET `/operations/{clientOperationId}`; BR-15, NFR-09 |
| UI-23 | Job exception proposal/decision (conditional M path) | Review exact requirement reduction/closure proposal, reason, distinct decision actor and current revision | `/jobs/{id}/exception-requests`, decision route; API-D06, BR-14 |

Do not expose UI-23 execution until its persistence/read representation, exact proposal lookup and binding are agreed with the API/DB owners. API design currently specifies creation/decision but no dedicated exception-list GET; agree a scoped pending proposal representation on job detail or explicit read route before building a queue. Do not fake a reusable approval checkbox. Correction reservation treatment also requires the API-D06 decision before exposing those variants. Keep compliant standard workflows available; record blocked/unsupported paths explicitly. These are existing design gaps, not permission to drop an SRS requirement silently.

## 6. Core operational interaction patterns

### 6.1 Receipt and issue forms

Use full pages for multi-line posting, not small modals. Use a two-stage editable form and review summary on the same page; the user can return to edit before submission. Simple master-data changes may use a dialog or sheet if focus and error handling are clear. Proposed layout:

```text
Receive stock                                        [Back to movements]
Supplier [Select approved supplier]   Delivery reference [__________]
Business date: 01 Dec 2026 (server current date)      Notes [________]

Lines
#   Material (search code/name)       Unit     Quantity     Action
1   MTR-001 / Roller motor            pcs      [10     ]    [Remove]
2   SLT-001 / Slat                    m        [7.250  ]    [Remove]
[+ Add line]                 All quantities in approved base units

Review summary: 2 material lines · atomic posting · no unlike-unit total
[Cancel]                                            [Review receipt]
```

On review show supplier/reference/date, each line and its exact unit, and explicit `Post receipt` button. Read server time/date as permitted by contract; omit effectiveDate to use server default rather than invent a client authority. Receipt is verified physically before posting. Select active initialized materials and prevent routine posting for opening-pending materials; direct to authorized opening procedure. Inputs remain strings with material-specific scale; reject exponent notation, fractional pieces, zero, negatives and excess precision for routine movement. Do not silently round. Use field arrays with stable UI keys and map server `lines[n]` errors to the submitted order. Enforce maximum 100 lines, proposed API limit. Aggregate repeated material/requirement selections in previews only with exact arithmetic; either block duplicates where ambiguous or show combined requested quantity. Server remains authoritative for capacity and atomicity. Changing form after review invalidates the review and any unsent operation envelope.

For issue, present explicit modes `Reserved for job`, `Unreserved for job`, `Approved non-job purpose`. In reserved mode select active job, requirement and its remaining allocations; allow split among reservations belonging to the same requirement, sum must equal requested quantity. Unreserved job issues use outstanding demand and available stock. Non-job requires reason/purpose. Never consume another job's reservation. Show quantity previews and warn they can change; do not permit manual override of balance. Do not assume job readiness equals installation completion. On success display committed operation/posting reference, affected materials and link to authorized history; then refresh live balances. For a replay label returned quantities as original committed snapshot, not current stock.

### 6.2 Returns, waste and corrections

Start a reusable return or post-issue waste from a scoped original issue lookup, including historical jobs where allowed. Display remaining disposition capacity as server-derived quantity (effective issued less returns and waste), immutable material/job context and required reason. Return raises on-hand; post-issue waste records a disposition only. In-stock waste is a separate explicit mode using usable available stock; do not treat already-issued waste as in-stock damage. The review labels physical and reservation effects independently. Archive conflicts or exhausted disposition capacity produce a clear error, not automatic reactivation. Correction starts from an original movement or disposition and sends explicit supported plan, quantity and evidence/reason to the queue. No delete/edit action on posted history. No unsupported generic reversal, no arbitrary negative stock input. If a plan is not supported, explain and refer to authorized manager rather than silently changing quantities.

### 6.3 Jobs and material allocation

Job detail header: reference, lifecycle status, planned date and actions. Use Tabs for Overview/Requirements, Reservations and Activity when the underlying endpoints support those data. Activity can use scoped movement filters; keep post-issue dispositions separately identified rather than implying every event is a physical movement. Requirement table columns: material/unit, required, net issued, remaining reserved, post-issue waste, unallocated, indicative shortage and coverage warning. Use server DTO values; shortage is not purchase demand because jobs share stock. Draft form includes external job reference and material requirements. Activation is separate and confirms existing authorization; no invoice/payment system. Only Active jobs reserve or receive new issues. Reservation sheet shows requirement, available stock, requested allocation and remaining reservation; partial allocation is allowed. Release selects reservation and amount with reason. Requirement edit below committed/issued amount must be blocked or follow supported exception process. For terminal job, remove reserve/issue/update actions; permitted historical return/correction remains available from original history.

Completion/cancellation review summarizes usage, unresolved waste/exception, remaining allocations and effect of release. Acknowledge usage reviewed only after actual review; reason required. Do not imply material returns automatically occur when job is cancelled. Use latest job version, recheck state on server. `AlertDialog` for final lifecycle confirmation, not every field change. On success show exact terminal state and released reservation outcome; invalidate job/readiness/balance and reporting queries.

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

Count screen captures `expectedPhysicalVersion` when beginning observation; a refresh must not silently replace that captured version. Explain physical stock activity must be coordinated; stale physical evidence requires fresh count even when net quantity appears unchanged. Record zero observation if real, allow observed less than reserved because count is evidence only. Display observed vs expected and signed difference returned by server, then separately offer adjustment request if nonzero and authorized. Never post adjustment during count save.

Adjustment detail shows material/unit, count reference/time, observed and expected H, difference, current permitted H/R/A and evidence status, reason, requester, decision history and resulting posting. Decision actions only for pending request and independently authorized actor; require reason and expectedVersion. If requester is current user, disable/hide action with clear explanation even with multiple roles. Server may reject stale evidence, existing decision or below-reserved impact. Never silently release reservations or recalculate stale count for approval. Correction and opening reviews use equivalent independent reviewer pattern; display only relevant effects and evidence.

### 6.5 Opening stock and migration

Manual entry is mandatory; import preview optional. Batch list states Draft/Pending/Posted/Rejected. Draft form accepts baseline date, source reference and unique material/unit/quantity rows; zero explicitly allowed and not treated as empty. Use existing approved units, no conversions. Creator-only editing/submission under current API proposal. Show all validation errors before review. Pending approval shows exact rows, unit and quantities, evidence and sign-off reference; separate reviewer required. Approve all or none. For an all-zero batch show successful baseline establishment with no physical movement rather than fabricated movement. Never reinitialize an already established item. Rejected record retained; new draft only through authorized workflow. Optional CSV preview displays row and field errors, does not post stock, accepts validated rows into manual opening draft and revalidates. Do not upload confidential spreadsheet to public demo or log raw contents.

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

Keep UI primitives in `components/ui`, reusable domain-aware components in shared domain component folder or owning feature, and page compositions in features. Do not put stock posting logic into generic button/table components. Use `aria-label` for icon-only actions, persistent labels, `aria-describedby` for field guidance/errors and semantic headings. Preserve keyboard focus across dialogs/sheets and query refreshes, return focus after close, support Escape where safe. Ensure status announcements for asynchronous changes; focus invalid field on error. Target WCAG 2.2 AA as a proposed usability design benchmark, not a compliance claim. Test keyboard navigation, zoom/reflow, contrast, focus visibility, accessible names, screen-reader summaries and actual company hardware. English provisional; Sri Lanka time (Asia/Colombo), unambiguous business date display, server timestamps converted consistently. Avoid parsing formatted quantity strings for calculation; exact values remain strings.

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

Within each feature use pages, components, hooks, queries/mutations, schemas and tests when justified by size. Avoid redundant barrel files and custom framework abstractions. Use route-level lazy loading as appropriate. Feature form schemas validate UI input and align with generated DTO types, but must not become competing business authority. Central fetch wrapper uses same-origin cookies, CSRF bootstrap/refresh, status/code parsing and safe redaction. Use memory-only form state; do not store account credentials, bearer tokens or sensitive stock payloads in localStorage. Query keys include user/session scope as needed; cancel in-flight requests on account change, clear sensitive data before new session. Invalidate affected queries after committed mutation: balances/material details, history, job/readiness/reservations, opening/count/approval queues, dashboard/report as applicable. Use safe GET retries and explicit mutation recovery. Do not fetch forbidden data and hide via CSS. Avoid WebSocket/polling by default; explicit refresh and modest approved polling on shared stock views if needed. Use mock responses matching the proposed contract until generated OpenAPI exists; replace mocks with real integration without changing business semantics.

## 10. Delivery sequence and acceptance

Build first the shell/theme, auth and protected navigation; then a vertical slice covering material creation, independently approved zero opening, receipt, reservation, issue, return and movement history. Work with backend/database team to validate exact DTOs and error states in this slice before cloning patterns. Then build counts/adjustments, corrections with supported compensation, other job functions, reports and administration. Optional imports, export, trends, dark mode and richer visualizations follow only after mandatory workflows are stable. No prototype-only approval bypass. Use component fixtures for all states, with synthetic role accounts and realistic units.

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

Run frontend component tests, Playwright full stack scenarios against isolated test database, and authorized staff walkthroughs. Component mocks do not establish backend correctness. Capture task completion, time, errors, staff feedback and baseline comparisons; no invented usability results. Existing NFR-03 p95 2s routine API target under specified synthetic workload remains unchanged; measure end-to-end experience separately. Before handover, include screenshots from actual implementation, role-specific user guide, approved operating procedure, backup/ownership and resolved production gates. Review these designs against company terminology and hardware before finalizing.

## 11. Decisions and next steps

| ID | Proposed decision / outstanding issue | Owner action |
|---|---|---|
| UX-D01 | shadcn/ui is selected; Radix preset, semantic palette and light theme proposed | Frontend team confirms preset/style, commits pinned setup |
| UX-D02 | Frontend route map and permission-driven shell | Frontend/auth owners review role-code mapping and effective field scope |
| UX-D03 | Exact quantities, review-before-post and explicit uncertain-outcome recovery | Backend/frontend agree generated DTO and recovery envelope; verify with integration tests |
| UX-D04 | Company terminology, display sizes and English interface | Staff walkthrough and confirm language/accessibility needs |
| UX-D05 | Exceptional correction/closure approval and proposal read representation | Resolve API-D06 and relevant DB constraints before enabling affected screens |
| UX-D06 | Opening procedure, independent reviewer staffing, unit precision and actual stock locations | Confirm with management before live use |
| UX-D07 | Optional CSV/export/trends/dark theme | Prioritize after mandatory slice; explicit acceptance if deferred |

Next deliverable: implementation backlog and issue breakdown, including dependencies and acceptance criteria. Update `AGENTS.md` and frontend architecture setup to record shadcn/ui choice through a focused PR; do not silently rewrite other agreed requirements. This specification adds screen/workflow designs and text wireframes, not finished high-fidelity mockups or a working UI. All route names, layouts and visual tokens are proposed unless inherited from prior specifications; API paths are preserved from the design contract. Company validation and source repository review are still required before production.

## 12. Implementation references

- [shadcn/ui Vite installation](https://ui.shadcn.com/docs/installation/vite) — setup in existing Vite app.
- [shadcn/ui Sidebar (Radix)](https://ui.shadcn.com/docs/components/radix/sidebar) — application navigation foundation.
- [shadcn/ui Data Table (Radix)](https://ui.shadcn.com/docs/components/radix/data-table) — compose Table with TanStack Table.
- [shadcn/ui Alert Dialog (Radix)](https://ui.shadcn.com/docs/components/radix/alert-dialog) — explicit confirmation pattern.
- [WCAG 2.2](https://www.w3.org/TR/WCAG22/) — proposed accessibility benchmark.

## Revision history

| Version | Date | Description |
|---|---|---|
| 0.1.0 | 2026-12-01 | Proposed shadcn/ui design foundation, navigation, screen/API mapping, operational interaction patterns, wireframes, error and recovery behavior, and UI acceptance criteria. |
