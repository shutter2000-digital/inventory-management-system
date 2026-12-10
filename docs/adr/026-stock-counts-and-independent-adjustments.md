# ADR 026 — Stock counts and independent adjustments

- Status — Accepted for the IMS-027 backend
- Date — 2026-12-07
- Applies to Q-03a, Q-07b and FR-REC-01–04. [IMS-027](https://github.com/shutter2000-digital/inventory-management-system/issues/27)

## Record the observation

The stockroom uses the same single-material operation for quarterly full counts, monthly high-value checks and ad hoc reconciliation. Staff capture the current physical version before observing stock and coordinate activity until they submit the observation. The API uses the authenticated operator and server submission time. It captures the exact observed and expected quantities, material, base unit, precision and physical version under the position lock. Staff may record an observed quantity of zero or below current reservations. Count evidence is immutable and leaves on-hand, reservations and the movement history intact.

A request references one count and gives a reason. The server derives the signed difference. A count with no difference remains available in history. A count with a discrepancy can support one pending or posted request. A rejected request remains available for review. A new request must still pass the count freshness checks.

## Decide and post

An authorized Director distinct from the requester decides the request. Combined role grants preserve the independent actor check for both decisions. The transaction locks the position and material before the request. Approval compares the request version, physical version, historical unit and expected on-hand, then checks observed physical quantity against live reservations. Offsetting movements still advance the physical version. An intervening reservation change requires a current capacity check. Staff resolve an allocation conflict through the existing authorized reservation workflow and can retry approval if the count is still current.

Approval commits one signed adjustment movement with its request, posting, balance, audit and operation receipt. Rejection commits the immutable decision, audit and receipt. The same idempotency key and payload replay a committed result subject to current authorization. The movement appears in ordinary stock history with the decision reason. PostgreSQL verifies the count and request evidence, the required audit actions and the corresponding posting. Pending requests gate archive of the affected material.

## Handoff

Q-03 still governs live role provisioning. Record the observation again after any intervening physical movement and reject an outdated request. IMS-031 owns the operator and review screens. IMS-028 owns the pending Q-06d decisions on waste, write-offs and replacement authority, along with the correction and exception contracts. [API contract](../architecture/api-design.md#8-counts-adjustment-and-correction-uc-05-uc-13) · [Company decisions](../requirements/company-validation.md)
