# IMS-001 — Company requirements validation

This register records the company responses supplied with [IMS-001](https://github.com/shutter2000-digital/inventory-management-system/issues/1). The sections identify the source question and decision owner. Company requirements inform the engineering baseline. Production UAT, authorization to use live data, and cutover sign-off are separate milestones. The project owner coordinates follow-up.

The engineering comparison uses `dev` at `e95bec90d4d6b2960f75051b7c5c66696bf365cf`. Gate 1 verification originated in [PR #60](https://github.com/shutter2000-digital/inventory-management-system/pull/60) and was promoted in [PR #61](https://github.com/shutter2000-digital/inventory-management-system/pull/61). All three jobs in the [baseline dev CI run](https://github.com/shutter2000-digital/inventory-management-system/actions/runs/47536059521) passed. Read the [historical Gate 1 record](../testing/gate-1.md) for the exercised scope.

## Decision register

**Confirmed** records a company requirement. **Change required** identifies a confirmed requirement that changes the design or behavior. **Proposed engineering decision** identifies a recommended design for review. **Clarification required** leaves an explicit company policy open. **Deferred** records work outside the current scope or contingent on a later priority decision.

Traceability uses requirement IDs from the [SRS](SRS.md) and the [backlog](../planning/development-backlog.md). Examples and validation fixtures must be independently fabricated. Company records and sample balances stay in authorized company storage.

### Q-01 — Materials and measurement

Previous baseline assumed a single per-material base unit with generic exact precision and candidate categories and units. Source is the company response supplied with IMS-001, Q-01. Owners are the Factory Manager and Management.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-01a | Confirmed | Catalogue categories are Slats & Profiles, Structural Steel & Hardware, Motors & Automation, Springs & Shafts, Fasteners & Consumables, and Paints & Coatings. These cover metals, slats, guide rails, bottom bars, springs, shafts, motors, automation/electrical items, fasteners, consumables and coatings. Assign a unique internal code for each materially different type, gauge, size, colour, motor capacity or other operational specification. The company accepts internal codes without a pre-existing unified SKU system. |
| Q-01b | Confirmed | Select one consumption unit per material from pieces, metres, kilograms, litres, boxes or packets as appropriate. Length stock uses metres or pieces as configured. The company needs at most two decimals for continuous measurements and normally whole counts for count-based stock. Staff do any purchase conversion before posting. A synthetic case is an 8 kg pack posted as 8 kg for a kilogram-based material. |
| Q-01c | Proposed engineering decision | Configure the approved categories, units and per-material precision for cutover. Confirm any count-unit exceptions in the catalogue review. Validate the profile in UAT before considering an application-wide policy. Keep exact engineering support through six decimal places and retain existing valid records. |
| Q-01d | Deferred | Automatic SKU generation, product variants and conversion infrastructure remain outside Release 1. |

**Traceability.** FR-MAT-01/02, FR-ADM-01, BR-07/12, AT-02. [Business rules](business-rules.md#3-quantity-rules-br-01-br-02-br-03-br-07-br-12), [domain catalogue](../architecture/domain-model.md#6-catalogue-and-suppliers), [database](../architecture/database-design.md#4-table-definitions--catalogue-and-suppliers). IMS-011/013 verified the generic catalogue. IMS-021/026 exercise configured quantities and IMS-043 verifies the company catalogue profile.

### Q-02 — Usable-stock boundary

Previous baseline treated one logical stock position as provisional. Source is the company response supplied with IMS-001, Q-02. Owner is the Factory Manager.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-02a | Confirmed | One factory/workshop with one usable-stock position per material. Physical storage areas create neither bin balances nor transfers. Material sent out for a job is an explicit issue or consumption against that job. Unusable material is handled through the authorized process in Q-06. |
| Q-02b | Deferred | Warehouse, bin, installation-site, finished-goods, quarantine and sellable-scrap inventories are outside the reviewed scope. No additional location entity or stock position key is needed. |

**Traceability.** FR-STK-02/03/06, BR-01–04. [Business rules](business-rules.md#2-inventory-model-and-vocabulary), [system architecture](../architecture/system-architecture.md#2-architecture-style-and-scope-boundaries), [database](../architecture/database-design.md#51-current-position-and-physical-ledger). IMS-014/018 verified the baseline and IMS-021/022/026 cover job issues and dispositions.

### Q-03 — Responsibilities and authority

Previous engineering bundles group routine operators under Factory Manager and standard readers under Staff Viewer. Source is the company response supplied with IMS-001, Q-03, read with Q-08 and Q-09. Owners are Directors/Management for business access and the designated account administrator for provisioning.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-03a | Confirmed | Directors and General Manager provide management oversight, review reports and may see supplier contacts. Authorized Directors independently approve opening and physical count adjustments and approve applicable write-offs and wastage. Two Working Directors can provide independent coverage. The Factory Manager maintains materials and suppliers, posts routine stock, prepares opening, signs off job requirements, decides priority, releases/reallocates reservations, and has reports and supplier contacts. The company also identifies applicable overrun authority for the Factory Manager. Exact exceptional authority is Q-06d. |
| Q-03b | Change required | Storekeeper or designated Assistant Manager posts routine verified receipts and issues. Returns, opening preparation and master-data maintenance depend on authorized duties. The suggested operational tier needs a narrower grant than the current Factory Manager bundle. A restricted supplier-selection path is required for ordinary linked receipts without conferring contact access. |
| Q-03c | Change required | Production and Site Supervisors need read-only stock availability and job allocation. They do not post and do not receive supplier, audit, unrestricted movement, or reporting data. The company calls them Staff Viewers. A dedicated restricted jobs projection plus the Gate 1 operational stock lookup is the proposed starting point for the company Supervisor bundle. |
| Q-03d | Confirmed | Workshop workers and technicians need no individual application accounts. The Managing Director or a designated external IT consultant administers named accounts, resets and role assignment. Administrator grants confer no business access on their own. Use named accounts on shared hardware, apply live grant unions, and keep independent decisions tied to the persisted requester or preparer. |
| Q-03e | Clarification required | Confirm Storekeeper contact/report access and exact delegated catalogue, return and opening duties. Confirm Supervisor stock/job field allowlists and which jobs they can see. The proposed interim scope is active material code, name, unit and available quantity, and only authorized job reference/title, material, allocation and shortage. Hold wider data and write grants until reviewed. |
| Q-03f | Clarification required | Q-03 allows the Factory Manager full audit access, while Q-09 limits audit history to Management Approvers. Use Management-only business audit as the proposed interim policy. Security audit is a distinct scope for the designated account administrator. Neither UI nor API exposes audit retrieval in Gate 1. |

**Traceability.** FR-AUTH-01–04, FR-SUP-01, FR-AUD-01/02, FR-IMP-01, BR-15, AT-06. [Roles and permissions](roles-and-permissions.md), [API authorization](../architecture/api-design.md#3-authentication-and-authorization), [UI navigation](../design/ui-ux-design.md#3-information-architecture-and-role-specific-navigation). IMS-008/010 define Gate 1, IMS-024/025/032–037/043 and the [role follow-up](../planning/development-backlog.md#proposed-follow-up-issues) cover the release scope.

### Q-04 — Job records and original material requirements

Previous baseline allowed a general job card record with a planned date and evolving requirements. Source is the company response supplied with IMS-001, Q-04. Owners are the Factory Manager and Technical Estimator for requirements, and company Management for sign-off policy.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-04a | Confirmed | A confirmed external job enters IMS after measurement, quotation, customer acceptance and any required advance. The company normally collects 50–60% externally. IMS records the existing unique sequential job reference and a short title/reference with an internal stable ID. Customer, site, quotation, payment, full job-card fields and BOM calculation stay external. |
| Q-04b | Change required | The Technical Estimator or Factory Manager prepares exact material requirements after final dimensions and advance confirmation. The Factory Manager signs off. Preserve the first approved engineering BOM and attributable approved revisions for dimension changes, design changes, rework or fabrication mistakes. Keep replacement/overrun authority separately attributable. |
| Q-04c | Confirmed | Materials may be issued in stages through installation. Complete only after installation and handover. Cancellation releases unused allocations and records explicit handling of issued material, usable returns and remnants, and scrap/damage. |
| Q-04d | Proposed engineering decision | Use Draft, Active, Completed and Cancelled. A draft represents a confirmed external job with editable preparation before sign-off. Persist the approver, approved revision and decision time. Enable activation only with the reviewed Q-05 path. Agree who may attest installation/handover and what evidence is sufficient for normal closure during workflow review. |

**Traceability.** FR-JOB-01–06, BR-04/14, UC-10/11, AT-07. [Use cases](use-cases.md), [domain jobs](../architecture/domain-model.md#8-jobs-requirements-and-allocation), [database jobs](../architecture/database-design.md#52-jobs-requirements-and-reservation-ledger), [API jobs](../architecture/api-design.md#7-jobs-and-allocation-uc-02-uc-10-uc-11). IMS-019/023–026/030/034.

### Q-05 — Immediate reservation

Previous baseline allowed explicit reservations after activation as an optional staff step. Source is the company response supplied with IMS-001, Q-05. Owners are the Factory Manager and Management.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-05a | Change required | Reserve immediately when the confirmed job and approved requirements are ready. Permit partial allocation and show shortages. The Factory Manager sets priorities and authorizes release/reallocation. Own reservations protect stock from other jobs until released or consumed. Issue in stages. Completion/cancellation releases unused commitments automatically. Approved internal purposes support non-job issues. Overruns require authorization. |
| Q-05b | Clarification required | Confirm whether sign-off/activation performs the allocation or the operator posts an explicit reservation as an immediate subsequent step. Priorities and reallocations remain under the Factory Manager in either model. |
| Q-05c | Proposed engineering decision | Have the Factory Manager review the requirement version and proposed per-line quantities, then commit sign-off/activation and the partial reservation together. Lock the job before material positions and compute shortages from live availability. Show a changed-plan conflict when the reviewed allocation is stale. An explicit separate step needs a durable awaiting-allocation state, transactional finalization, work queue and retry path, and guards against issues or a lost handoff. See [Gate 2 readiness](#gate-2-transaction-readiness). |

An independently constructed example uses a demand of 120.00 m at H = 75.00 m and R = 0. Allocate 75.00 m and show a 45.00 m shortage. After activation H remains 75.00 m, R is 75.00 m, and A is 0. Subsequent explicit priority changes can release and reallocate under locks.

**Traceability.** FR-JOB-03–06, FR-STK-02/03/08, BR-02–04/14/15, AT-01/03/07. [Business rules](business-rules.md#5-job-lifecycle-and-allocation-br-0204-br-14), [domain](../architecture/domain-model.md#8-jobs-requirements-and-allocation), [API jobs](../architecture/api-design.md#7-jobs-and-allocation-uc-02-uc-10-uc-11). IMS-019–021/023–026.

### Q-06 — Returns, waste and replacements

Previous baseline allowed direct authorized in-stock waste and treated usable remnant policy and replacement behavior as open. Source is the company response supplied with IMS-001, Q-06, with Q-03. Owners are Directors for write-off/approval policy and the Factory Manager for material suitability and operational authority.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-06a | Confirmed | Return verified usable materials to general stock against the original issue, once. Aggregate usable length is enough for guide rails, bottom bars and slats. A continuous remnant of at least 1.00 m is generally reusable for those types, subject to physical verification of fit and condition. Staff determine actual suitability. Full lengths, unused components and usable paint can also be returned under their own unit and condition rules. Individual remnant records and cutting optimization are outside scope. |
| Q-06b | Change required | Use controlled Director-approved write-off for damage to material still in usable stock. Require evidence, reason and an independent decision under the proposed conservative rule. At commit, validate current on-hand/reservations and resolve any affected allocation before deduction. |
| Q-06c | Confirmed | Record post-issue waste against the original issue and job, with no second physical deduction. Under lock, cumulative usable returns plus waste must be at most the effective original issue. Compare original BOM, revisions, actual issues, returns, waste, and separately authorized replacement/overrun. An unrestricted override or silent requirement edit cannot authorize excess consumption. |
| Q-06d | Clarification required | Confirm which in-stock and post-issue cases require approvals, any significance threshold, who can authorize replacements and overruns, and when independence is required. The term “significant wastage” does not settle the Director write-off rule. Ship verified routine returns independently. Hold unsupported waste and replacement posting until the applicable decision path is reviewed. |

**Traceability.** FR-STK-05–08, FR-JOB-02/05, FR-REC-02, BR-05/06/08/15, AT-04/05. [Business rules](business-rules.md#6-returns-waste-and-corrections-br-05-br-06-br-08), [domain dispositions](../architecture/domain-model.md#9-issue-dispositions-and-corrections), [roles](roles-and-permissions.md#5-conditional-authorization-and-separation-of-duties). IMS-022/025–031/034.

### Q-07 — Verified opening and counts

Previous baseline allowed manual or validated bulk opening after sign-off, with provisional batch procedure. Source is the company response supplied with IMS-001, Q-07. Owners are the Factory Manager and authorized Storekeeper for preparation, a Director for approval, and Management for cutover.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-07a | Confirmed | Use a complete pre-live physical count with signed count-sheet references for approximately 180–250 active materials. Factory Manager and authorized Storekeeper prepare category batches and a Director independently approves. Preserve observation date, posting effective date, recorded time, verified zero, pending state, and a single establishment per material. Category batches are preferred. The target is the first day of a month after readiness, with the actual date set at authorized cutover. |
| Q-07b | Confirmed | Excel files and stock books remain external archives. Migrate only verified current opening. Plan quarterly full counts and monthly high-value spot checks. No trusted historical movements can be inferred from previous balances. |
| Q-07c | Proposed engineering decision | Use the mandatory manual workflow. Drill category batching against the 100-line and 128 KiB limits, splitting large categories deliberately with separate evidence to support each atomic approval. Confirm count-sheet mapping, date, coverage and mobile approval with staff before proceeding. |
| Q-07d | Deferred | Bulk preview/import is optional. If prioritized, stage and validate the data as opening drafts for the same independent approval flow. Keep real data out of this task and test fixtures. |

**Traceability.** FR-IMP-01/02, FR-REC-01–04, BR-09/10, AT-05/09. [Opening use case](use-cases.md#uc-12--prepare-and-approve-opening-stock), [ADR-016](../adr/016-manual-opening-establishment.md). IMS-015/017/018 baseline, IMS-027/031/039/043/045.

### Q-08 — Supplier and delivery evidence

Previous baseline posts a verified receipt with optional linked supplier and required evidence. It prevents same-key retry duplicates. Source is the company response supplied with IMS-001, Q-08. Owners are the Factory Manager and Management.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-08a | Confirmed | Keep supplier code, name, contact person, phone, email and notes, with no full address. Expect about 25–30 regular suppliers. Limit contact detail to Management and Factory Manager-level authorization. Storekeeper or Factory Manager verifies the usable quantity actually received, against delivery note or invoice. Staff provide a written reason for a genuinely supplier-less emergency purchase. POs and supplier payments remain excluded. |
| Q-08b | Change required | Warn or block reuse of a delivery reference, especially within the same supplier. Split deliveries may use distinct references. A distinct request UUID cannot bypass delivery-evidence checks. Identify repeats before committing and show safe feedback in the posting flow. |
| Q-08c | Clarification required | Decide whether repeats warn, block or permit a narrowly authorized override, when a split can reuse a reference, how to handle supplier-less comparisons, and the approved case normalization. Preserve historical archived supplier identity. |
| Q-08d | Proposed engineering decision | Block current reuse within the same stable supplier after trimming with a reviewed case policy. Preserve the submitted reference as evidence and preserve meaningful punctuation. Check under the supplier lock for parallel submissions and reconcile existing/prior archived references before any unique index. A warning requires explicit acknowledgment with scoped evidence and a concurrency-safe recheck. An override requires distinct authority and an attributable reason. Start with the genuine supplier-less exception reason and confirm its own comparison policy. Same-key replay must return the original authorized outcome without reapplying any new evidence rule. |

**Traceability.** FR-SUP-01, FR-STK-01/04/08, BR-15, AT-03/06. [Receipt API](../architecture/api-design.md#verified-receipts), [ADR-017](../adr/017-supplier-catalogue-scope.md), [ADR-018](../adr/018-stock-receipt-evidence-and-visibility.md). IMS-012/016/017/018 baseline and the [receipt follow-up](../planning/development-backlog.md#proposed-follow-up-issues).

### Q-09 — Operational reports and thresholds

Previous baseline named general balance, movement, job usage and discrepancy reports with optional exports. Source is the company response supplied with IMS-001, Q-09. Owners are the Factory Manager and Management.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-09a | Confirmed | Eight report areas are current stock, low stock, receipts by date range, issues by date range, consumption by job, job shortages, returns and wastage, and discrepancies and adjustments. Current and date-range views have highest priority. Job reports compare the original approved estimate and later approvals with issued, returned and wasted quantities. Management and Factory Manager use operational reports. Business audit remains Q-03f. |
| Q-09b | Confirmed | Directors/Factory Manager maintain per-material thresholds. Low means available ≤ configured threshold, including zero as a valid setting. Pending opening and absent thresholds remain distinct. In-app warnings suffice. No financial costing, valuation or automated email alerts. |
| Q-09c | Clarification required | The company requests Excel-compatible and PDF outputs and accepts CSV for the spreadsheet format. Confirm Release 1 priorities across CSV, PDF, printed slips/summaries, month-end balances and material trends. Prioritize authorized current/range and operational reports, then use CSV and browser-printable slips/summaries as the proposed first output increment. Confirm dedicated PDF and month-end/trend timing. Historical H/R/A requires reconstructable streams and an agreed date policy. |

**Traceability.** FR-MAT-03, FR-RPT-01–04, BR-11/13, AT-08. [Reporting API](../architecture/api-design.md#10-reports-audit-and-operational-endpoints), [database reporting](../architecture/database-design.md#10-constraints-indexes-and-reporting). IMS-034/035/038/040/043.

### Q-10 — Staff devices and training

Previous baseline was desktop-first with tentative localization and device expectations. Source is the company response supplied with IMS-001, Q-10. Owners are the Factory Manager and Directors for workflow acceptance, with the delivery team for training.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-10a | Confirmed | Responsive online English web UI. Staff use desktops/laptops, Directors use mobile and laptop, and Storekeeper/Assistant Manager share a workstation with distinct named accounts. Internet is reliable with mobile backup. Expect roughly 2–4 concurrent users and 15–30 transactions/day. Verify actual company devices and mobile approvals. Offline synchronization, native apps and barcode/QR work are outside scope. |
| Q-10b | Confirmed | Request printable material issue slips and job material summaries, a simple guide and a 1–2 hour hands-on session before go-live. Determine printable output priority in Q-09c. Include safe account switching and recovery from interrupted connections in UAT. Existing engineering load targets remain test targets. |

**Traceability.** FR-AUTH-01/02, FR-RPT-04, NFR-03/04/08/09/11, AT-06/10. [UI specification](../design/ui-ux-design.md), [design system](../design/design-system.md). IMS-024/025/035/040/041/043–045.

### Q-11 — Production ownership and recovery

Previous baseline proposed same-origin deployment and daily backups with provisional recovery targets. Source is the company response supplied with IMS-001, Q-11. Owners are company Management and its designated internal or external IT operator.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-11a | Confirmed | Company-owned and funded cloud is preferred, using company infrastructure accounts and a dedicated IMS subdomain later. Require HTTPS, role-based access and confidential handling of supplier/job data. Named IT ownership and externally provided or separately agreed maintenance follow handover. Provider, domain and budget require approval. |
| Q-11b | Confirmed | Automated daily PostgreSQL backups. RPO at most 24 hours and restoration within 4–8 business hours. Rehearse restoration with backup and service timestamps, an integrity check and an authorized sign-off against the agreed target in that range. |
| Q-11c | Clarification required | Company retention expectation is approximately 5–7 years minimum subject to final policy. Agree duration and access for each record class, including business/security audit and operation receipts, and distinguish retained records from backup rotation. This is a company requirement input. No automatic pruning or reprocessing policy follows from the range. Confirm exact recovery target, coverage and support owner before live use. |

**Traceability.** NFR-01/05/06/07/10, AT-10. [Deployment and recovery](../architecture/system-architecture.md#10-deployment-and-environments), [infrastructure guide](../../infra/README.md#production-planning), [ADR-005](../adr/005-same-origin-and-local-persistence.md). IMS-041–045.

### Q-12 — Effective dates and exclusions

Previous baseline is current-day posting for new stock movements and separate server timestamps. Source is the company response supplied with IMS-001, Q-12. Owners are Directors/Management for policy and Factory Manager for operational evidence.

| ID | Status | Company requirement and engineering impact |
|---|---|---|
| Q-12a | Change required | Most postings are same day. Occasional next-day entry is needed for late deliveries and emergency dispatches. The company's suggested Factory Manager allowance is roughly one or two days, with Management sign-off beyond 48 hours. Preserve current-day validation until implementation of a reviewed compatible policy. |
| Q-12b | Clarification required | Decide calendar days in Asia/Colombo versus elapsed hours, allowed transaction types and roles, required reasons, independent older approvals and separate request needs, closed-period behavior and maximum age. A business date alone cannot establish elapsed time. Keep opening observation dates separate from the cutover/establishment date. |
| Q-12c | Proposed engineering decision | Start with a narrow Factory Manager late-receipt option within two Colombo calendar dates, with a reason, verified opening, and open periods only, subject to review of effective-report semantics. If an elapsed-hours rule is chosen, collect an attributable occurrence timestamp with zone. For older entries use an exact bounded request with an independent Management decision, reason and maximum age if approved. Future dates and edits to committed rows remain denied. |
| Q-12d | Confirmed | Release 1 excludes serial/batch/lot tracking, costs/prices/valuation, POs, supplier payments, accounting, CRM, barcodes/QR and email alerts. Corrections remain attributable compensating or adjustment entries. |

Record the physical occurrence separately if the policy needs it, effective business date as a date, actual recorded UTC time, approval time where required, and actual commit time. Enforce live authorization, opening, capacity and immutable history at commit. Define historical reports as effective-date views with an explicit recorded cutoff or approved snapshot rule before accepting delayed inputs. Preserve event order, attribution and matched H/R for historical A. Same-key lawful retries and authorized recovery keep original dates and result references even after midnight or a policy change. New keys are subject to current policies.

**Traceability.** FR-STK-01/04/07/08, FR-RPT-02, BR-08/09/11/15, AT-03/08. [Time rules](business-rules.md#8-time-thresholds-and-reporting-br-11-br-13), [database](../architecture/database-design.md#10-constraints-indexes-and-reporting), [receipt API](../architecture/api-design.md#verified-receipts), [ADR-018](../adr/018-stock-receipt-evidence-and-visibility.md). IMS-016/018 baseline, IMS-021/027–032/034/038/043 and the [date follow-up](../planning/development-backlog.md#proposed-follow-up-issues).

## Gate 1 implementation impact

The comparison uses the committed [OpenAPI contract](../architecture/openapi.json), API/command handlers, EF migrations, frontend permission helper and PostgreSQL integration tests at the verified baseline. The listed regressions are future evidence for scoped changes. See [Gate 1 verification](../testing/gate-1.md) for actual results.

| Area | Baseline evidence | Impact and later regression evidence |
|---|---|---|
| Material catalogue | `QuantityLimits` supports scale 0–6. `CatalogueCommands` enforces unit/material precision and protects history. `20261204090232_MaterialCatalogue` guards quantity range and scale. | Existing implementation confirmed. Configuration and documentation changes only for the operating profile. Retest integer and two-decimal inputs, material code uniqueness across meaningful variants, controlled archival, unit changes and compatibility with existing exact quantities. |
| Supplier catalogue | `SupplierEndpoints` with `InventoryReadVisibility.SupplierDetails` grants summary via `suppliers.read` and detail via read plus update. Staff Viewer has summary scope at Gate 1. | Backend and frontend change required for restricted receipt selection plus any authorized maintenance fields. Preserve archived references and protect contacts in queries, detail IDs, search, cache, mutation responses and replay. |
| Authorization | `PermissionCatalogue` seeds five bundles. `StaffAuthorization`, `IndependentApproval` and frontend `lib/auth/permissions.ts` enforce live grants, scope and independent actors. Receipt form currently expects standard stock and history reads. | Backend and frontend change required and a permission seed migration may be needed. Add least-privilege operational duties and Supervisor reads. Test combined roles, revocation, separate actor checks, denial through direct API requests and receipt recovery without expanded history access. |
| Opening stock | `OpeningCommands` and `OpeningConfiguration` establish one signed-off opening with distinct actor, verified zero, revision and atomic approval. `OpeningBatch.MaximumLines` and `OpeningEndpoints` cap a batch at 100 lines and 128 KiB. | Existing implementation confirmed for workflow. Backend/frontend change for authorized Storekeeper preparation is shared with role work. UAT category splits, per-batch rollback, overlapping evidence, separate dates and Director approval on actual mobile devices. `OpeningWorkflowTests`, `OpeningConcurrencyTests` and `OpeningIntegrityTests` cover baseline invariants. |
| Stock receipts | `ReceiptCommands` locks materials and an active linked supplier, enforces reference and opening evidence, and explains absent supplier. `PostgreSqlStockWriter` uses `StockBusinessDate` for new movements. | Backend and frontend changes required for duplicates and delayed entry after clarification. A reviewed migration may support normalized evidence or new date/approval fields. Test simultaneous different keys, duplicate handling, split and archived references, supplier-less exceptions, rejected requests leaving no effects, and date boundaries. |
| Stock history | `StockEndpoints` requires standard movement permission. Supplier filtering, search and evidence are scoped. History preserves references after archive. Operational Viewer gets a restricted endpoint rather than movement detail. | Backend and frontend change for Supervisor and Storekeeper read scope. Confirm reviewed storekeeper receipt/recovery evidence and job projection. Test list/detail/export, absent fields and existence disclosure, filtered inputs and archive visibility. |
| Stock balances | `InventoryReadVisibility` separates full balance and active lookup. `StockReceiptTests.BalancesDistinguishOpeningAndThresholdStatesAndRestrictAvailabilityToActiveCodes` and its reserved-quantity case cover nulls and available-based thresholds. | Existing calculation confirmed. Future issue covers Supervisor jobs projection and the restricted combination of stock/job reads. Test pending vs zero opening and thresholds, low at equality, availability only and distinction between cross-job shortage and free stock. |
| Operation recovery | `OperationFingerprint`, `PostgreSqlBusinessOperations` and `PostgreSqlOperationRecovery` bind results to actor/action/key. Current grants precede delivery of stored results. Default effective date is resolved at first commit. `StockReceiptTests.ValidatesSubmittedScaleBeforeReplayAndResolvesColomboDateOnlyOnFirstCommit` exercises midnight replay. | Further design review plus backend/frontend change in follow-ups. Keep compatible fingerprint/version handling when request fields evolve, redact/deny after scope loss, protect stored results across rule changes and preserve original receipts. Test same actor/same payload, changed payload, wrong actor, revocation, midnight and rollback. |
| Audit | Mutation evidence is transactionally captured. `audit.business.read` is Management-only and `audit.security.read` is Admin at baseline. No audit retrieval appears in OpenAPI. | Further business clarification required for the Factory Manager contradiction. IMS-036/037 cover scoped retrieval. Test direct access, redaction and separate exports; verify mutation evidence exists even when retrieval is restricted. |
| Database | Single `ims.stock_positions` row per material, exact decimals and H ≥ R. Opening and receipt constraints protect evidence. The current kernel denies job lock plans and runtime reserved-quantity writes. | Existing scope confirmed for categories, units, one position and verified manual opening. Reviewed migrations expected for durable jobs/requirements/reservation events, role seeds and any approved new evidence or approval persistence. No company precision narrowing, warehouses, speculative date columns or unqualified global reference uniqueness. Test forward migrations on empty and prior-schema synthetic DBs, including legacy receipts, permissions and rollback. |

Retain Gate 1 reproducibility for its historical commit. Each behavioral follow-up needs its own exact-commit CI, affected authorization/UI and PostgreSQL negative/concurrency evidence, and a repeat of the affected opening-to-receipt workflow. Company-device evidence belongs to UAT.

## Gate 2 transaction readiness

**IMS-019 can start with draft persistence and versioned requirements. Activation is gated.** Use a stable key and unique external reference, precise versioned requirements, immutable first approval, and requirements/commitment guards. Draft or private test-fixture work may establish job-lock integration. Keep runtime activation, new job issue and writes to R disabled until the reviewed sign-off/allocation policy and the complete integrated path are available.

1. Build the IMS-019 foundation and review the sign-off and allocation interaction with the Factory Manager. IMS-020 depends on the IMS-019 persistence and lock foundation. IMS-019 activation acceptance depends on IMS-020, with no dependency of IMS-020 on an enabled activation endpoint.
2. Add durable reservation rows and events, with same-transaction activation, partial allocation and H/R/A projection once the chosen design is ready. The tested Gate 1 kernel already has actor/key claims, exact planning, current authorization rechecks, audit and rollback. Its `StockLockPlan` sorts IDs and `PostgreSqlStockWriter` rejects job lock plans before real job persistence. Implement job locks before material-position locks, sort rows within each set, and rediscover or retry if the affected set changes. Take any source or evidence locks in the reviewed ordering.
3. On an activation command, recheck the actor, job state and requirement version under lock. Preserve the original approved BOM, protected commitments and shortage evidence. Commit job revision/state, reservation events, projection, immutable physical events when applicable, audit and durable result as one unit. Use bounded later release/reallocation under the same discipline. A reservation changes R and A only.
4. Integrate issues, returns and normal closure. Stage permitted returns even if waste/exception policy is pending. Keep unsupported write-offs, waste approvals, replacement, overrun, requirement reduction and exceptional closure fail-closed until reviewed and implemented. IMS-028 resolves bounded request contracts before related write paths in IMS-022/029/030. Gate 2 acceptance records any blocked required scenario.
5. Scope role, duplicate and date compatibility separately. A restricted role/projection design and supplier receipt policy can be implemented independently of draft jobs once reviewed. Late-entry groundwork and tests can be designed independently, with enablement gated by the approved date/reporting semantics. Confirm the precise role access before provisioning company operators. Complete full verification, deployment rehearsal and company UAT before live use.

## Company follow-up questionnaire

The defaults below are engineering recommendations for discussion.

| # | Company decision | Recommended default |
|---|---|---|
| 1 | May Factory Managers see business audit history, or is access restricted to Directors? | Management-only business audit and a separate security audit scope for designated account administrators. |
| 2 | Which delegated maintenance, opening and return duties does the Storekeeper need? Should that role see supplier contacts or reports? | Routine posting, authorized preparation and a minimal supplier selector. Authorize any wider access separately. |
| 3 | Which jobs, allocation fields and stock fields should each Supervisor see? | Availability in base units and material allocations/shortages for the jobs they supervise, with minimal identifiers. |
| 4 | Should BOM sign-off and activation reserve the available stock, or should staff perform an immediate explicit reservation step? | One reviewed activation action that commits partial reservations, shortages and the approved version together. Factory Manager chooses priority. |
| 5 | Which in-stock write-offs and post-issue waste need approval? Is there a threshold? | Require independent Director approval for in-stock write-offs. Agree explicit criteria before enabling post-issue waste posting and keep unreviewed paths blocked. |
| 6 | Who authorizes replacements or overruns and must the approver be independent? | Use a bounded request tied to job/material/quantity and a distinct approver for exceptions. Grant Factory Manager routine authority only for agreed cases with explicit bounds. |
| 7 | Should repeated supplier references warn or block? How are split and supplier-less receipts handled? | Block normalized repeats per supplier, use distinct references for splits and document any exception authority and scope before enabling it. |
| 8 | How much routine backdating is permitted, for which transactions and roles, and is a reason required? | Up to two Colombo calendar dates for Factory Manager late receipts initially, with reason and no closed-period postings, subject to policy confirmation. |
| 9 | How are older entries approved, what maximum age applies, and may a closed period change? | Distinct Management approver of an exact request, mandatory reason and a fixed agreed age limit. Keep closed periods locked unless a separately approved reporting/correction policy exists. |
| 10 | Which CSV, PDF, issue slips, job summaries, historical month-end views and trends must ship in Release 1? | Current and date-range views first, export authorized filtered CSV and provide print layouts for slips and summaries. Schedule dedicated PDF, month-end and trends after priorities and date semantics are approved. |
| 11 | Who attests installation and handover, and when should opening cutover be signed off? | Record Factory Manager attestation with the minimum evidence; set the cutover date after readiness and independent opening rehearsal. |
| 12 | Who owns hosting/support, what recovery target within 4–8 business hours is required, and how long is each class of record retained? | Name an accountable company operator, rehearse the agreed recovery target and obtain a documented retention schedule before enabling any pruning. |

## Acceptance and handoff

The register reconciles the twelve responses against the current implementation and records remaining company decisions. The [proposed issue amendments and compatibility work](../planning/development-backlog.md#ims-001-issue-update-plan) supply the next engineering scopes. The company supplies final role, quantity profile, policy, cutover and UAT approval through IMS-043 and IMS-045. Record CI, review outcomes and the merged PR in [IMS-001](https://github.com/shutter2000-digital/inventory-management-system/issues/1) using actual evidence. Independent review and production sign-off each require their own record.
