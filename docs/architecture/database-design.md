# IMS — Database Design and ERD

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Gate 1 persistence and proposed extensions aligned with company requirements\
**Canonical path:** `docs/architecture/database-design.md`  
**Project:** Shutter 2000 Plus Inventory Management System (NexaDigital, IS3200)

## 1. Purpose and design authority

This specification covers the implemented PostgreSQL foundations and planned extensions. The Gate 1, job fulfillment and count sections identify their implemented tables and registered operations. The company decision register identifies policy gates for subsequent migrations. [Gate 1](../testing/gate-1.md) · [Gate 2](../testing/gate-2.md) · [Company decisions](../requirements/company-validation.md)

Read with the [SRS](../requirements/SRS.md), [business rules](../requirements/business-rules.md), [roles and permissions](../requirements/roles-and-permissions.md), [use cases](../requirements/use-cases.md), [system architecture](system-architecture.md) and [domain model](domain-model.md). Keep IDs stable. Company confirms one usable-stock position per material, verified manual opening, independent opening/count approval and immediate reservations. Changes to affected schema and migration scope require reviewed decisions.

## 2. Physical design conventions

| Concern | Proposed implementation |
|---|---|
| Database | PostgreSQL, one database per environment; select and pin a supported major version with Npgsql compatibility during bootstrap. |
| Schemas | `ims` (catalogue, inventory, jobs, reconciliation and opening), `identity` (ASP.NET Core Identity and session state), `control` (operation receipts and audit). |
| Identity | Application-generated UUID primary keys; domain typed GUID wrappers converted at mapping boundary. Human references are separate. |
| Naming | Lowercase snake_case; explicit table, column, FK, check and index names in mappings. |
| Quantities | Unconstrained PostgreSQL `numeric` with explicit range and scale checks; C# `decimal`. Proposed max absolute quantity 999999999999.999999, up to six decimal places. |
| Time | `timestamptz` server UTC instants and `date` for Colombo business date. Capture real observation/recorded/approval/commit evidence under the approved workflow. Current-day-only posting stays until Q-12 is implemented. |
| State | Bounded `text` values with named CHECK constraints; persist explicit stable codes, not enum ordinals. |
| Concurrency | Explicit `bigint` revisions and row locks; do not use wall clock timestamps as stock revisions. |
| History | Restrict deletion of historical records; catalogue/user lifecycle through status. No cascading deletion of business evidence. |
| Nullability | NOT NULL unless explicitly marked `?` in the dictionary; optional relationships validated by command type. |
| Text | Explicit maximum lengths (codes 64, names 200, reasons/notes 1000, references 128 unless specified); reject whitespace-only required values. |

Gate 1 persists unconstrained `numeric` with range and scale checks to reject extra precision rather than round it. Validate material precision and input scale before writing. Preserve the six-place generic storage range. Q-01 company precision is applied through approved catalogue configuration, normally integer counts and at most two places for continuous measurements. Preserve historical unit interpretation. Keep common quantities exact end-to-end using C# `decimal`.

### Dictionary notation

`uuid` = UUID, `q` = bounded numeric as above, `ts` = timestamptz, `str(n)` = bounded text, `bool` = boolean, `i64` = bigint, `?` = nullable. PK/FK/UQ = primary/foreign/unique key. All actor FKs refer to `identity.users.id`; no actor ID is accepted from the browser as authority. Tables below omit common descriptive checks only where explicitly stated. Names are canonical proposals; the EF migration is the executable source of truth once reviewed.

## 3. Entity relationship diagrams

The diagrams are separated by capability to remain readable in GitHub. The data dictionary is authoritative for exact columns and optional links; cross-schema references are described below.

### 3.1 Catalogue, stock and jobs

```mermaid
erDiagram
    MATERIAL_CATEGORIES ||--o{ MATERIALS : classifies
    UNITS_OF_MEASURE ||--o{ MATERIALS : measures
    MATERIALS ||--|| STOCK_POSITIONS : projects
    SUPPLIERS o|--o{ STOCK_POSTINGS : supplies
    STOCK_POSTINGS ||--|{ STOCK_MOVEMENTS : contains
    MATERIALS ||--o{ STOCK_MOVEMENTS : affects
    JOBS ||--o{ JOB_REQUIREMENTS : defines
    MATERIALS ||--o{ JOB_REQUIREMENTS : requires
    JOB_REQUIREMENTS ||--o{ RESERVATIONS : allocates
    RESERVATIONS ||--|{ RESERVATION_EVENTS : records
    JOB_REQUIREMENTS o|--o{ STOCK_MOVEMENTS : relates
    STOCK_MOVEMENTS o|--o{ RESERVATION_EVENTS : consumes
    STOCK_MOVEMENTS ||--o{ ISSUE_DISPOSITIONS : original_issue
    STOCK_MOVEMENTS o|--o| ISSUE_DISPOSITIONS : return_effect
    MATERIALS {
      uuid id PK
      string code_key UK
      uuid base_unit_id FK
      int allowed_decimal_places
    }
    STOCK_POSITIONS {
      uuid material_id PK, FK
      decimal on_hand
      decimal reserved
      bigint physical_version
      boolean opening_established
    }
    STOCK_MOVEMENTS {
      uuid id PK
      uuid posting_id FK
      uuid material_id FK
      decimal quantity_delta
      string kind
    }
    JOB_REQUIREMENTS {
      uuid id PK
      uuid job_id FK
      uuid material_id FK
      decimal required_quantity
    }
    RESERVATIONS {
      uuid id PK
      uuid requirement_id FK
      decimal remaining_quantity
    }
```

### 3.2 Reconciliation, opening and correction

```mermaid
erDiagram
    MATERIALS ||--o{ STOCK_COUNTS : observed
    STOCK_COUNTS ||--o{ ADJUSTMENT_REQUESTS : supports
    ADJUSTMENT_REQUESTS o|--o| STOCK_POSTINGS : produces
    OPENING_BATCHES ||--o{ OPENING_LINES : contains
    MATERIALS ||--o{ OPENING_LINES : establishes
    OPENING_LINES ||--o| OPENING_ESTABLISHMENTS : approved_as
    MATERIALS ||--o| OPENING_ESTABLISHMENTS : baseline
    OPENING_ESTABLISHMENTS o|--o| STOCK_MOVEMENTS : positive_opening
    CORRECTION_REQUESTS ||--|{ CORRECTION_LINES : plans
    CORRECTION_REQUESTS ||--o| CORRECTION_DECISIONS : decides
    STOCK_MOVEMENTS o|--o{ CORRECTION_LINES : target_movement
    ISSUE_DISPOSITIONS o|--o{ CORRECTION_LINES : target_disposition
    CORRECTION_REQUESTS o|--o| STOCK_POSTINGS : physical_effect
    CORRECTION_LINES ||--o| CORRECTION_EFFECTS : records
    CORRECTION_EFFECTS o|--o| STOCK_MOVEMENTS : produces_if_physical
```

Opening batches can be draft with no lines. Submitted and posted batches require at least one. A zero opening has an establishment and zero movements. Rejected requests have decision evidence alone. The proposed disposition-only correction completes with a typed effect and zero physical movements. [Proposed correction and decision links](exception-correction-proposal.md#typed-tables-and-result-anchors)

### 3.3 Identity, operation and audit

```mermaid
erDiagram
    USERS ||--o{ USER_ROLES : assigned
    ROLES ||--o{ USER_ROLES : contains
    ROLES ||--o{ ROLE_PERMISSIONS : grants
    PERMISSIONS ||--o{ ROLE_PERMISSIONS : defines
    USERS ||--o{ SESSIONS : authenticates
    USERS ||--o{ OPERATION_RECEIPTS : initiates
    OPERATION_RECEIPTS ||--o| STOCK_POSTINGS : commits
    OPERATION_RECEIPTS ||--o{ RESERVATION_EVENTS : records
    OPERATION_RECEIPTS ||--o{ ISSUE_DISPOSITIONS : records
    OPERATION_RECEIPTS o|--o{ AUDIT_EVENTS : correlates
    USERS o|--o{ AUDIT_EVENTS : actor
```

## 4. Table definitions — catalogue and suppliers

| Table | Columns | Keys, constraints and semantics |
|---|---|---|
| `ims.material_categories` | `id uuid`, `code str(64)`, `code_key str(64)`, `name str(200)`, `name_key str(200)`, `is_active bool`, `created_at ts`, `created_by uuid`, `updated_at ts`, `updated_by uuid`, `version i64` | PK id, unique code_key and name_key, restrictive actor FKs, and version >= 0. |
| `ims.units_of_measure` | `id uuid`, `code str(64)`, `code_key str(64)`, `symbol str(32)`, `symbol_key str(32)`, `name str(200)`, `max_decimal_places smallint`, `is_active bool`, same audit/version columns | PK id, unique code_key and symbol_key, precision 0–6, and protection against semantic changes after recorded use. |
| `ims.materials` | `id uuid`, `code str(64)`, `code_key str(64)`, `name str(200)`, `category_id uuid`, `base_unit_id uuid`, `allowed_decimal_places smallint`, `low_stock_threshold q?`, `notes str(1000)?`, `is_active bool`, same audit/version columns | PK id; UQ code_key (including archived); FK category/unit; precision 0–6 and <= unit limit; threshold >=0; UQ (id,base_unit_id) supports historical unit consistency. Create stock position atomically. |
| `ims.suppliers` | `id uuid`, `reference str(128)`, `reference_key str(128)`, `name str(200)`, `contact_name str(200)?`, `phone str(64)?`, `email str(254)?`, `notes str(1000)?`, `is_active bool`, same audit/version columns | PK id; UQ reference_key; optional contact details restricted by RBAC. No accounts payable or purchase order fields. |

Normalize key fields once in Application (trim, Unicode NFC, invariant uppercase; document examples and reject keys exceeding limits). Use deterministic ordinal equality/collation for normalized keys. Database unique constraints arbitrate concurrent inserts; do not trust a pre-insert existence check. Preserve display spelling. Do not reuse archived codes. Unit changes and archive checks lock the material's stock position as defined in §9; forbid archive with outstanding stock, allocations or unresolved active demand.

IMS-011 stores the normalized keys with PostgreSQL `C` collation and keeps the trimmed NFC display values. For example, `" é-42 "` and `"É-42"` resolve to the same key, while the first display value is `"é-42"`. Category names and unit symbols have their own unique keys. Materials reference active options when written. Only archived materials can retain references to archived options. Normalized exact lookup uses the unique index. Filtering can use the category/active/name and unit/active indexes. Count and page rows share a REPEATABLE READ snapshot.

The initial catalogue migration adds four tables in `ims` and the receipt table in `control`. It extends existing audit records with an optional receipt FK and requires that FK for business events. Numeric columns have range and scale CHECK constraints and no rounding typmod. A deferred constraint checks that newly inserted materials have a pending stock position at commit. The runtime role has schema USAGE and named table privileges. It can insert the initial position and lock existing positions through an UPDATE grant on `updated_at`. Stock quantities, opening state and stock revisions require separate reviewed grants for later writers. Receipt updates are limited to completing a pending claim.

An established opening or nonzero stock/revisions marks recorded use. The catalogue shares position and material locks with physical and opening stock writes. Draft or pending opening prevents archive for the referenced material, and its retained opening lines protect historical unit and precision. Committed physical history remains linked on archive. Material archive checks for pending adjustments on that material under the position lock. An established opening protects unit and precision for count evidence. Quantity-meaning changes and material archive still fail closed if unreviewed correction tables appear. Each later writer must coordinate with the position and dependent locks and replace the applicable guard with current-state checks. Company approval of DB-D01–05 remains required for live use. [Catalogue transactions ADR](../adr/014-catalogue-transactions.md) · [Manual opening ADR](../adr/016-manual-opening-establishment.md)

IMS-012 uses the same normalized-key rules for `ims.suppliers.reference_key` with `C` collation and an unconditional unique index. The API code is the display reference. Supplier identity and creation metadata are immutable to the runtime role. Runtime has SELECT, INSERT and named metadata/lifecycle UPDATE grants. A trigger requires an active row and the next revision for changes, so an archived reference remains reserved. The supplier, contact-minimized audit and committed receipt share the operation transaction. [Supplier catalogue ADR](../adr/017-supplier-catalogue-scope.md)

## 5. Table definitions — inventory and job management

### 5.1 Current position and physical ledger

| Table | Columns | Keys and rules |
|---|---|---|
| `ims.stock_positions` | `material_id uuid`, `on_hand q`, `reserved q`, `physical_version i64`, `version i64`, `opening_established bool`, `updated_at ts` | PK/FK material_id; CHECK on_hand >= reserved AND reserved >= 0; revisions >=0; initially H=R=0 and uninitialized. A derived as H−R, not independently stored. |
| `ims.stock_postings` | `id uuid`, `operation_receipt_id uuid`, `kind str(32)`, `supplier_id uuid?`, `delivery_reference str(128)?`, `effective_date date`, `recorded_at ts`, `actor_id uuid`, `reason str(1000)?`, `adjustment_request_id uuid?`, `correction_request_id uuid?`, `opening_batch_id uuid?` | PK; UQ operation_receipt_id; FK receipt, supplier, actor and requests/batch; nullable UQ for each approval/batch link. Header-level supplier/delivery is the sole receipt source; one supplier per receipt. One or more physical lines per posting; no dummy zero postings. |
| `ims.stock_movements` | `id uuid`, `posting_id uuid`, `line_no int`, `material_id uuid`, `base_unit_id uuid`, `quantity_delta q`, `kind str(32)`, `requirement_id uuid?`, `non_job_purpose str(1000)?`, `original_movement_id uuid?`, `correction_line_id uuid?`, `position_physical_version i64` | PK; UQ(posting_id,line_no); FK posting, (material_id,base_unit_id) to materials, (requirement_id,material_id) to job_requirements, original movement, correction line; line_no >0; revision >0; nonzero delta; sign/type checks. Job is derived from requirement, not duplicated. |

Posting `kind` groups command types (opening, receipt, issue, reusable_return, in_stock_waste, adjustment, correction); movement kind includes `compensation` rather than `correction`. Receipt supplier required when known/required by approved policy; exception reason if absent. Opening, adjustment and correction references are exclusive and required for their corresponding posting types. All other posting types forbid them. For receipt/return/waste/adjustment use source context as specified in BR-01–10; original movement required for ordinary return and physical compensation; sign derived from kind. Ordinary issue requires either requirement_id or non_job_purpose, never both; other kinds use context appropriate to source. Cross-row rules (same material/requirement as original, proper movement type, valid job and correct approval) are checked inside the locked command. Reserve-only and waste-disposition-only operations have no stock_postings rows. A physical version increments once per material per physical posting, even if multiple lines offset; all those lines share the resulting version. Do not order same-posting lines as independent committed states.

IMS-014 introduces the posting header and movement lines with receipt and actor references, the historical material/unit FK, exact quantity checks, and source metadata for provisional ordinary receipts, issues and in-stock waste. The corresponding columns for supplier, job, approval and movement sources arrive with their referenced models. Deferred triggers pair every movement with its physical revision and require the position delta to equal that revision's movement sum. The runtime can append headers and lines and update on-hand and its revisions. Opening state and reserved quantity retain their restricted grants until their writers can commit the matching evidence. [Transaction kernel ADR](../adr/015-stock-transaction-kernel.md)

IMS-012 adds the nullable, restrictive `stock_postings.supplier_id` foreign key. The link is reserved for receipt headers. New linked receipts verify an active supplier under the same row lock used by supplier updates and archive. Both linked and unlinked verified receipts require a delivery reference. Only unlinked receipts require a reason. The `PostStockReceipt` movement guard requires an approved establishment for each material. The prior ledger, date, precision, append-only, deferred projection and audit checks still apply. The migration adds a delivery-reference check with `NOT VALID` so earlier synthetic receipts can retain a null reference. The runtime role uses the existing selective grants. History remains readable after catalogue archive. [Supplier catalogue ADR](../adr/017-supplier-catalogue-scope.md) · [Receipt and visibility ADR](../adr/018-stock-receipt-evidence-and-visibility.md)

### 5.2 Jobs, requirements and reservation ledger

IMS-019 implements the four job tables, IMS-020 implements `ims.reservations` and `ims.reservation_events`, IMS-021 adds source-aware issues, and `JobActivationRuntime` adds sign-off and guarded activation. IMS-022 adds reusable-return dispositions. IMS-023 adds immutable closure evidence and guarded terminal transitions. Approved later revisions and compensation links remain in their reviewed follow-on scope.

| Table | Columns | Keys and rules |
|---|---|---|
| `ims.jobs` | UUID, external reference and normalized key, title, lifecycle, version, creator/updater and times, current requirement revision, original/current approved revision | Unique reference key with C collation across states. Three deferred FKs bind pointers to the same job's revisions. Runtime starts Draft at job version 0 and snapshot 1. `protect_job_identity()` permits draft revisions, activation, Draft or Active cancellation and Active completion. Terminal transitions preserve the revision pointers and require committed evidence. |
| `ims.job_requirements` | Stable requirement UUID, job, material, base unit and quantity precision | Unique job/material, alternate keys `(job_id, id)`, `(id, material_id)` (`ak_job_requirements_id_material`) and `(id, job_id, material_id)`. Restrictive catalogue FKs and historical quantity-definition guards. |
| `ims.job_requirement_revisions` | Job UUID and revision number, unique operation receipt, creator, timestamp, reason, line count, nullable approval actor, approval timestamp and optional `sign_off_reference` (`varchar(128)`) | One complete immutable snapshot per accepted command. `ck_job_requirement_revisions_sign_off` forbids non-null `sign_off_reference` without `approved_by` or blank text. `ims_runtime` has `INSERT` on `approved_by, approved_at, sign_off_reference` strictly guarded by `check_job_revision_claim()` (`ActivateJob` only) and no `UPDATE`/`DELETE`. |
| `ims.job_requirement_revision_lines` | Job ID, revision, requirement UUID, exact numeric quantity, line version | Composite FKs ensure the job owns both the snapshot and identity. Insert only while its receipt is pending. Copied lines link to their prior version and quantity. |
| `ims.reservations` | `id uuid`, `requirement_id uuid`, `job_id uuid`, `material_id uuid`, `allocated_quantity q`, `remaining_quantity q`, `created_by uuid`, `created_at ts`, `version i64` | PK `id`; restrictive composite FK `(requirement_id, job_id, material_id)` to `ims.job_requirements`; FK `created_by`; CHECK `allocated_quantity > 0`, `0 <= remaining_quantity <= allocated_quantity`, scale `<= 6`, `version >= 0`. Retained zero-remaining history; no delete; multiple rows per requirement allowed. |
| `ims.reservation_events` | `id uuid`, `reservation_id uuid`, `operation_receipt_id uuid`, `event_no int`, `kind str(32)`, `quantity q`, `position_version i64`, `actor_id uuid`, `recorded_at ts`, `effective_date date`, `reason str(1000)?`, `issue_movement_id uuid?` | PK `id`; FKs to reservation, receipt, actor and `ims.stock_movements` (`fk_reservation_events_issue_movement`); UQ `(operation_receipt_id, event_no)`; partial UQ `(reservation_id) WHERE kind = 'allocated'`; partial UQ `(issue_movement_id, reservation_id) WHERE kind = 'consumed'`; `quantity > 0`, `event_no > 0`, `position_version > 0`; enables `allocated`, `released` (nonblank `reason`) and `consumed` (non-null `issue_movement_id`). `compensating_restore`/`compensating_release` and `correction_line_id` remain deferred to IMS-029. |

A reservation row projects `allocated - released - consumed` (with future approved compensations in IMS-029). Its events are immutable and append-only. IMS-021 records source-aware physical issue columns on `ims.stock_postings` (`issue_reference str(128)?`, separate from `delivery_reference`) and `ims.stock_movements` (`requirement_id uuid?` with optional composite FK `fk_stock_movements_requirement_material -> ims.job_requirements(id, material_id)`, and `issue_source` in `'reserved' | 'unreserved_job' | 'non_job'`). Requirement changes preserve commitments and approved revisions. Replacement or overrun authorizes an exact quantity against a job/material/revision through the IMS-028 request contract. Store bound proposal and decision evidence with enforceable one-decision uniqueness before enabling any exceptional operation.

IMS-030 stores requirement reduction requests and decisions in separate append-only tables. A database trigger derives the new snapshot from the approved request and its pending operation receipt. The trigger checks the independent Director's appointment, effective role grants, active job version and current commitments. The runtime can insert a decision through that trigger and retains its existing direct-write restrictions for active BOM revisions. The snapshot, current pointer, decision and audit commit atomically. The original pointer and prior snapshots remain available.

The [release-plan migration](../../backend/src/Inventory.Infrastructure/Persistence/Migrations/20261208202000_JobReductionReservationReleases.cs) binds unused releases to the approved reduction. The [replacement](../../backend/src/Inventory.Infrastructure/Persistence/Migrations/20261208180000_JobWasteReplacement.cs) and [overrun](../../backend/src/Inventory.Infrastructure/Persistence/Migrations/20261208201000_JobOverruns.cs) migrations retain separate issue provenance. [Exceptional closure](../../backend/src/Inventory.Infrastructure/Persistence/Migrations/20261208200000_ExceptionalJobClosures.cs) preserves the reviewed settlement. Use the [typed APIs](api-design.md#implemented-job-decisions) and keep the runtime role restricted.

IMS-019 defers the cyclic revision pointer checks until commit. Database guards protect the first approved revision, committed snapshots, and the frozen unit and precision of referenced materials. A draft-only reference permits an otherwise eligible material archive. Active approved demand prevents archive. See [ADR-019](../adr/019-job-draft-revisions.md).

IMS-020 adds `ims.reservations`, `ims.reservation_events`, partial outstanding indexes, immutable event/reservation triggers, and deferred commit-time reconciliation triggers (`require_reservation_consistency`, `require_reservation_event_committed`, extended `require_physical_position_effect`, `require_valid_job_activation`) plus `protect_reserved_material_archive` ([ADR-020](../adr/020-stock-reservations-and-activation-gate.md)). Migration `20261206093515_StockIssues` (IMS-021, [ADR-021](../adr/021-source-aware-stock-issues.md)) backfills legacy synthetic issues to `issue_source = 'non_job'`, adds history-protection triggers on postings/movements, validates `reserved`/`unreserved_job`/`non_job` movement-to-event linkage and `I + S <= Q` capacity inside `require_movement_projection`, and extends `require_physical_position_effect` for combined physical+`consumed` transitions while blocking stray events or reservation increases on physical postings. Migration `20261206095045_JobActivationRuntime` ([ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md)) grants `ims_runtime` narrow `UPDATE (status, original_approved_revision, current_approved_revision)` on `ims.jobs` and `INSERT (approved_by, approved_at, sign_off_reference)` on `ims.job_requirement_revisions`, hardens `protect_job_identity`, `check_job_revision_claim`, `check_reservation_event_claim` and `require_valid_job_activation` (including commit-time Q05-D2 maximum initial allocation), and refuses rollback while committed `ActivateJob` receipts or `sign_off_reference` values exist.

Migration `20261206155040_JobClosure` adds `ims.job_closures` with restrictive job, actor, receipt and approved-revision links. A unique job ID permits one closure, and a unique receipt ties it to one business operation. The row records the prior status and version, terminal status and version, reviewed state token and commitments, effective date, recording instant, reason and completion attestations. `ims.job_material_commitments` derives readiness and validates the snapshot through the same `ims.effective_net_issued` function used by inventory enforcement. Deferred checks require the terminal job and matching audit and receipt, complete release of reviewed reservations, and zero new physical postings under the closure receipt. The runtime grants SELECT and INSERT. History triggers and the downgrade guard preserve the evidence. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

### 5.3 Issue disposition

Migration `20261206140859_StockReturns` adds `ims.issue_dispositions` with UUID primary key, restrictive FKs from `issue_movement_id`, `return_movement_id`, `operation_receipt_id` and `actor_id`, positive `event_no` and exact positive `quantity_delta`, `kind = 'reusable_return'`, `recorded_at`, `effective_date` and required `reason str(1000)`. The return movement is unique, as is `(operation_receipt_id, event_no)`. An index on the original issue and history order supports the bounded read. The movement and posting kind is `reusable_return`. A job-linked return repeats only the original requirement ID on the movement.

The pending-claim check binds actor, dates and the committed original issue. Deferred pairing checks agree on material, unit, requirement, exact quantity, sequence and committed receipt and audit. The original position lock serializes capacity. The movement and position reconciliation checks require the disposition and a new physical revision with the aggregate increase to H and no change to R. `ims.effective_net_issued` sums the signed job issue and reusable-return ledger and is shared by issue enforcement, reservation enforcement and job reads. Runtime receives only SELECT and INSERT on dispositions. Triggers protect committed history and the migration guards against populated downgrade.

Post-issue waste and compensations await the reviewed workflows. Any future compensation columns must reference real approved correction evidence. Compare cumulative effective returns and waste against original issue capacity under the same locks. Waste has no physical movement. [Reusable returns ADR](../adr/023-reusable-returns-and-issue-dispositions.md)

## 6. Table definitions — reconciliation and opening

### 6.1 Counts and requests

| Table | Columns | Keys and rules |
|---|---|---|
| `ims.stock_counts` | `id uuid`, `material_id uuid`, `base_unit_id uuid`, `quantity_precision smallint`, `observed_quantity q`, `expected_on_hand q`, `physical_version_at_count i64`, `operation_receipt_id uuid`, `counted_by uuid`, `counted_at ts`, `recorded_at ts`, `notes str(1000)?` | PK; FK material/unit/actor/receipt; unique receipt; quantities >=0; immutable; observed minus expected is derived. Snapshot taken under position lock; physical count procedure must ensure observed quantity corresponds to snapshot, otherwise recount. |
| `ims.adjustment_requests` | `id uuid`, `count_id uuid`, `quantity_delta q`, `reason str(1000)`, `status str(16)`, `requested_by uuid`, `requested_at ts`, `request_operation_id uuid`, `decided_by uuid?`, `decided_at ts?`, `decision_reason str(1000)?`, `decision_operation_id uuid?`, `version i64` | PK; FK count/actors/receipts; unique receipt links; nonzero delta; status pending/posted/rejected; only one pending or posted request per count via partial unique index. Distinct approver for posting; terminal decisions immutable. Delta must match count difference; no stale recalculation. |

Migration `20261207063925_StockReconciliation` implements the two IMS-027 tables above and the unique adjustment posting link. A pending request has no decision fields. Both terminal states require a distinct decision actor and a review reason. Deferred integrity checks enforce the matching count, request, receipt and audit evidence, and require exactly one signed movement for a posted request. The migration preserves existing history and guards against a downgrade after reconciliation evidence exists. Zero discrepancy count is evidence only. A stale request needs rejection and a new observation. An adjustment conflicting with reservations requires authorized allocation resolution before approval.

IMS-022 adds `stock_write_off_requests`, `stock_write_off_decisions`, `post_issue_waste_requests` and `post_issue_waste_decisions`. Guarded headers allow one transition. Deferred checks bind the typed decision, receipt and audit to a single physical posting or nonphysical disposition as appropriate. Shared source capacity sums both return and waste events. Ordinary closure checks for unresolved waste under the job gate. `identity.stock_control_appointments` gives the runtime read-only access to attributable capabilities. [Implemented subset](../adr/029-controlled-write-off-and-post-issue-waste.md) · [Future relational structures](exception-correction-proposal.md#proposed-relational-design)

### 6.2 Opening migration

| Table | Columns | Keys and rules |
|---|---|---|
| `ims.opening_batches` | `id uuid`, `baseline_date date`, `source_reference str(128)`, `source_hash str(64)?`, `status str(16)`, `prepared_by uuid`, `prepared_at ts`, `submitted_by uuid?`, `submitted_at ts?`, `decided_by uuid?`, `decided_at ts?`, `decision_reason str(1000)?`, `sign_off_reference str(128)?`, `decision_operation_id uuid?`, `version i64` | Restrictive actor/receipt FKs and a unique decision receipt. A draft can become pending and a distinct approver can post or reject it. Terminal evidence is immutable. Baseline date records the source observation. |
| `ims.opening_lines` | `id uuid`, `batch_id uuid`, `line_no int`, `material_id uuid`, `base_unit_id uuid`, `quantity q`, `source_row_reference str(128)?` | PK; FK batch/material/unit; UQ(batch_id,material_id), UQ(batch_id,line_no), UQ(id,material_id); quantity >=0. |
| `ims.opening_establishments` | `material_id uuid`, `opening_line_id uuid`, `operation_receipt_id uuid`, `opening_movement_id uuid?`, `established_at ts` | PK/FK material; UQ opening_line_id; composite FK(opening_line_id,material_id); FK receipt; nullable UQ movement. Exactly one approved baseline per material, positive opening requires corresponding movement, zero has none. |

IMS-015 adds `stock_postings.opening_batch_id` and `stock_movements.opening_line_id` as nullable unique references, present exactly on opening kinds. The movement source line must match its material, unit, amount and line number. At commit, each posted batch line has one establishment and an initialized position. Positive opening uses revisions `physical_version=1, version=1`. Zero opening uses `physical_version=0, version=1`, with null movement. The normal physical delta constraints continue after initialization. Audit retains the approved sign-off, source and decision evidence. Runtime can change batch metadata only through valid transitions and can replace lines while the batch is a draft. Its opening flag grant is guarded by the required establishment. [Manual opening ADR](../adr/016-manual-opening-establishment.md)

Opening preview/import is a draft only. Validate rows, duplicates, base units, physical evidence and approval before any posting. Establishments, positive physical movements, position opening flag, receipt, audit and batch finalization commit together. A batch of all zero quantities has no posting. New materials after cutover use the same independently approved opening workflow (zero allowed); normal operations require an established baseline. An already established material can only be reconciled, not reinitialized. Approval must validate all lines before commit. Source hash assists investigation; it is not a substitute for per-material uniqueness or idempotency. Retain sanitized evidence references; real spreadsheets live in company-controlled storage, not Git.

## 7. Identity and authorization persistence

Use ASP.NET Core Identity with UUID keys, explicitly mapped under `identity`. Do not implement custom password hashing. The package-generated schema and EF mappings, not a handwritten imitation, determine exact Identity metadata fields.

IMS-006 implements the framework mappings, role seeds, and `identity.admin_bootstrap` singleton. The singleton records the first administrator UUID and UTC provisioning time. IMS-007 adds server-side sessions. IMS-008 adds the permission catalogue and role mappings. [Identity persistence decision](../adr/004-identity-persistence.md)

| Table | Design |
|---|---|
| `identity.users` | Identity user columns (id, username/normalized username, password hash, security/concurrency stamps and supported lockout metadata); add display_name, is_active, authorization_version bigint, must_change_password, created/updated timestamps. Unique normalized username; email/phone only as needed for approved recovery. Never expose credential fields. |
| `identity.roles` | Identity role columns, immutable stable role code mapped to Management Approver, Factory Manager, Staff Viewer, Operational Viewer and System Administrator. |
| `identity.user_roles` | Standard composite PK(user_id,role_id); FK both. Role grants/revocations audited with authorization reference and before/after sets. |
| `identity.permissions` | `key str(128) PK`, `description str(200)`; seed exact keys from roles-and-permissions.md. |
| `identity.role_permissions` | PK(role_id,permission_key), FK role/permission. Seed reviewed matrix; no custom-role UI in MVP. |
| `identity.sessions` | `id uuid PK`, `user_id uuid FK`, `ticket_key_hash str(64) UQ`, `authorization_version`, `created_at`, `last_seen_at`, `idle_expires_at`, `absolute_expires_at`, `revoked_at?`, `revoked_reason?`. IMS-007 persists the hash of the random reference. The protected reference stays in the cookie. |
| Identity ancillary tables | User claims, role claims, external logins and tokens as required by configured Identity model. No alternative business permission grants via claims; disable unused login methods. |

Use predefined permission mappings as the sole business permission source, with role union and resource constraints. The API reads current session, account, role and permission state in one PostgreSQL statement. Serialize privilege changes and administrator-count checks using the transaction-scoped advisory lock shared with bootstrap. Acquire that lock before the sorted account row locks, then revalidate the acting session and grants. Role and status changes increment the affected authorization version and revoke sessions before commit. Runtime has `SELECT` on permission definitions and mappings, with membership `DELETE` scoped to `identity.user_roles` for the account security service. The scoped IMS-007 session grants remain in force. [ADR-010](../adr/010-staff-authentication.md) · [ADR-011](../adr/011-authorization-foundation.md)

## 8. Operation receipt and audit persistence

`control.operation_receipts`: `id uuid PK`, `actor_id uuid FK`, `client_operation_id uuid`, `action str(128)`, `payload_hash str(64)`, `hash_version smallint`, `result_metadata jsonb?`, `created_at ts`, `committed_at ts?`. UQ(actor_id,client_operation_id); lowercase hex SHA-256 fingerprint of canonical validated payload, action and contract version. A transaction-local claim may have null outcome until completion. Enforce at application commit boundary (and preferably a deferred constraint trigger re-reading the final row) that committed claims always have outcome/time; no independently committed pending or successful receipt. Persist minimal safe result references, not passwords or sensitive request bodies. Retain unique key and result for posted operation lifetime; if detailed results are pruned, keep a durable tombstone preventing reuse. See API design for canonicalization and recovery contract.

`control.audit_events`: `id uuid PK`, `actor_id uuid? FK`, `operation_receipt_id uuid? FK`, `scope str(16)` (business/security), `action str(128)`, `target_type str(64)`, `target_id str(128)?`, `recorded_at ts`, `reason str(1000)?`, `before_data jsonb?`, `after_data jsonb?`, `related_refs jsonb?`, `correlation_id uuid?`. Actor nullable only for explicitly identified system/security events; successful business events require actor and associated operation where applicable. JSON is a restricted versioned audit snapshot, not authoritative stock or permissions. Append-only; no ordinary update/delete privileges. Business audit and outcome commit with business operation; separate security logs for denied requests or errors do not imply posting. Retention, authorized export and privileged maintenance require company agreement. Audit is not claimed tamper-proof against database administrators.

IMS-007 creates audit storage. IMS-008 records grant/status changes in the same transaction and safe denial events separately. Runtime remains insert-only on `control.audit_events`. IMS-036 adds owner-defined `security_barrier` views `control.business_audit_events` and `control.security_audit_events`. Each filters one scope and omits the scope and receipt columns; runtime receives SELECT on the views only, with an index on `(scope, recorded_at, id)` ([ADR 025](../adr/025-audit-read-api.md), proposed). IMS-036/037 own typed queries. Use distinct business and security permissions with proposed Management-only business audit pending Q-03f.

Business receipts from IMS-014 require a successful outcome and matching audit event before commit. Runtime can insert only claim columns and can complete the claim once. New business audit events reference a pending receipt with matching actor and action. The narrowly scoped receipt trigger checks audit linkage as the owner, using a fixed search path and qualified tables. Runtime audit remains insert-only. The operation reader projects safe references and supports the older IMS-011 receipt envelope.

## 9. Transaction protocol, concurrency and idempotency

Default isolation READ COMMITTED with explicit row locks. All write paths (including opening, counts, corrections, archive, imports) follow the same protocol. No `SaveChanges` outside the orchestrated transaction for stock-affecting commands. EF Core uses one scoped context/connection and explicit transaction; use parameterized SQL for locks, deterministic ordering and consistent reads. Avoid detached entity overwrites from stale UI state.

1. Authenticate, parse and validate command shape; determine full affected actor/job/material/approval set from references without treating pre-lock reads as authoritative.
2. Start the transaction. For identity administration, take the security coordination advisory lock first. Lock the relevant account rows sorted by UUID and revalidate session state and current permission grants. Grant and status changes use the same account locks. Acquire security locks before the receipt's actor FK and before business locks.
3. Claim the actor-scoped operation key with `INSERT ... ON CONFLICT (actor_id, client_operation_id) DO NOTHING`. On conflict, use a subsequent statement to read the committed receipt with a new READ COMMITTED snapshot. Matching action and hash return the previous result after current resource visibility checks. A mismatched key returns conflict. A rolled-back claim leaves no receipt and an unhandled unique violation requires rollback.
4. Lock referenced jobs in ascending UUID order, then affected stock position rows in ascending UUID order. Writers share this order. Create material and position in one transaction. Take category/unit/supplier locks in their later groups so archive and posting serialize.
5. Lock dependents in this fixed order: materials, categories, units, suppliers, job_requirements, reservations, original stock_movements, issue_dispositions, stock_counts, opening_batches/lines, adjustment_requests, correction_requests/lines. Within each group sort by UUID. Lock mutable rows or immutable source rows where needed for serialization; position/job locks are the primary consistency boundary. All paths using dependent locks must respect order. Re-read dependent set; if changed, rollback and recompute. Avoid lazy loading during writes that acquires unexpected locks.
6. Validate active state, material precision, opening evidence, approver and request status, physical revision, demand and disposition capacity. Verify supplier and reviewed duplicate evidence under its lock for new receipts. Recheck authorization and present stock capacity for any permitted late entry. Stage all effects under the same coordinator, including H ≥ R ≥ 0, and write approval, balance, immutable movements/events, audit and operation result atomically.
7. Retry only transient contention (`40P01`, `40001` where applicable) by restarting whole transaction with bounded backoff and same operation ID; no retries for insufficient stock or stale approvals. Unknown commit result: recover via same key or authorized operation-status query. Never generate a fresh key automatically for same logical posting.

Example position invariant (illustrative SQL, not migration):

```sql
ALTER TABLE ims.stock_positions
  ADD CONSTRAINT ck_stock_positions_quantities
  CHECK (on_hand >= reserved AND reserved >= 0),
  ADD CONSTRAINT ck_stock_positions_revisions
  CHECK (physical_version >= 0 AND version >= 0);

SELECT material_id, on_hand, reserved, physical_version, version
FROM ims.stock_positions
WHERE material_id = ANY(@material_ids)
ORDER BY material_id
FOR UPDATE;
```

Position version advances for any affected state; physical_version only for physical postings. Row-local checks complement, not replace, aggregate validation. Database CHECK cannot enforce sums across rows; use transaction protocol and tests (and targeted deferred triggers only if justified). If current position does not match authoritative records, stop affected writes, investigate and rebuild derived projection under controlled maintenance with audit. A real physical discrepancy instead requires fresh count/approved adjustment. Do not create fictitious ledger history to repair projection bugs.

## 10. Constraints, indexes and reporting

Every FK uses restrictive deletion unless a documented Identity-only relationship requires a different policy. Index referencing columns for frequent joins and locking, but avoid redundant indexes covered by PK/UQ prefixes. The following are the initial workload-driven additions; measure actual query plans before adding more.

| Table | Index / constraint | Purpose |
|---|---|---|
| materials | UQ(code_key); (category_id,is_active,name) | Lookup and catalogue filtering; add normalized search expression only if needed. |
| suppliers | UQ(reference_key); (is_active,name,id) | Global normalized uniqueness and lifecycle filtering. Search uses bounded literal matching on name and display reference. |
| stock_movements | (material_id,position_physical_version,line_no); (posting_id,line_no) UQ; (requirement_id); (original_movement_id); (correction_line_id) | Ledger replay, job usage, corrections. |
| stock_postings | (effective_date,id); (recorded_at,id); (supplier_id,effective_date); unique source links | Movement history and deliveries. |
| job_requirements | UQ(job_id,material_id); (material_id,job_id) | Demand lookup and catalogue eligibility. |
| jobs | Unique external job key and scoped lifecycle/reference filters | Lookup of confirmed jobs with minimal identity. |
| Job revision tables | PK (job, revision) and (job, revision, requirement), unique operation receipt | Bounded snapshot lookup, same-job ownership and one revision per accepted operation. |
| reservations | (requirement_id,id); partial (requirement_id) WHERE remaining_quantity > 0 | Allocation history and outstanding demand. |
| reservation_events | (reservation_id,recorded_at,id); (issue_movement_id) | Replay and issue traceability. |
| issue_dispositions | (issue_movement_id,recorded_at,id); (original_disposition_id) | Effective returns/waste and correction bounds. |
| stock_counts | (material_id,recorded_at,id) | Reconciliation history. |
| adjustment_requests | (status,requested_at,id); partial UQ(count_id) WHERE status IN ('pending','posted') | Approval queue, prevent duplicate successful adjustment. |
| correction_requests / lines | (status,requested_at,id); (request_id,line_no) UQ; target movement/disposition indexes | Approval queue and compensation history. |
| opening_batches | (status,prepared_at,id), (prepared_at,id), UQ decision receipt | Approval queue and historical paging. |
| opening_lines | UQ(batch_id,material_id), UQ(batch_id,line_no), (material_id,batch_id) | Draft validation and historical references. |
| operation_receipts | UQ(actor_id,client_operation_id); (created_at,id) | Idempotency and restricted operation lookup. |
| audit_events | (scope,recorded_at,id); (target_type,target_id,recorded_at); (actor_id,recorded_at); (operation_receipt_id) | Restricted audit views. |
| sessions | UQ(ticket_key_hash); (user_id,revoked_at); (absolute_expires_at) | Session validation, invalidation and cleanup. |

Use parameterized SQL and bounded pagination; order by a stable unique tiebreaker. Reporting starts with ordinary SQL projections (EF no-tracking queries or explicit read-only views), not additional writable reporting tables. Proposed read models:

- `stock_status`: H, R, H−R, threshold, material/unit and opening/active state. Low-stock alert uses the agreed available-quantity threshold; label uninitialized stock separately.
- `movement_history`: physical posting/line, signed delta, effective date, recorded instant, actor and allowed source references. For a ledger period, opening plus in/out changes must equal closing, per material.
- `job_material_status`: original approved BOM, later approved revision, effective issues, usable returns, R, waste, authorized replacements/overruns and shortages. Preserve readiness and installation/handover as distinct concepts.
- `stock_reconciliation`: observed/expected count, physical revision, request/decision state and resulting movement.
- `stock_as_of`: reconstruct H and R with the same effective-date and recorded cutoff/snapshot policy, including the establishment state at cutoff. If no reservation history exists for that period, show historical on-hand only. Q-09/Q-12 decide month-end and restatement behavior. Preserve original recorded chronology and test late-entry cases.

Group quantities by material and unit. Keep report rows and print/export scope consistent. Current stock, low stock, date-range receipts/issues, job usage/shortages, returns/wastage and discrepancy/adjustment views use the same authorized basis.

Existing migrations protect exact scale, one position per material, approved opening evidence and receipt references. Q-01/Q-02/Q-07 need no schema narrowing, location entities or opening rewrite. Q-08 should start with a supplier-scoped locked lookup for the reviewed normalized reference policy. Review historical collisions, archived and supplier-less cases before indexing or adding any unique constraint. Q-12 may require occurrence-time and approval evidence, gated by the selected calendar or elapsed policy. No speculative columns or global unique delivery reference.

## 11. EF Core mapping and migration plan

Proposed placement:

```text
backend/src/Inventory.Infrastructure/
  Persistence/
    InventoryDbContext.cs
    Configurations/
      Catalogue/
      Inventory/
      Jobs/
      Reconciliation/
      Opening/
      Identity/
      Control/
    Migrations/
    Transactions/
    Queries/
  Identity/
  Auditing/
backend/tests/Inventory.IntegrationTests/
  Persistence/
  Inventory/
  Concurrency/
  Authorization/
```

One context/connection for business data and Identity where practical; use `IdentityDbContext` with UUID keys and explicit schema mappings, or share the same connection and transaction if contexts are deliberately separated. Domain entities stay framework-independent. Use `IEntityTypeConfiguration<T>` for keys, relationships, conversions, precision, checks, indexes and concurrency tokens. Map typed UUIDs via value converters (with appropriate comparers where necessary). Configure numeric without precision typmod and add range/scale checks; inspect generated DDL to verify no hidden rounding. Use UTC DateTime or DateTimeOffset mapped with Npgsql's UTC requirements. Map projections for reading only, do not attach view DTOs for update. Use explicit original-version checks for mutable entities; EF concurrency tokens supplement locks, not replace stock availability validation.

The following is a conceptual dependency order. Preserve verified migrations and use focused new ones only when the reviewed feature requires them.

1. Schemas, Identity tables, permissions/role mappings and security coordination singleton; controlled bootstrap administrator process (no default password).
2. Control operation receipts and audit tables; business catalogue, supplier and stock-position tables.
3. Jobs, requirements, reservations; counts, approvals, opening batches/lines; add correction targets after movement/disposition tables exist.
4. Stock postings/movements, reservation events, dispositions, opening establishments; add deferred-order FKs for cyclic optional references after all referenced tables exist. Ensure FK insertion order is feasible; insert requests before outputs, original movement before dependent return, receipt claim before events. No mandatory circular insert dependencies.
5. Named constraints and indexes, append-only privilege restrictions, read views and seeded reference data. Test generated migration against a clean PostgreSQL instance.

Keep migrations versioned and forward compatible. Test fresh and supported upgrade paths on disposable PostgreSQL, including previously committed receipts and exact historical quantities. Use separate DDL/runtime roles, private connectivity and an explicit release step. Restore isolates must reconcile ledger/projection, approvals and replay keys. Company-owned daily backups and per-record retention policy are distinct. See NFR-05, Q-11 and the infrastructure guide.

## 12. Planned database verification

These are planned integration cases, not test results. Run on PostgreSQL, not an in-memory EF provider. Validate exact constraints via direct SQL and business invariants via application commands.

| Test | Expected result | Trace |
|---|---|---|
| DB-T01 | Material creation produces exactly one zero, uninitialized position; duplicate normalized code rejected. | FR-MAT-01; DM-T17 |
| DB-T02 | Negative on-hand, reserved > on-hand, fractional precision beyond configured limit or nonfinite quantities rejected; no silent rounding. | BR-03/07; DM-T05 |
| DB-T03 | Receive 10, reserve 3, issue 2 => H=8,R=1,A=7; ledger and event projection reconcile. | DM-T01; WF-01 |
| DB-T04 | Two concurrent commands each issue/reserve 6 of 10; at most one succeeds. Test both separate and shared jobs. | BR-15; DM-T03 |
| DB-T05 | Concurrent identical operation claims produce one result/receipt; different payload with same key rejected. | DM-T15; NFR-09 |
| DB-T06 | Failure after partial changes rolls back postings, position, reservations, audit and receipt; same ID can safely retry. | DM-T14; AT-03 |
| DB-T07 | Multiple returns/waste concurrently cannot exceed original issue; waste alone creates no physical movement. | DM-T04; WF-03 |
| DB-T08 | Count followed by offsetting physical movements invalidates approval even when H is unchanged. Reservation-only change rechecks R. | DM-T07/08; WF-05 |
| DB-T09 | Self-approval denied; distinct approval posts once; repeated approval cannot create another adjustment. | DM-T06/16; AT-06 |
| DB-T10 | Zero opening creates establishment without movement; duplicate material opening in later batch rejected. | DM-T13; WF-08 |
| DB-T11 | A multi-material opening with an invalid line leaves every material uninitialized; no partial posting. | FR-IMP-01; WF-08 |
| DB-T12 | Cancel job and release all outstanding reservations atomically; issued quantities remain unchanged. | DM-T09; WF-06 |
| DB-T13 | Unsafe correction, dependent return or insufficient available stock fails without changing history. | DM-T11/12; UC-13 |
| DB-T14 | Foreign key/unit/requirement mismatches and deletion of used materials fail; archived source remains readable. | BR-12; DM-T17 |
| DB-T15 | Account revocation and direct viewer API requests prevent subsequent protected writes; no unauthorized replay. | DM-T20; RBAC-T12 |
| DB-T16 | Historical H/R replay reconciles against committed positions; opening zero and offsetting movements handled. | DM-T18; AT-08 |
| DB-T17 | Parallel multi-material commands lock in same order; test deadlocks/retries and concurrent catalogue archive. | BR-15; NFR-02 |
| DB-T18 | Database runtime role cannot update/delete immutable ledger/event/audit rows; migration role isolated. | FR-AUD-02; NFR-01 |
| DB-T19 | Fresh migration, supported upgrade and backup restoration preserve FK/check constraints, history and operation uniqueness. | AT-10; NFR-05/07 |
| DB-T20 | Synthetic 1,000-material/50,000-movement workload, 10 concurrent users: measure SRS p95 target of 2 s for routine search/balance and posting in a documented environment. | NFR-03 |

## 13. Decisions before schema extensions

| ID | Current disposition |
|---|---|
| DB-D01 | One position per material confirmed, without warehouses, bins, serial or batch tracking. |
| DB-D02 | Gate 1 bounded exact numeric retained. Company precision uses configuration. |
| DB-D03 | Stable keys for material, supplier and external job identity. Q-08 duplicate evidence is a separate supplier-scoped policy. |
| DB-D04 | Independent Director opening/count approval confirmed. Review exact write-off, late-date and exceptional job decision storage before migration. |
| DB-D05 | Verified zero and signed opening batch confirmed. Rehearse cutover dates, category limits and evidence. |
| DB-D06 | Live grant union and scoped session retained. New bundles require review, migration plan and projection tests. |
| DB-D07 | Retain current-day posting, original replay and immutable history. Agree Q-09/Q-12 report and date semantics before extending. |
| DB-D08 | Company-owned deployment and daily backup with 24-hour maximum data loss and 4–8 business-hour restore target. Final retention stays under review. |

See the [Gate 1 impact matrix](../requirements/company-validation.md#gate-1-implementation-impact) for changes requiring new contracts or migrations and their regression checks.

## 14. Next deliverable

`docs/architecture/api-design.md` will define resource paths, command endpoints, OpenAPI contracts, validation and error mapping, decimal-string representation, permissions, idempotency keys, operation recovery, pagination, filters and request/response examples. The database is not the public API: DTOs expose only authorized fields and hide internal tables, credential state and sensitive audit data. Maintain traceability through the existing use cases and acceptance tests.

## Revision history

| Version | Date | Summary |
|---|---|---|
| 0.1.0 | 2026-12-01 | Initial PostgreSQL logical/physical schema proposal, split ERDs, transaction protocol, indexes, migration and test plan. |
| 0.2.0 | 2026-12-06 | Reconciled job versioning, receipt and date policy gates, scoped data and restore requirements. |
