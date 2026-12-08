# ADR 030 — Durable receipts for staff account changes

**Status** Implemented for review in IMS-032 and IMS-033.

Account creation and status changes use the existing actor-scoped operation executor and require a client operation key. An exact retry returns the committed account snapshot. The operation status endpoint supplies a reference under the same actor and permission rules. Status changes also require the authorization version the administrator reviewed.

The executor takes the existing account-security coordination lock before locking the acting account. It rechecks the actor’s authority and applies the account change, any session revocation, the security audit event and the receipt in a single transaction. PostgreSQL requires the receipt and security audit to agree on actor, action and target. The two registered staff actions use this security audit guard. Existing operations continue to require business audit evidence.

Creation records an inactive named account. Activation requires an enrolled account. Role edits require a trusted approval source and named approval evidence. Enrollment and recovery delivery await management approval. [Account administration decisions](../requirements/ims-032-account-administration.md) · [API design](../architecture/api-design.md#3-authentication-and-authorization)

The isolated demo adds a role receipt after a separate Management Approver records the exact reviewed role set. The proof binds the target's review version and the approver's authorization version. An approval reference acts as the operation key. Effective changes revoke sessions. Approval and execution audit events share the reference, with the approver and executor attributed independently. The live API remains unchanged. [Demo walkthrough](../testing/ims-032-demo-identity.md)
