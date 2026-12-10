# ADR-022 — Confirmed Q-04/Q-05 policy and public runtime job activation

**Status** — Confirmed by project-owner confirmation of company agreement (supersedes the temporary public activation gate recorded in [ADR-019](019-job-draft-revisions.md) and [ADR-020](020-stock-reservations-and-activation-gate.md) without modifying those historical records).

**Traceability** — FR-JOB-01/02/03, BR-02/03/04/15, API-T10, UC-02, UC-10, AT-01, AT-03, AT-06, Q-04 (Q04-D1–D4), Q-05 (Q05-D1–D6).

## Confirmed company policy decisions

Source: project-owner confirmation of company agreement (recorded in [company-validation.md](../requirements/company-validation.md); no fabricated participant names, dates, minutes, or signatures).

- **Q04-D1 (Preparation vs approval):** Technical Estimator, Factory Manager, or authorized delegated staff may prepare draft job requirements; the Factory Manager approves the BOM. Preparation authority (`jobs.create` / `jobs.update`) never automatically confers approval/activation authority (`jobs.activate`). In the current synthetic engineering permission matrix, both `FACTORY_MANAGER` and `MANAGEMENT_APPROVER` carry `jobs.activate`, `jobs.reserve`, and `jobs.read`; final live company role assignment remains part of the separate Storekeeper/Supervisor role reconciliation work.
- **Q04-D2 (Self-prepared BOM approval):** Ordinary BOM approval is an operational authorization, not an independent inventory reconciliation approval. A Factory Manager **may** approve and activate a draft BOM they prepared themselves. Independent dual-actor approval controls (e.g., opening stock establishment via `IndependentApproval.Check`, future adjustments, write-offs, and corrections) remain strictly unchanged.
- **Q04-D3 (Authenticated digital sign-off):** Authenticated digital approval within IMS is authoritative. Persist approving actor UUID (`approved_by`), server UTC approval timestamp (`approved_at`), exact approved BOM snapshot revision (`original_approved_revision`, `current_approved_revision`), reviewed draft revision, activation reason, optional external `sign_off_reference`, allocation/shortage evidence, audit event, and durable `operation_receipt_id`. An external signed document reference is **optional** (`null` when omitted); IMS never generates placeholder references or requires uploaded paper signatures.
- **Q04-D4 (Job completion — handoff to IMS-023):** Factory Manager authorizes ordinary job completion after installation and customer handover based on supervisor confirmation; Director approval and an external signed handover document are not mandatory. Not implemented here (deferred to IMS-023).
- **Q05-D1 (Atomic activation):** On explicit confirmation of the reviewed draft BOM and proposed allocation plan, `ActivateJob` atomically approves the BOM snapshot, creates positive initial reservations and immutable `allocated` events, records shortages, and transitions `draft -> active`. There is no separate awaiting-allocation state.
- **Q05-D2 (Automatic maximum initial allocation):** For every eligible requirement line:
  - `expectedAllocation = min(approvedDraftRequirementQuantity, currentAvailableQuantity)`
  - `shortage = approvedDraftRequirementQuantity - expectedAllocation`
  - Under the transaction lock, `JobActivationCommands` rejects over-required (`409 job.requirementConflict`), stale `expectedStockVersion` (`409 job.staleAllocationPlan`), over-available (`409 stock.insufficientAvailable`), **and deliberate under-allocation while eligible stock remains available** (`409 job.staleAllocationPlan` on `allocations[i].proposedAllocation`). IMS never silently replaces the reviewed numbers. Priority is controlled by activation order and explicit release / atomic reallocation.
- **Q05-D3 (Full, partial, mixed, and all-zero allocation):** A job may activate with full, partial, mixed, or all-zero initial allocation provided **every** requirement references an active, unit/precision-compatible material backed by durable approved opening establishment (`ims.opening_establishments`). Pending opening is never treated as verified zero stock. Zero-allocation lines create **no** reservation row, **no** allocation event, and **no** `stock_positions.version` increment.
- **Q05-D4 (Subsequent allocation):** Newly received stock remains generally available until explicitly allocated via `ReserveJobStock` (no automatic distribution on receipt).
- **Q05-D5 (Existing reservations protected):** Activation never consumes, releases, or transfers another job's reservations.
- **Q05-D6 (Closure auto-release — handoff to IMS-023):** Unused reservations release automatically upon authorized completion or cancellation; previously issued physical material is not automatically returned. Deferred to IMS-023.

## API contract and preview semantics

- Reuses and promotes `JobActivationCandidate` to `JobActivationCommands` (`ActivateJob`), registered in production DI and `BusinessActions` (`jobs.activate`, `jobs.reserve`, `jobs.read`).
- **`POST /api/v1/jobs/{id}/activate`** (`operationId: ActivateJob`, `200 OK`, CSRF + `Idempotency-Key`, 128 KiB limit):
  - Request (`ActivateJobRequest`, strict `additionalProperties: false`): `{ expectedJobVersion, expectedRequirementRevision, reason, allocations: [{ requirementId, materialId, requiredQuantity, proposedAllocation, expectedStockVersion }], signOffReference? }`.
  - `reason` remains required (nonblank, `<= 1000` chars) as an **engineering operational audit requirement** (not represented as a separate company rule).
  - `signOffReference` is **optional**: absent or `null` normalizes to `null` (same canonical fingerprint); explicit whitespace-only non-null string, control characters, or length `> 128` fails with `422 validation.failed`; valid nonblank single-line strings are trimmed (`" REF-1 "` == `"REF-1"`). Changing `null` vs `"REF-1"` or `"REF-1"` vs `"REF-2"` on the same `Idempotency-Key` conflicts with `409 operation.keyConflict`.
  - Response (`ActivateJobResultDto`): `{ operationId, committedAt, reviewedDraftRevision, effectiveDate, reason, signOffReference, approvedBy, approvedAt, job, allocations, resultReferences }`. Omits warehouse `onHand` and `lowStockThreshold` so minimal grants (`jobs.activate`, `jobs.reserve`, `jobs.read`) suffice without disclosing full balance rows.
  - Strict stale-plan protection (retained from ADR-020): any change to `stock_positions.version` between preview and commit—including increases from receipts/releases or net-zero cross-job reallocations—rejects with `409 job.staleAllocationPlan`.
- **`GET /api/v1/jobs/{id}/allocation-plan`**:
  - `activationEnabled`: `true` (global runtime activation capability is enabled).
  - `actorCanActivate`: `bool` (`JobActivationCommands.Action.Check(actor) == AccessDecision.Allowed`; `false` for read-only Staff Viewer).
  - `planEligible`: `bool` (`!emptyBom && lines.All(l => l.Eligible)`; valid shortages/zero available stay `true`).
  - `canActivate`: `activationEnabled && actorCanActivate && planEligible` (never suggests a read-only user may activate a job).
- `GET /api/v1/jobs/{id}` and `GET /api/v1/jobs/{id}/requirement-revisions/{revision}` expose nullable optional `signOffReference` on `JobRequirementRevisionDto` (null for drafts and for approved snapshots without external reference).

## Database migration (`JobActivationRuntime`) and narrow runtime grants

- Adds nullable `ims.job_requirement_revisions.sign_off_reference` (`varchar(128)`) with `ck_job_requirement_revisions_sign_off` (`sign_off_reference IS NULL OR (approved_by IS NOT NULL AND btrim(sign_off_reference) <> '')`).
- Grants `ims_runtime` strictly:
  - `UPDATE (status, original_approved_revision, current_approved_revision) ON TABLE ims.jobs` (still no `INSERT` on those columns, no `DELETE`, no `UPDATE` on identity/title/reference/creator).
  - `INSERT (approved_by, approved_at, sign_off_reference) ON TABLE ims.job_requirement_revisions` (still no `UPDATE` or `DELETE` on revisions).
- Production continues running strictly as `ims_runtime`, never `ims_migrator` or superuser.
- Hardened triggers prevent abuse of the new column grants:
  - `ims.protect_job_identity()`: restricts `ims_runtime` strictly to `draft -> draft` (revision + 1, null approval pointers) or `draft -> active` (unapproved draft, revision + 1, both approved pointers set to the new revision). Blocks `completed`, `cancelled`, active-job updates, and reversion from terminal states.
  - `ims.check_job_revision_claim()`: restricts `ims_runtime` to `CreateJobDraft` (rev 1, null approval fields), `SetDraftJobRequirement` (rev > 1, null approval fields, draft job), or `ActivateJob` (rev > 1, `approved_by = actor_id`, `approved_at = recorded_at`, unapproved draft at `rev - 1`).
  - `ims.check_reservation_event_claim()`: allows `ims_runtime` `allocated` events for `ActivateJob` only when a matching approved `ims.job_requirement_revisions` row exists for the same job, `operation_receipt_id`, `actor_id`, and `recorded_at`.
  - `ims.require_valid_job_activation()`: requires `receipt_action = 'ActivateJob'` for `ims_runtime`, exact 1:1 draft snapshot copy, active initialized materials with `opening_establishments`, zero `ims.stock_postings` on that receipt, no pre-existing reservations on the job, **and Q05-D2 maximum initial allocation (`allocated <= required`, and whenever `allocated < required`, remaining `on_hand - reserved = 0`)**.
- `SchemaReadiness` verifies the new runtime column privileges.
- `Down()` refuses rollback while any revision carries `sign_off_reference IS NOT NULL` or any committed `ActivateJob` receipt exists.

## Handoffs

- **IMS-021 (stock issues):** Delivered on the same branch/PR; job-linked issues (`reserved` / `unreservedJob`) now run end-to-end against jobs activated via normal `ims_runtime` `POST /api/v1/jobs/{id}/activate`.
- **IMS-023 (job completion & cancellation):** Apply confirmed **Q04-D4** (Factory Manager digital completion after supervisor handover confirmation; Director approval and external signed document not mandatory) and **Q05-D6** (atomic release of unused reservations on completion/cancellation; no automatic return of issued physical stock). Extend `protect_job_identity()` narrowly for the reviewed closure commands.
- **IMS-024 (job & reservation UI):** Implement the draft -> review BOM -> `GET /allocation-plan` (required, available, proposed allocation, shortage, `actorCanActivate`, `planEligible`, `canActivate`) -> explicit confirmation with required operational `reason` and optional `signOffReference` -> `POST /activate` -> display original committed snapshot -> refetch live job/reservations/balances -> `BusinessCommand` same-key recovery flow. Keep unfinished job navigation gated until IMS-024 delivers the views.
