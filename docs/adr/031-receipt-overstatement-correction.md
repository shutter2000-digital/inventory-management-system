# ADR 031 - Receipt overstatement correction

**Status** Implemented for review in the first IMS-029 increment.

C1 corrects one original receipt movement. A requester submits the positive overstatement amount, the reviewed source token and stock revisions, the reason, and references to verified delivery and reconciliation evidence. The references are attestations to a record reviewed by staff. The system does not retrieve the source documents. The existing correction permissions and standard stock scope apply. A different, explicitly appointed Director decides.

The current source must be a positive receipt with active material, compatible base unit and verified opening. The correction is bounded by both remaining uncorrected receipt quantity and current available stock. This increment conservatively blocks a receipt after any later deduction of the same material, except an already approved correction of that exact receipt. The pooled ledger has no lot provenance to attribute a later issue or other deduction. Reservations remain untouched. Later positive receipts do not provide extra correction capacity for the original.

Requests and decisions are append-only. The approval applies one negative `receipt_correction` movement in the current Colombo business date. PostgreSQL binds the movement to its receipt, exact request, separate decision, source and resulting position. The source receipt and original delivery history remain immutable. Transaction receipt, audit and effect commit together. Rejection records a terminal decision with zero stock effect.

This increment accepts one line with `reservationTreatment: "none"`. Other correction types, mixed or multi-line requests, reservation restoration, and bound job exceptions retain their separate review and implementation stages. [IMS-028 design](../design/exception-correction-contracts.md#correction-combinations) ? [Issue #29](https://github.com/shutter2000-digital/inventory-management-system/issues/29)
