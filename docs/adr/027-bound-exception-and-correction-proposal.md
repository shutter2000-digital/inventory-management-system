# ADR 027 — Bound exception and correction proposal

- Status — Proposed for IMS-028 design review
- Date — 2026-12-07
- Applies to API-D06, DM-D05, RP-D02, UX-D05 and API-T25. [IMS-028](https://github.com/shutter2000-digital/inventory-management-system/issues/28)

## Context

**Implementation update, 27 December 2026.** The original proposal below predates the [reported Q06 decisions](../requirements/ims-028-company-decisions.md#response-record), [controlled damage and waste](029-controlled-write-off-and-post-issue-waste.md), [receipt overstatement](031-receipt-overstatement-correction.md) and [typed job decisions](../architecture/api-design.md#implemented-job-decisions). These implemented subsets have [local verification](../testing/verification-update.md). Team acceptance of the technical scope remains open.

The stock kernel records physical movements, reservations and issue dispositions independently. Ordinary job closure preserves verified handover and its reviewed material snapshot. Counts and independent adjustments now record the observed physical version and a distinct decision. The merged IMS-026 evidence verifies the routine slice. Separate waste and approved write-off are still mandatory outstanding criteria. Q-06 confirms the behavioral distinction between a usable return and waste. Its approval, replacement, overrun and exceptional settlement policies need a company decision. [Gate 2 evidence](../testing/gate-2.md) · [Company decisions](../requirements/ims-028-company-decisions.md)

## Proposed decision

Use typed request and decision aggregates for write-off, waste, correction and bound job effects. Store the exact source, unit, quantity, independent decision, reviewed versions and result links. A pending request changes no stock. One decision executes the exact effect atomically with its evidence, audit and durable receipt. Use the existing transaction order, authorization and recovery. Disallow arbitrary balance edits, automated reversal of dependencies and reuse of an approval as authorization for later commands.

Apply source-specific effective amounts to return, waste and correction capacity. Preserve physical movement, reservation events and immutable job evidence as separate records. Enable only reviewed recording-error variants with proven dependencies. For reserved issues, start with traceable consumption kept settled and a positive stock compensation. A later restoration needs its own review and exact original consumed slices.

Use distinct exact decisions for replacement, overrun, approved BOM revision and exceptional closure. Bind physical issue effects to one approval and preserve the original BOM. Use current reviewed material obligations and authenticated operational evidence for exceptional closure. Preserve the terminal snapshot and original decision when a later valid return changes current history.

## Alternatives and consequences

| Alternative | Assessment |
| --- | --- |
| Generic reversal or untyped approval payload | A broad writer cannot prove each target’s current dependency, source capacity, reservation treatment or job effect. Typed routes and constraints let the server approve and verify only the intended case. |
| A replacement/overrun token for later issue | Later drawdown needs separate expiry, revocation, bounded consumption, reauthorization and locking. Execute at approval for the first proposal. Review any deferred model independently. |
| Treat waste, correction or closure as ordinary stock posting | A single ledger effect would lose provenance or create a second physical deduction. Preserve nonphysical evidence and per-material stock/reservation projections. |
| Reopen a terminal job to correct history | A later effect can preserve original evidence, directed by explicit authorized reconciliation. Terminal lifecycle and snapshots stay fixed. |

The project owner reported approval of Q06-D1–D7 in the IMS-022 task. The response record identifies the permitted scope and evidence. IMS-022 applies the D1/D2 subset through its focused technical decision and verification. D3–D7 still need their family-specific engineering review, migrations and tests. Named company authority and formal UAT remain separate. [Decision response record](../requirements/ims-028-company-decisions.md#response-record) · [D1/D2 technical decision](029-controlled-write-off-and-post-issue-waste.md) · [Implementation contract](../design/exception-correction-contracts.md) · [API and schema](../architecture/exception-correction-proposal.md) · [Planned acceptance](../testing/ims-028-acceptance-design.md)
