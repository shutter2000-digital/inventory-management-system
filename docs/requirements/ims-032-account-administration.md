# IMS-032 and IMS-033 account administration decisions

This records D-01 through D-06 supplied for the account administration workstream. Management still needs to approve the named responsibilities, delivery channel and approval procedure before enrollment or recovery delivery is enabled. [Company decision register](company-validation.md#q-03--responsibilities-and-authority)

| ID | Requirement |
| --- | --- |
| D-01 | A System Administrator designated by Shutter 2000 Plus management verifies staff identity using approved employment records or confirmation from the responsible manager before initiating enrollment or recovery. |
| D-02 | Prefer verified individual company email for enrollment and recovery links. Staff without individual email use a separate management-approved assisted procedure. Shared mailboxes are ineligible for personal recovery. |
| D-03 | Assigning, removing or modifying business roles requires authorization from a designated Director or management representative. Administrators may execute approved changes. They may not approve their own privilege escalation. |
| D-04 | Each role-management operation records the affected account ID, requested roles, named approver, approval reference, timestamp, reason and executing administrator. Security logs exclude passwords, recovery tokens and other credentials. |
| D-05 | Enrollment and recovery links are single-use. The proposed expiry is 15 minutes. Successful password recovery revokes existing sessions and outstanding recovery tokens. |
| D-06 | The first PR contains verified account administration. Enrollment and recovery delivery stay disabled until management approves the responsible roles, channel and process. Both issues stay open until mandatory acceptance criteria are verified. |

## First PR

Administrators can create an inactive named account and manage status with the required grants. Activation requires an existing credential. Account roles and role bundles are visible within existing permission scope. Role editing stays unavailable until the approval source can supply the evidence required by D-04.

## Local demonstration

Synthetic accounts can demonstrate enrollment and password reset with manually copied one-time links on disposable loopback PostgreSQL. A separate synthetic Management Approver can authorize role changes, and the System Administrator applies them using the signed approval. No email delivery is configured. [Demo walkthrough](../testing/ims-032-demo-identity.md)

## Follow-up acceptance evidence

- Verify the authorized administrator and staff identity checks before any invitation or recovery delivery.
- Verify the individual destination and assisted procedure. Exercise denial for shared or unverified destinations.
- Exercise expired and reused links, concurrent redemption, successful session and token revocation, and absence of credentials from audit evidence.
- Verify approval of role assignments, removals and modifications against the exact requested change. Exercise missing or mismatched approval and self-escalation denial. Check the complete audit evidence on success.
- Verify each approved flow through both the API and the staff screens before closing IMS-032 or IMS-033.
