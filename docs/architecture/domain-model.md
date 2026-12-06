# IMS — Domain Model

**Version:** 0.2.0\
**Date:** 2026-12-06\
**Status:** Company-informed domain model and scoped Gate 2 design\
**Canonical path:** `docs/architecture/domain-model.md`  
**Project:** Shutter 2000 Plus Inventory Management System (NexaDigital, IS3200)

## 1. Purpose and authority

This document maps reviewed requirements to aggregate boundaries, operations and invariants. The [IMS-001 register](../requirements/company-validation.md) identifies company requirements and open policies. Section 8 and later workflows are planned unless supported by Gate 1 evidence.

Read alongside:

- [SRS](../requirements/SRS.md): functional requirements, BR-01–BR-15, acceptance criteria and Q-01–Q-12.
- [Inventory business rules](../requirements/business-rules.md): detailed movement semantics and BR-T scenarios.
- [Roles and permissions](../requirements/roles-and-permissions.md): permission keys and conditional authorization.
- [Use cases](../requirements/use-cases.md): UC-01–UC-14 and WF-01–WF-10.
- [System architecture](system-architecture.md): modular monolith, dependency boundaries, PostgreSQL transaction strategy and identity design.

The company confirmed single-location usable stock, immediate reservation, verified manual opening, independent Director opening and count adjustments, and minimal job identity. The activation interaction, approval exceptions and later date semantics remain under review. Preserve traceability to the current business rules.

## 2. Ubiquitous language

| Term | Meaning |
|---|---|
| Material | A distinct stock item, identified independently of its editable name or code. |
| Unit of measure | The approved base quantity unit and permitted precision for a material. |
| On-hand (H) | Usable physical stock represented by committed movement lines. |
| Reservation | A job-specific commitment of available stock, not a physical movement. |
| Reserved (R) | Sum of unconsumed and unreleased allocations. |
| Available (A) | H − R; stock that is not committed to existing reservations. |
| Job | Inventory-related work order linked to an externally authorized job card. Not a sales order or invoice. |
| Requirement | A quantity of a material needed by a job. |
| Issue | Transfer of usable stock out of the storeroom to a job or approved non-job purpose. |
| Return | Verified reusable material restored to usable stock, referencing an original issue. |
| Disposition | A recorded outcome of issued material, such as post-issue waste; not necessarily a physical stock movement. |
| Count | Immutable observation of physical stock with a snapshot of expected stock. |
| Adjustment | Approved movement reconciling recorded and verified stock quantities. |
| Correction | Approved compensating record, linked to an original posted record. |
| Posting | Atomic committed business operation containing one or more physical movements and/or reservation/disposition events. |
| Projection | Derived current balance or reporting view; never a substitute for its authoritative records. |

## 3. Capability and aggregate map

The modules below are logical boundaries inside the modular monolith. They share a database and may participate in one atomic application transaction. Aggregate roots protect their own behavior; they do not imply separate databases or independent commits.

| Capability | Principal aggregate roots / ownership | Responsibilities |
|---|---|---|
| Catalogue | Material, MaterialCategory, UnitOfMeasure | Item identity, base unit, threshold, lifecycle and classification. |
| Suppliers | Supplier | Supplier details and historical receipt reference. |
| Inventory | StockPosition (transactional projection), StockPosting | Physical ledger, availability checks, quantity effects, movement references. |
| Jobs | Job, with JobMaterialRequirement and Reservation children | Job lifecycle, demand, allocations, releases and closure. |
| Reconciliation | StockCount, AdjustmentRequest, CorrectionRequest | Observation, approval, current-state checks and compensating operations. |
| Data exchange | OpeningBatch | Verified opening preparation, independent approval, duplicate prevention. |
| Identity & access | StaffAccount, Role, Permission (identity/application boundary) | Named accounts, role grants, current authorization; ASP.NET Core Identity adapter. |
| Audit & reporting | AuditEvent, OperationReceipt, read models | Immutable evidence, safe replay and derived reports. |

StockPosition is a mutable, lockable consistency participant, not the authoritative history. StockPosting is immutable once committed. Reservation and issue-disposition history are append-only; cached quantities may be maintained within the same transaction. The proposed roots are implementation boundaries for discussion, not a requirement to create a repository for every class.

```mermaid
flowchart LR
    Catalogue[Catalogue] --> Inventory[Inventory]
    Suppliers[Suppliers] --> Inventory
    Jobs[Jobs] <--> Inventory
    Reconciliation[Reconciliation] --> Inventory
    Opening[Opening migration] --> Inventory
    Identity[Identity and access] --> Application[Application command handlers]
    Application --> Catalogue
    Application --> Jobs
    Application --> Reconciliation
    Application --> Opening
    Application --> Inventory
    Inventory --> Audit[Audit and reporting]
    Jobs --> Audit
    Reconciliation --> Audit
```

## 4. Conceptual relationships

The following diagram shows domain relationships rather than database columns. Some links are optional depending on movement type. In particular, a non-job issue has an authorized purpose instead of a JobId; a supplier is associated with a receipt where applicable. IDs refer across roots rather than loading entire entity graphs.

```mermaid
erDiagram
    MATERIAL_CATEGORY ||--o{ MATERIAL : classifies
    UNIT_OF_MEASURE ||--o{ MATERIAL : measures
    MATERIAL ||--|| STOCK_POSITION : projects
    SUPPLIER o|--o{ STOCK_POSTING : supplies
    STOCK_POSTING ||--|{ STOCK_MOVEMENT : contains
    MATERIAL ||--o{ STOCK_MOVEMENT : affects
    JOB ||--o{ JOB_MATERIAL_REQUIREMENT : defines
    MATERIAL ||--o{ JOB_MATERIAL_REQUIREMENT : requires
    JOB_MATERIAL_REQUIREMENT ||--o{ RESERVATION : allocates
    RESERVATION ||--|{ RESERVATION_EVENT : records
    JOB o|--o{ STOCK_MOVEMENT : relates
    STOCK_MOVEMENT ||--o{ ISSUE_DISPOSITION : source_issue
    MATERIAL ||--o{ STOCK_COUNT : observed
    STOCK_COUNT ||--o{ ADJUSTMENT_REQUEST : supports
    ADJUSTMENT_REQUEST o|--o| STOCK_POSTING : posts
    CORRECTION_REQUEST o|--o| STOCK_POSTING : posts
    OPENING_BATCH ||--|{ OPENING_LINE : contains
    MATERIAL ||--o{ OPENING_LINE : establishes
```

`StockPosting` in this diagram specifically represents a **physical posting**, containing at least one signed movement line. Reservation-only, zero-opening and waste-disposition-only operations do not need dummy movement rows; they retain their own event/operation identifiers, operation receipts and audit records. A mixed operation can contain both physical and nonphysical effects. Source links and exact cardinalities will be refined in the ERD (including posting-to-opening-line mappings, correction targets, users and historical snapshots).

## 5. Value objects and domain types

Use C# records or immutable types where equality is based on value. Do not use EF Core or HTTP types in `Inventory.Domain`. Type names are proposals; use one consistent naming convention during implementation.

| Type | Representation and rules |
|---|---|
| MaterialId, JobId, PostingId, etc. | Stable typed identity; proposed GUID-backed IDs. Physical ID type and generation policy belong in database design. |
| ActorId | Stable account identifier from authenticated context, never arbitrary client identity. |
| MaterialCode | Trimmed nonempty display code with a consistently normalized uniqueness key. Proposed global uniqueness including archived items; confirm migration mappings. |
| JobCardReference | Nonempty business reference; unique under agreed normalization, separate from JobId. |
| SupplierReference | Internal business reference exposed as API code. Trim and normalize the display value to NFC, then use an invariant uppercase key. A stable supplier UUID identifies historical links. |
| Quantity | Exact nonnegative decimal with explicit material/unit context; positive for movement or allocation; zero permitted for count/opening/balance. |
| SignedQuantity | Nonzero signed decimal for physical ledger effects; derived from validated operation type. Not a user-editable balance delta. |
| QuantityPrecision | Allowed decimal places for a material in its base unit; reject excessive scale and overflow, never silently round. |
| StockAmounts | Immutable snapshot of H and R; A calculated, never independently set. Enforce H >= R >= 0. |
| EffectiveDate | Asia/Colombo business date. New stock commands use the current date until a reviewed Q-12 late-entry policy ships. |
| RecordedAt | Server UTC instant separate from effective date, optional physical occurrence evidence, approval and commit time. |
| OperationId | Unpredictable client-generated operation identifier; durable uniqueness scoped to actor. |
| Reason | Nonempty reason for controlled actions where required; bounded length and sanitized output. |
| StockVersion | Monotonic physical-movement revision detecting changes even when net H is unchanged. |

Quantities are compatible only for the same material identity and base unit. Use exact decimals with configured precision. Company continuous quantities use at most two decimal places and count-based units normally integers. Staff convert purchases manually. Preserve generic support through six places and historical quantities. Use decimal strings for transport.

## 6. Catalogue and suppliers

### 6.1 Material (root)

Fields: Id, Code, Name, CategoryId, BaseUnitId, AllowedDecimalPlaces, LowStockThreshold?, Notes?, IsActive, audit metadata. Methods: `Create`, `Rename`, `ChangeCategory`, `SetThreshold`, `ChangeUnitBeforeHistory`, `Archive`, `Reactivate` (subject to approved policy).

Invariants:

- Unique normalized code, valid category and unit, threshold nonnegative and in the base unit.
- A used base unit or precision cannot be changed to reinterpret historic quantities. Use controlled migration/new identity when required by BR-12.
- Archive requires H=R=0 and no unresolved stock operation or active approved demand that would require further posting (enforced in IMS-019/020 and triggers).
- Historical movement references remain resolvable; do not hard-delete or reuse a material identity.
- Creation establishes a zero StockPosition and uninitialized opening state in the same application transaction. No normal stock posting before baseline confirmation.

### 6.2 MaterialCategory, UnitOfMeasure and Supplier

Categories and units have stable IDs, normalized codes, lifecycle and revision metadata. Categories also have unique names. Units have a unique symbol, a name and a maximum precision from zero to six. Preserve the meaning of a used unit and keep archived options resolvable for historical material records. Avoid unapproved unit conversions.

A supplier has a UUID, internal reference, name, optional contact name, phone, email and notes, and versioned active metadata. Archive freezes the supplier and reserves its reference. New routine receipts require an active supplier when linked. The posting header keeps the UUID and delivery reference, so archive and edits preserve committed receipt links. Contact visibility and any future address field remain subject to company review. [Supplier catalogue ADR](../adr/017-supplier-catalogue-scope.md)

Trace: FR-MAT-01–04, FR-SUP-01, FR-ADM-01, BR-07/12/13, UC-09.

## 7. Inventory, movements and postings

### 7.1 StockPosition

A pre-created row/consistency participant per material, containing MaterialId, OnHand, Reserved, PhysicalVersion, OpeningEstablished and a separate projection Version. Available is derived. The stock planner validates the complete set of exact effects against locked state. PhysicalVersion advances once per physical posting affecting the item, including offsetting movements. Reservation-only effects advance the projection Version and use the same position lock. Approval separately checks current reservations. [Transaction kernel ADR](../adr/015-stock-transaction-kernel.md)

### 7.2 StockPosting and StockMovement

A committed StockPosting groups signed physical movement lines with PostingId, OperationId, actor, effective date, recorded UTC instant, reason/context and source references. Each StockMovement has MovementId, PostingId, MaterialId, QuantityDelta, MovementKind, optional JobId, requirement/reservation association where relevant, original movement/disposition/correction references and appropriate supplier/delivery context. Store immutable unit identity or snapshot as needed for historical interpretation. Receipt supplier/delivery information may be header- or line-level depending on the posting contract; define one source of truth in the ERD. Multi-line requests are atomic.

| Physical movement kind | Signed effect | Required context |
|---|---:|---|
| Opening | +q | Approved opening batch and material line; zero documented without a positive movement. |
| Receipt | +q | Verified usable delivery, established opening, reference and active supplier or emergency explanation. New evidence reuse policy follows Q-08. |
| Issue | −q | Active job and requirement, or authorized non-job purpose; explicit reservation consumption if reserved. |
| ReusableReturn | +q | Original issue, verified usable condition and remaining disposition capacity. |
| InStockWaste | −q | Verified unusable stock, reason, Director-approved write-off and enough A after resolving allocation conflict. |
| Adjustment | +q or −q | Approved current reconciliation request. |
| Compensation | +q or −q | Approved correction, target and reason; effect derived from target and validated plan. |

### 7.3 Quantity effects

| Command | ΔH | ΔR | ΔA |
|---|---:|---:|---:|
| Receive q | +q | 0 | +q |
| Reserve q | 0 | +q | −q |
| Release q | 0 | −q | +q |
| Issue reserved q | −q | −q | 0 |
| Issue unreserved q | −q | 0 | −q |
| Return usable q | +q | 0 | +q |
| In-stock waste q | −q | 0 | −q |
| Post-issue waste q | 0 | 0 | 0 |
| Approved adjustment d | d | 0 | d |
| Compensation | Derived | Derived | Derived |

An approved compensation must maintain all invariants and preserve original history. Reservation changes, job closure, count observations and post-issue dispositions are distinct records; never insert a zero-quantity stock movement merely to represent them. Each committed operation is identifiable even when it has no physical posting.

Trace: FR-STK-01–08, BR-01–08/11/15, UC-01–04/13.

## 8. Jobs, requirements and allocation

### 8.1 Job root and requirement children

IMS-019 persists the internal JobId, unique existing external JobCardReference, short title, lifecycle status and optimistic job revision. Draft represents an externally confirmed job. The stable job/material requirement identity retains the base unit and precision. Create revision 1 and append a complete immutable snapshot on each draft edit. The line version is the snapshot number where the line last changed. Copy unchanged lines with their prior versions. A null expected line version explicitly adds a missing material. Removal and identity rename have no draft command.

Draft accepts active materials whose opening is still pending. Archive may leave an inactive material in an existing draft where stock and approval rules permit it. Historical line identity and quantity remain readable. Routine edits target an active material. The current job pointer moves forward under lock, while both approved pointers remain null at this stage. See [ADR-019](../adr/019-job-draft-revisions.md) for first-approved and later BOM constraints.

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Active: Reviewed sign-off and immediate allocation
    Draft --> Cancelled: Cancel with reason
    Active --> Completed: Installation and handover verified, reconcile and release
    Active --> Cancelled: Reconcile and release
    Completed --> [*]
    Cancelled --> [*]
```

Draft preparation has no stock effect. Factory Manager authenticates digital sign-off (optional external `signOffReference`, `Q04-D3`; self-prepared BOM approval permitted per `Q04-D2`). Confirmed atomic activation (`Q05-D1`–`D5`, [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md)) freezes the approved BOM revision, creates maximum eligible initial allocations (`min(required, available)`), records shortages and transitions Draft → Active in one transaction with no awaiting-allocation state. Normal new issues/allocations require Active. Ordinary completion follows installation/handover under Factory Manager digital authorization after supervisor confirmation (`Q04-D4`, IMS-023), cancellation requires a reason, and both atomically release unused allocations (`Q05-D6`). Historical authorized returns/corrections preserve terminal state.

### 8.2 Reservation and ReservationEvent

Reservation: ReservationId, RequirementId, MaterialId (consistent with requirement), allocated quantity, remaining quantity or derived values, creation details. Multiple allocations against a single requirement are allowed. ReservationEvent: immutable event ID, ReservationId, kind (Allocated, Released, Consumed, approved compensating event where applicable), quantity, OperationId, actor/time, related issue ID where consumed. A fully consumed/released reservation remains historical and has zero outstanding quantity. Partial consumption and release may both occur; do not force a misleading final state when both happen.

Remaining equals allocated minus consumed minus released plus approved compensations. Bounds apply to the original valid allocation and the current state. For initial or later allocation under locks, q ≤ A and the approved unallocated requirement. Factory Manager chooses priorities and explicitly delegates release/reallocation. Allow partial allocation with shortage visibility. Only the same job's reservation can be consumed by an issue. Explicit mixed lines are atomic. Usable returns restore general availability.

IMS-020 implements `Reservation` and `ReservationEvent` with `allocated` and `released`, and IMS-021 enables `consumed` linked to `issue_movement_id` (`compensating_restore` and `compensating_release` remain reserved and fail closed until IMS-029). `Reservation.Reconciles` verifies `allocated - released - consumed == remaining`, and `SettledQuantity` represents `allocated - remaining`. Authoritative `EffectiveNetIssued` is computed from committed job issues minus reusable returns by `ims.effective_net_issued` in capacity checks (`U = max(0, Q - I - S)`) and reservation reads. `Reservation` carries `JobId` and `MaterialId` constrained to its immutable `JobRequirement`, and `ReservationEvent` carries `PositionVersion` matching `StockPosition.Version`. See [ADR-020](../adr/020-stock-reservations-and-activation-gate.md), [ADR-021](../adr/021-source-aware-stock-issues.md) and [ADR-022](../adr/022-confirmed-job-activation-and-sign-off.md).

### 8.3 Job readiness read model

For each requirement:

- Effective net issued I = effective issue quantity − usable returns (incorporating approved issue/return reversals exactly once).
- Unallocated U = max(0, RequiredQuantity − I − RemainingReservation).
- Remaining issue demand D = max(0, RequiredQuantity − I). D includes units still held in reservation. IMS-023 exposes both U and D per approved material.
- Show remaining unallocated shortage after initial allocation. Show any currently coverable amount as a separate availability indicator, because multiple jobs can compete for the same free stock.
- Show `Covered`, `PartiallyCovered`, or `Unallocated` as derived demand indicators, not persistent lifecycle states. Distinguish fully issued from merely reserved.
- Post-issue waste stays in I and is shown separately from usable returns. Compare the first approved BOM, later approved revisions, issues, returns, waste and separately approved replacement/overrun. Waste requires staff readiness review even when U = 0. Missing Q-06 approvals keep applicable exceptional commands disabled.
- A requirement reduction below committed quantity is blocked unless excess reservations are released or a documented, specifically authorized exception addresses the excess. Exceptions never bypass H >= R >= 0.

Draft readiness has no approved commitments. Active readiness uses the current approval and preserves the first approval for comparison. Terminal readiness reports historical consumption from current issue and return evidence with inactive obligations. Closure keeps a separate immutable reviewed snapshot. IMS-023 ordinary completion uses net issues equal to approved demand and digital handover evidence. Ordinary Active cancellation requires zero net issued per material. Q05-D6 settles all outstanding reservations in the same transaction. [Closure ADR](../adr/024-job-readiness-and-normal-closure.md)

Trace: FR-JOB-01–06, BR-02–04/14, UC-02/03/10/11, WF-01/02/06.

## 9. Issue dispositions and corrections

### 9.1 IssueDisposition

IMS-022 records each verified reusable return against the original issue and its job when present. The positive physical movement and its immutable disposition commit together with actor, time, exact quantity and reason. Measure verified usable length in aggregate. For guide rails, bottom bars and slats, the 1.00 m continuous-piece guidance supports staff decisions about fit and condition. Return lines use the original unit and applicable precision. Job reservations and BOM revisions stay as recorded. The future post-issue waste event uses the same source capacity without a physical movement. [Reusable returns ADR](../adr/023-reusable-returns-and-issue-dispositions.md)

Under locks, cumulative effective returns plus post-issue waste cannot exceed the effective original issue. Reject the wrong material/job and stale or excessive disposition. In-stock write-off instead uses current usable stock and a bounded Director-approved request. Keep decisions on universal approval, thresholds and independent overrun/replacement in Q-06 and IMS-028.

### 9.2 CorrectionRequest (root)

Fields: RequestId, target record/type, proposed compensation plan, reason and supporting evidence, requested actor/time, relevant source versions/references, Status, decision actor/time/reason and committed posting/event reference. Pending -> Posted or Rejected; stale plans cannot be blindly approved. Explicitly validate scope, actor separation, current dependencies and balances before commit. A request is never a ledger mutation; approval and compensation commit together. Preserve original and correcting records.

Proposed conservative MVP policy to refine BR-08:

| Original event | Supported approach |
|---|---|
| Receipt / in-stock waste | Full or partial approved compensation up to remaining uncorrected quantity, only if evidence establishes recording error and current invariants permit. |
| Unreserved issue | Approved compensation of undisposed effective quantity, validating job/requirement implications and physical evidence. |
| Reserved issue | Require explicit plan for stock restoration and reservation treatment. Do not automatically re-reserve; permit release/explicit reallocation only for eligible active jobs. Reject plans with unresolved dependencies. |
| Reusable return | Reverse only if currently available stock and original issue/disposition capacity remain consistent; link both compensating movement and disposition effect. |
| Post-issue waste | Approved disposition correction without physical movement; if stock is actually reusable, use a separate verified return after correcting the disposition. |
| Opening / adjustment | Preserve original baseline and count evidence. Use fresh approved reconciliation or a specifically linked approved compensating correction; never overwrite history. |
| Reservation-only event | Use normal authorized release or new allocation where valid, not a physical stock movement. |

Do not implement a generic unrestricted `ReverseAnyMovement`. If a dependent transaction prevents a safe correction, reject and reconcile through an explicit approved sequence. Exact supported correction combinations and evidence standards need team and company agreement (Q-05/Q-06/Q-07); a limited safe correction implementation must still satisfy FR-STK-07. No automatic reversal of a closed job lifecycle.

## 10. Counts, approvals and opening migration

### 10.1 StockCount (immutable observation)

Fields: CountId, MaterialId, ObservedQuantity, ExpectedOnHand, PhysicalVersionAtCount, CountedBy, CountedAt, RecordedAt, Notes. Difference = ObservedQuantity − ExpectedOnHand. Count can be zero and observed quantity can be below reservations; it is evidence, not a write to the ledger. A count with no difference requires no adjustment.

### 10.2 AdjustmentRequest (root)

Fields: RequestId, CountId (or agreed reconciliation evidence), material, signed discrepancy, reason, requester/time, source version, status, approver/time, decision reason and posted movement reference. Proposed state model: Pending -> Posted or Rejected. Approval uses `adjustments.approve` and distinct actor. The recorded difference is not recalculated from stale state without renewed evidence and authorization. Verify no physical posting since count, even if the net balance is unchanged. Revalidate current R before approval. If observed H < R, resolve reservations by authorized release/reallocation first, without modifying the observation. Prevent more than one successful adjustment for the same reconciliation evidence. A stale request remains blocked and is rejected/superseded with a new request under the proposed workflow.

```mermaid
stateDiagram-v2
    [*] --> Pending
    Pending --> Posted: Distinct approver and valid atomic posting
    Pending --> Rejected: Reject or supersede with reason
    Posted --> [*]
    Rejected --> [*]
```

Apply equivalent approval semantics to CorrectionRequest. Do not persist an intermediate Approved state which can become detached from a failed ledger posting. A decision cannot be edited after finalization; later corrections are separate records.

### 10.3 OpeningBatch and OpeningLine

OpeningBatch: BatchId, approved baseline date, source reference/hash where appropriate, preparer, approval metadata, status (Draft, Pending, Posted, Rejected), lines, operation reference. OpeningLine: material, validated quantity, base unit, source row/reference, posted movement reference if quantity >0. A zero baseline is explicitly documented and establishes opening state without a dummy physical movement. Each material has at most one initial baseline under the MVP cutover policy; a repeat import must not double stock. No normal posting before material opening is established. Draft/preview does not change stock. Approval requires signed-off source/physical count and a distinct authorized approver; atomic posting establishes all validated opening lines or none. Reject duplicates, changed units, unapproved source data and invalid quantities. Subsequent stock differences use adjustment, not a new opening. No invented historic transaction imports.

Gate 1 supports verified zero or positive initial establishment, including new catalogue entries. Use manual category batching and a distinct Director with signed count-sheet evidence before live use. Store observation date, effective business date and actual approval/recording separately. Optional imports only prepare drafts.

The initial opening transition advances projection revision to 1 for every approved line. Its physical revision is 1 for positive stock and remains 0 for an approved zero. Both transitions preserve reserved quantity at zero. Persisted establishment evidence distinguishes a verified zero from a pending position. [Manual opening ADR](../adr/016-manual-opening-establishment.md)

Trace: FR-REC-01–04, FR-IMP-01/02, BR-09/10/11, UC-05/12/13, WF-04/05/08.

## 11. Identity, audit and operation receipts

Keep ASP.NET Core Identity and session implementation in Infrastructure, with orchestration in Application/API. Domain records retain stable ActorId. The [roles specification](../requirements/roles-and-permissions.md) governs Gate 1 and future company access. Live grant unions preserve independent actor checks. Deactivation preserves historical actor references, with role and permission changes audited.

AuditEvent: immutable EventId, ActorId, action, target kind/id, UTC timestamp, OperationId/correlation where applicable, permitted reason, relevant before/after data and linked record IDs. Separate business and security scopes. No credentials, authentication tokens or unnecessary personal information. Business audit event commits with the command; failed authorization/security diagnostics are not evidence of successful stock posting.

OperationReceipt: actor-scoped OperationId, action, canonical request fingerprint, committed result references and safe response metadata, recorded time. Application/Infrastructure concern, not a material movement. Same actor/action/key/payload returns prior committed result after current authorization checks; conflicting payload reuse fails. Receipt, movement, events and audit commit atomically. Do not create a success receipt for failed validation. Retention must preserve safe replay of posted operations.

## 12. Consistency boundaries and orchestration

Domain entities validate local invariants; application handlers coordinate cross-aggregate invariants and authorize the actual actor; Infrastructure enforces transaction isolation, locks and durable constraints. Do not design aggregate roots as independent database transactions.

| Command | Participants in one atomic transaction |
|---|---|
| Receive | Material/position, physical posting, operation receipt, audit; validate supplier. |
| Approve/activate and allocate | Job, reviewed requirement version and first approval evidence, all affected reservations/events and locked material positions, receipt and audit. |
| Reserve/release | Job/requirement, reservation/events, position, operation receipt and audit. |
| Issue | Job/requirement where applicable, position, reservation/events if reserved, physical posting, operation receipt, audit. |
| Return/waste | Original issue and effective dispositions, position where applicable, job/requirement context, event/posting, receipt, audit. |
| Record count | Current locked position snapshot, observation, receipt/audit as required. No stock effect. |
| Approve adjustment | Request, count and current physical version, position, distinct approver, posting, receipt, audit. |
| Approve correction | Request, target and dependent records, affected job(s)/positions, compensation, receipt, audit. |
| Close/cancel | Job, all affected requirements/reservations and positions, release events, lifecycle decision, receipt, audit. |
| Approve opening | Batch/lines, all affected materials/positions, opening evidence/postings, receipt, audit. |
| Archive material | Material/position and eligibility dependencies, change and audit. Coordinate with other writers. |

Follow architecture §7: determine affected set, claim operation ID, lock jobs in stable sorted order, then material position rows in stable sorted order, then dependent reservations, issue/disposition and approval rows in a consistent order. Re-read state and permissions within the transaction; if the affected set changes, abort and re-evaluate instead of extending lock order. All writers use the same protocol. Exact dependent-lock ordering and safe idempotency conflict handling belong in database design. Do not trust an earlier UI snapshot. Check H >= R >= 0, demand/disposition limits, unique references and current status before commit. For multi-line operations simulate/validate all effects under lock and commit all or none. No success response until commit.

```mermaid
sequenceDiagram
    participant Handler as Application handler
    participant DB as Transaction / locks
    participant Job as Job + allocations
    participant Stock as StockPosition
    participant History as Posting / events / audit
    Handler->>DB: Claim operation and lock affected records
    Handler->>Job: Validate active job and own reservation
    Handler->>Stock: Validate and apply H/R effects
    Handler->>Job: Consume reservation and record event
    Handler->>History: Append issue and audit; save outcome
    Handler->>DB: Commit all changes
    DB-->>Handler: Committed result
```

This sequence is conceptual; actual ordering must avoid exposing partially applied effects. An exception rolls back all writes. Bounded retries of the whole idempotent transaction are allowed for transient database contention, not business conflicts. Projection repair from authoritative history requires controlled reconciliation; do not manufacture movements to hide a software projection error.

## 13. Domain implementation conventions

Suggested namespaces in the existing four-project structure:

```text
backend/src/Inventory.Domain/
  Shared/                 # IDs, quantities, errors, time types
  Catalogue/              # Material, UnitOfMeasure, MaterialCategory, Supplier
  Inventory/               # StockPosition, StockPosting, StockMovement, IssueDisposition
  Jobs/                    # Job, requirement, Reservation, ReservationEvent
  Reconciliation/          # StockCount, AdjustmentRequest, CorrectionRequest
  Opening/                 # OpeningBatch, OpeningLine
  Auditing/                # AuditEvent contract where appropriate
backend/src/Inventory.Application/
  Features/                # Commands/queries by business capability
  Abstractions/            # Transactions, actor, clock, persistence interfaces
```

Use private setters and purposeful methods for state transitions. Keep rule calculations pure when possible. Avoid adding a generic repository, mediator or event bus by default. Domain events here mean durable business facts where history is required; no asynchronous broker or full event-sourcing framework is implied. Application handlers create operation-scoped outcomes and audit data; use direct orchestration and one unit of work. Read models return minimal permission-scoped DTOs; do not serialize mutable domain aggregates to API consumers.

Suggested error categories (API HTTP mapping deferred): InvalidQuantity, InvalidPrecision, InsufficientAvailableStock, ReservationOwnershipMismatch, RequirementExceeded, InvalidJobState, DispositionLimitExceeded, OpeningNotEstablished, StaleCount, ReservationConflict, SelfApprovalDenied, AlreadyDecided, CorrectionDependencyConflict, OperationKeyConflict. Preserve distinction between authorization failures and business-rule failures. Do not disclose unauthorized record details in errors.

## 14. Verification and traceability

These are planned tests, not execution results. Existing BR-T, AT and WF IDs remain canonical. Domain unit tests cover pure state transitions/calculations; real PostgreSQL integration tests cover concurrency, atomicity, idempotency and relational constraints.

| Domain test | Scenario / expected behavior | Trace |
|---|---|---|
| DM-T01 | Receive 10; reserve 3; issue 2 reserved => H/R/A=8/1/7. | BR-01–04; UC-01–03 |
| DM-T02 | Issue 8 unreserved with H/R/A=10/3/7 => reject unchanged. | BR-03/04; WF-02 |
| DM-T03 | Two jobs each request 6 against 10 => no aggregate overspend. Test real concurrent transactions. | BR-15; WF-09 |
| DM-T04 | Issue 3; return 1; record waste 1; another return 2 => reject, no second deduction. | BR-05/06; WF-03 |
| DM-T05 | Fractional piece or excessive decimal scale => reject; valid decimal length accepted. | BR-07; FR-MAT-02 |
| DM-T06 | Count 8 against 10 => no mutation until distinct approver posts −2 once. | BR-10; WF-04 |
| DM-T07 | Count then +2 receipt and −2 issue => H unchanged but version stale; reject approval. | FR-REC-03; WF-05 |
| DM-T08 | Count less than reservations => block adjustment until authorized conflict resolution. | BR-03/10 |
| DM-T09 | Cancel active job with unused reservation => release, no automatic return of issued stock. | BR-14; WF-06 |
| DM-T10 | Authorized return to closed job => update stock/history without reopening. | BR-05/14; UC-04/11 |
| DM-T11 | Correct receipt while insufficient available quantity => reject; original unchanged. | BR-08; UC-13 |
| DM-T12 | Reverse reserved issue with unresolved dependent disposition => reject; no automatic allocation. | BR-08; UC-13 |
| DM-T13 | Approved zero opening => initialized, no physical zero movement; duplicate opening fails. | BR-09; WF-08 |
| DM-T14 | Failed line in multi-line command => all effects and success receipt rolled back. | FR-STK-08; BR-15 |
| DM-T15 | Retry identical operation after response loss => one committed posting; changed payload fails. | BR-15; NFR-09 |
| DM-T16 | Same actor requests and approves adjustment/correction => deny, regardless of multiple roles. | UC-05/13; permission specification |
| DM-T17 | Change used base unit or archive with remaining stock => reject. | BR-12; FR-MAT-04 |
| DM-T18 | Replay event history => projected H and R reconcile; historical availability requires reservation events. | BR-01/02/11; FR-RPT-02 |
| DM-T19 | Post-issue waste makes actual readiness uncertain even if unallocated demand is zero. | BR-06; Q-06 |
| DM-T20 | Direct API posting by viewer or revoked operator => denied; no mutation. | FR-AUTH-02; WF-07 |

## 15. Design decisions and implementation gates

| ID | Current disposition |
|---|---|
| DM-D01 | Company confirmed one usable stock position per material (Q-02). |
| DM-D02 | Exact generic quantity ceiling retained with configured company precision (Q-01). |
| DM-D03 | Immutable physical history and audited corrections retained. |
| DM-D04 | Minimal job identity, original approved BOM and immediate partial allocation confirmed. Approve activation interaction before enabling (Q-04/05). |
| DM-D05 | Bound corrections and exceptions require reviewed combinations, including write-off, replacement and overrun (Q-06, IMS-028). |
| DM-D06 | Independent Director opening and count approval confirmed. Apply reviewed scope to other approvals (Q-03/06/07). |
| DM-D07 | Verified opening including zero confirmed with signed observation evidence and separate posting dates (Q-07). |
| DM-D08 | Preserve current Colombo date gate while Q-12 policies and historical report semantics remain open. |
| DM-D09 | Reconstruct historical availability only from matched physical and reservation streams (Q-09/12). |

See [database design](database-design.md) for persistence and the [readiness assessment](../requirements/company-validation.md#gate-2-transaction-readiness) for IMS-019/020 sequencing.

## Revision history

| Version | Date | Summary |
|---|---|---|
| 0.1.0 | 2026-12-01 | Initial conceptual domain model, consistency contracts, correction policy and ERD handoff. |
| 0.2.0 | 2026-12-06 | Reconciled approved BOM versions, allocation, dispositions and company controls. |
