# IMS — Domain Model

**Version:** 0.1.0  
**Date:** 2026-12-01  
**Status:** Proposed technical baseline; company validation and team review pending  
**Canonical path:** `docs/architecture/domain-model.md`  
**Project:** Shutter 2000 Plus Inventory Management System (NexaDigital, IS3200)

## 1. Purpose and authority

This document translates the existing requirements into a technology-independent inventory domain model suitable for implementation in `Inventory.Domain` and orchestration in `Inventory.Application`. It defines concepts, aggregate boundaries, state transitions, invariants, operations and persistence contracts. It is not a physical database schema or API contract.

Read alongside:

- [SRS](../requirements/SRS.md): functional requirements, BR-01–BR-15, acceptance criteria and Q-01–Q-12.
- [Inventory business rules](../requirements/business-rules.md): detailed movement semantics and BR-T scenarios.
- [Roles and permissions](../requirements/roles-and-permissions.md): permission keys and conditional authorization.
- [Use cases](../requirements/use-cases.md): UC-01–UC-14 and WF-01–WF-10.
- [System architecture](system-architecture.md): modular monolith, dependency boundaries, PostgreSQL transaction strategy and identity design.

The initial interview supports the need for stock inflows, outflows, balances, job-linked usage and simpler reporting. The reservation model, independent approval, single logical usable-stock location and correction rules are proposed designs, not verified current company procedures. Retain the existing requirements IDs. Resolve conflicts through a reviewed requirements change, not a silent implementation decision.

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
| EffectiveDate | Local business date, current date for normal MVP posting (Asia/Colombo). |
| RecordedAt | Server UTC instant. Not supplied by browser as authoritative timestamp. |
| OperationId | Unpredictable client-generated operation identifier; durable uniqueness scoped to actor. |
| Reason | Nonempty reason for controlled actions where required; bounded length and sanitized output. |
| StockVersion | Monotonic physical-movement revision detecting changes even when net H is unchanged. |

Do not add unlike materials or units. Quantity operations require compatible material identity, not merely the same unit label. Piece quantities are integer-only if configured as such; length/volume precision is configurable pending Q-01. Storage precision and scale are deferred to ERD; validation must prevent PostgreSQL numeric rounding. JSON quantities are proposed decimal strings; frontend must display server-computed quantities.

## 6. Catalogue and suppliers

### 6.1 Material (root)

Fields: Id, Code, Name, CategoryId, BaseUnitId, AllowedDecimalPlaces, LowStockThreshold?, Notes?, IsActive, audit metadata. Methods: `Create`, `Rename`, `ChangeCategory`, `SetThreshold`, `ChangeUnitBeforeHistory`, `Archive`, `Reactivate` (subject to approved policy).

Invariants:

- Unique normalized code, valid category and unit, threshold nonnegative and in the base unit.
- A used base unit or precision cannot be changed to reinterpret historic quantities. Use controlled migration/new identity when required by BR-12.
- Archive requires H=R=0 and no unresolved stock operation or active demand that would require further posting. The active-demand check is a proposed conservative safeguard; confirm Q-05.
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
| Receipt | +q | Verified delivery; supplier/reference where applicable. |
| Issue | −q | Active job and requirement, or authorized non-job purpose; explicit reservation consumption if reserved. |
| ReusableReturn | +q | Original issue, verified usable condition and remaining disposition capacity. |
| InStockWaste | −q | Reason and verified unusable stock; available quantity or resolved reservation conflict. |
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

Job: JobId, unique JobCardReference, Description?, PlannedDate?, Status, CreatedBy/At, ActivatedBy/At?, ClosedBy/At?, ClosureReason?, exception references and version. JobMaterialRequirement: RequirementId, JobId, MaterialId, RequiredQuantity and change/audit metadata. Proposed unique (JobId, MaterialId) for the current requirement; historic changes remain auditable. Aggregate demand by material rather than inadvertently granting separate availability to duplicate lines.

```mermaid
stateDiagram-v2
    [*] --> Draft
    Draft --> Active: Activate authorized job
    Draft --> Cancelled: Cancel with reason
    Active --> Completed: Reconcile and release
    Active --> Cancelled: Reconcile and release
    Completed --> [*]
    Cancelled --> [*]
```

`CreateDraft`, `UpdateRequirement`, `Activate`, `Reserve`, `Release`, `RecordIssue`, `Complete`, `Cancel` are proposed behavioral methods or coordinated operations. Only Active jobs accept new ordinary reservations/issues. The external advance payment and quotation process is not controlled by IMS. Completion/cancellation requires usage review, reasons/exceptions and automatic release of the remaining allocations in the same transaction. No auto-return or reopen. Historical returns and authorized corrections remain possible without changing the closed status.

### 8.2 Reservation and ReservationEvent

Reservation: ReservationId, RequirementId, MaterialId (consistent with requirement), allocated quantity, remaining quantity or derived values, creation details. Multiple allocations against a single requirement are allowed. ReservationEvent: immutable event ID, ReservationId, kind (Allocated, Released, Consumed, approved compensating event where applicable), quantity, OperationId, actor/time, related issue ID where consumed. A fully consumed/released reservation remains historical and has zero outstanding quantity. Partial consumption and release may both occur; do not force a misleading final state when both happen.

Remaining = allocated − consumed − released + approved compensating allocation effects. All components must be nonnegative as applicable, and remaining must never exceed valid allocation. Use explicit allocation lines when an issue consumes more than one reservation. Under lock, reserve q only if q <= A and q <= unallocated requirement. A reserved issue must consume its own reservation. An unreserved issue uses A, not another job's commitment. Explicit mixed lines may be posted atomically. No implicit backorder, automatic job prioritization or automatic reserve-on-return.

### 8.3 Job readiness read model

For each requirement:

- Effective net issued I = effective issue quantity − usable returns (incorporating approved issue/return reversals exactly once).
- Unallocated U = max(0, RequiredQuantity − I − RemainingReservation).
- Indicative shortage = max(0, U − current available stock). Separate jobs can compete for the same available amount; summing per-job shortage is not a reliable procurement plan.
- Show `Covered`, `PartiallyCovered`, or `Unallocated` as derived demand indicators, not persistent lifecycle states. Distinguish fully issued from merely reserved.
- Post-issue waste remains in I, but display waste and outstanding waste/usage exceptions prominently. Do not claim physical readiness solely from U=0; a replacement may require a documented requirement change or management-approved exception (Q-06).
- A requirement reduction below committed quantity is blocked unless excess reservations are released or a documented, specifically authorized exception addresses the excess. Exceptions never bypass H >= R >= 0.

Trace: FR-JOB-01–06, BR-02–04/14, UC-02/03/10/11, WF-01/02/06.

## 9. Issue dispositions and corrections

### 9.1 IssueDisposition

Track each reusable return or post-issue waste against an original issue movement. Fields: DispositionId, IssueMovementId, Kind (ReusableReturn, PostIssueWaste), quantity, material and job/purpose context derived from the issue, reason/condition, actor and operation/time, ReturnMovementId? (required for reusable return). Do not treat the disposition as a second physical movement. Maintain authoritative disposition history and compute its effective quantities including approved compensations.

Invariant: effective cumulative reusable returns + post-issue waste <= effective original issued quantity. Reject wrong-material or wrong-job references, over-disposition and duplicate postings. An in-stock waste movement has its own context and does not consume the disposition capacity of an issued item. Remnants may be returned only under agreed unit/interchangeability rules; do not assume a cut slat is equivalent to a new full-length item.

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

The physical schema must specify how new items created after migration establish a verified zero/initial baseline without weakening the same control. Confirm the cutover workflow under Q-07.

The initial opening transition advances projection revision to 1 for every approved line. Its physical revision is 1 for positive stock and remains 0 for an approved zero. Both transitions preserve reserved quantity at zero. Persisted establishment evidence distinguishes a verified zero from a pending position. [Manual opening ADR](../adr/016-manual-opening-establishment.md)

Trace: FR-REC-01–04, FR-IMP-01/02, BR-09/10/11, UC-05/12/13, WF-04/05/08.

## 11. Identity, audit and operation receipts

Keep ASP.NET Core Identity user/password/session implementation in Infrastructure and authorization orchestration in Application/API. Domain records reference stable ActorId; do not pass IdentityUser or HttpContext into the domain. Roles are predefined Management Approver, Factory Manager, Staff Viewer, Operational Viewer and System Administrator as defined in the permissions specification. Current server-side authorization applies to all commands and reads. No implicit business access for administrator; role union does not permit self-approval. Account deactivation must retain historical actor references. Role and permission changes are auditable.

AuditEvent: immutable EventId, ActorId, action, target kind/id, UTC timestamp, OperationId/correlation where applicable, permitted reason, relevant before/after data and linked record IDs. Separate business and security scopes. No credentials, authentication tokens or unnecessary personal information. Business audit event commits with the command; failed authorization/security diagnostics are not evidence of successful stock posting.

OperationReceipt: actor-scoped OperationId, action, canonical request fingerprint, committed result references and safe response metadata, recorded time. Application/Infrastructure concern, not a material movement. Same actor/action/key/payload returns prior committed result after current authorization checks; conflicting payload reuse fails. Receipt, movement, events and audit commit atomically. Do not create a success receipt for failed validation. Retention must preserve safe replay of posted operations.

## 12. Consistency boundaries and orchestration

Domain entities validate local invariants; application handlers coordinate cross-aggregate invariants and authorize the actual actor; Infrastructure enforces transaction isolation, locks and durable constraints. Do not design aggregate roots as independent database transactions.

| Command | Participants in one atomic transaction |
|---|---|
| Receive | Material/position, physical posting, operation receipt, audit; validate supplier. |
| Reserve/release | Job/requirement, reservation/events, position, operation receipt, audit. |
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

## 15. Pending decisions and handoff to database design

| Decision | Proposed baseline | Validation / source |
|---|---|---|
| DM-D01 | Single logical usable-stock position per material; no independent warehouses, bins, serial or batch tracking. | Q-02/Q-12; resolve before physical schema freeze. |
| DM-D02 | Exact decimal quantities with per-material precision; no implicit unit conversion. | Q-01/Q-06; decide database numeric capacity with real examples. |
| DM-D03 | Stable typed GUID identities; global normalized material code and job reference uniqueness. | Proposed engineering choice; validate actual source references and duplicate handling. |
| DM-D04 | Manual job allocation and explicit events; requirement/readiness rules as above. | Q-04/Q-05/Q-06; confirm job fields and replacement material workflow. |
| DM-D05 | Strict correction dependency checks; supported combinations reviewed individually. | Q-05/Q-06/Q-07; resolve before core correction implementation. |
| DM-D06 | Independent opening/adjustment/correction approval and named actors. | Q-03/Q-07; production gate. |
| DM-D07 | Explicit opening state, no normal posting before baseline; zero baseline documented. | Q-07; validate new item workflow and cutover. |
| DM-D08 | UTC recorded timestamps and Asia/Colombo current business date; no backdating. | Q-12; date/report semantics before release. |
| DM-D09 | Historical reservation events retained; historical availability reported only if reconstructable. | Q-09; reporting design. |

Next deliverable: `database-design.md`. Map these concepts to PostgreSQL tables, keys, relationships, check constraints, uniqueness, indexes, precision, migration order, lock ordering and concurrency versions. Define identity and audit schemas, reservation/event history, source issue/disposition integrity, correction/approval links and operation receipt retention. Produce an ERD based on the approved concepts rather than creating a table for every value object or read model.

The SRS, business rules, roles, use cases and architecture remain authoritative; new proposed refinements in this document require review and consistent updates to those files when accepted. Do not freeze the production schema before resolving company-sensitive decisions. Synthetic implementation and schema spikes can proceed with explicit assumptions.

## Revision history

| Version | Date | Summary |
|---|---|---|
| 0.1.0 | 2026-12-01 | Initial conceptual domain model, consistency contracts, correction policy and ERD handoff. |
