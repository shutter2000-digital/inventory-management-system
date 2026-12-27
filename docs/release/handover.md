# IMS demonstration handover

**27 December 2026 · Prototype only · No live release or company sign-off**

Use the [verification record](../testing/verification-update.md) for the exact source revision, measured results, previous failures and limits. The [staff guide](staff-guide.md) contains synthetic screenshots. Use the [walkthrough sheet](uat.md) for supervised practice and the [operations runbook](operations.md) for build, migration, rollback and recovery.

## Software and data boundary

The demonstration builds the React SPA with Node 24.23.0 and pnpm 11.9.0. The API images use .NET SDK 10.0.405 and ASP.NET Core 10.0.16. PostgreSQL 18.7 holds application and control data. The 26 migrations end at `20261208202000_JobReductionReservationReleases`. This increment requires no schema change. Deploy matching API and frontend artifacts because job usage has four additional quantities. The CSV adds four columns. Recheck downstream spreadsheets before replacing an existing extract.

Use synthetic accounts, a new database and a fresh key volume for demonstrations. The demonstration includes neither production credentials nor a data migration from paper or spreadsheets. Keep sensitive documents, key material, access lists, raw logs, dumps and training attendance out of the repository.

## Ownership and support

| Responsibility | Who needs to be appointed or confirmed | Handover evidence |
| --- | --- | --- |
| Budget, hosting, domain and cutover decision | Company Management | Approved service, support contract, cost ceiling, decision date and conditions |
| Account access and identity checks | Managing Director or designated IT administrator | Named primary and deputy, permission review, tested individual recovery channel and separate role approver |
| Daily stock and job reconciliation | Factory Manager and authorized operators | Signed opening coverage, shift procedure, quarterly count and monthly high-value spot-check schedule |
| Independent decisions | Appointed Directors with cover | Authority matrix, escalation limits, rejection and absence procedure |
| Reliability and recovery | Company-appointed IT operator and deputy | Protected backup destination, alerts, measured restore, key recovery, on-call contact and handover acknowledgement |

The named contacts, service hours, escalation contacts and response commitments remain unconfirmed. Record them privately before rollout. For a missing permission or account issue, the administrator checks identity and assignment. For a material discrepancy, the shift lead checks source documents and the ledger. For a suspected duplicate, access disclosure or outage, halt the affected activity, preserve evidence and notify the responsible manager and IT operator. Send the time, build, symptom, reference and last verified outcome through the approved channel. Keep credentials and personal data out of incident reports. Require reconciliation and an authorized restart after recovery.

## Before release

- Obtain CI and human review for the exact proposed revision on a PR to `dev`. Re-run affected tests after any change. Record the reviewed commit, release notes, image digests, migration head and protected evidence links. The release owner can then tag the reviewed candidate. No candidate tag has been issued here.
- Resolve the [open policy decisions](../requirements/company-validation.md), including role scopes, recovery delivery, delivery-reference repeats, approved correction variants, date handling and report priorities. Keep unsupported actions disabled.
- Obtain company approval for a same-origin HTTPS staging site and private database. Test the production proxy, certificates, secret recovery, backup alerts, restore, access revocation, migration and rollback. Assign the operator and deputy.
- Complete the proposed 90-minute hands-on session and any remedial training. Record staff findings and retests on company devices. Require the authorized adoption decision before handling live data.
- At the agreed first-of-month cutover, pause writes, verify signed counts and category coverage, obtain independent approvals, compare source sheets to balances and retain prior records separately. Resolve every discrepancy before allowing transactions. Recheck the first receipts, issues and daily reconciliation. If integrity is uncertain, stop writes and follow the [recovery procedure](operations.md#restore-drill-and-incident-procedure).

## Academic evidence

The [central handover area](https://github.com/shutter2000-digital/project-documentation/tree/main/handover) can reference this package and its reviewed revision. The [Business Plan](https://github.com/shutter2000-digital/project-documentation/tree/main/reports/business-plan) can use the [IMS measurement protocol](uat.md#business-plan-evidence-sheet) and approved aggregate results when available. Engineering timings describe this synthetic system only. No staff productivity, inventory accuracy, cost saving or adoption outcome has been established.
