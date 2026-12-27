# Using the IMS demonstration

This guide uses synthetic examples from Chrome on 27 December 2026. The screenshots show different exercises. Codes, unit suffixes and staff names are invented. Use your own named account. Your menu follows your assigned duties. If a required action is missing, ask the designated administrator to check your access.

## Start and finish a shift

1. Sign in and complete any required password change. Never share a password or a recovery code.
2. Check the name in **My account** before posting. On a shared device, use the account menu to **Sign out** between people. Confirm the sign-in screen appears and the previous person's records cannot be reopened.
3. If a save seems interrupted, **stop**. Use **Check operation status** and review any committed result. If offered, use **Retry same request** with the original details and account. Do not start another posting to replace an uncertain one. Preserve the reference and ask the shift lead to reconcile the operation with stock history before repeating a physical handover.

## Look up stock

**Supervisor or viewer.** In the restricted lookup, enter the exact **Material code** and check the unit and available quantity. Ask the Factory Manager to resolve a shortage or check a job outside your view.

**Stock operator or manager.** Open **Stock balances**, search by code or name and check the observation time. Refresh after a handover. **On hand** is physical stock. Subtract **Reserved** to get **Available** for other work. A pending opening means the count is unknown. An established zero is a verified count. A low-stock flag appears when available stock reaches or falls below the configured threshold.

![Stock balances showing a pending rail, a verified zero for paint and two materials with positive stock](images/balances.png)

## Prepare opening stock and receive deliveries

**Authorized preparer.** Confirm the material code, category and base unit under **Materials**. Ask the catalogue maintainer to resolve mismatches before counting. In **Opening stock**, prepare a draft from the signed count sheet, record the reference and enter each verified quantity, including actual zeroes. Submit for a different authorized Director to check. Never use a receipt to invent a starting balance.

**Receiving operator.** Check the physical delivery against the paperwork before posting.

1. From **Stock balances** choose **Receive stock**. Check the supplier and delivery reference against existing records. Pause if the same delivery may already have been posted.
2. Under **Supplier arrangement**, select the active supplier or explain a legitimate exception. Record the delivery reference. Add each material in its displayed unit. Check decimal places and use whole pieces for countable items.
3. Select **Review receipt**. Compare every line with the delivery. New postings use the current Colombo business date. Escalate late paperwork. Choose **Back to edit** for an error or **Post receipt** once the delivery is verified.
4. Check the committed quantities and **Stock movements**. If any line is rejected, check the whole receipt before resubmitting. Posted records cannot be edited.

<img src="images/receipt.png" width="320" alt="Phone view of the receipt review with supplier, reference, units, quantities and Post receipt">

## Allocate, issue and return materials

**Factory Manager.** Under **Jobs** create a draft with the job reference and original material requirements. Save the draft, preview the allocation and check shortages. Sign off only after verifying the bill of materials. Activation reserves up to the available quantity for each requirement. It leaves physical stock unchanged. Review a changed preview again. Release or reallocate reservations explicitly when priorities change.

**Issuing operator.** Open **Issue stock**. Enter the handover reference and choose the correct destination. For a reserved line, use **Add reservation** and check the job and remaining reservation. Enter any unreserved quantity separately against available stock and open demand. Record internal use only for a genuine internal issue.

Choose **Review issue**. Check each source, material and quantity against the physical handover. In the example, three units come from the job reservation and four from free stock. Choose **Post issue** once. Check the committed balance and the posting reference. If permitted, open **View committed posting** and select **Print issue slip**.

![Confirm stock issue with separate reserved and unreserved quantities for the same synthetic job](images/issue.png)

**Returning operator.** Open the original issue from **Stock movements**. Select **View issue dispositions** and check remaining return capacity. Physically inspect fit and condition. Enter only the usable return quantity and reason, confirm verification, then choose **Review return** and **Post return**. A reusable return restores general stock once. It does not restore the reservation.

| If you find this | Action |
| --- | --- |
| Damage in the store | Request a stock write-off with inspection and handling evidence. An independent authorized Director checks availability and decides. |
| Waste after issue | Link the waste request to the original eligible issue. Approved waste reduces the returnable quantity. Do not deduct stock again. |
| Replacement, overrun, reduction or exceptional settlement | Request the exact change for independent review. Wait for the decision and check its result. Keep the original signed requirements. |
| Overstated receipt | Use **Receipt corrections** for the eligible original line. Supply the evidence and reason. If blocked by later activity, escalate the dependency. Never create a balancing issue. |

**Factory Manager.** Review **Material readiness** and, if permitted, **Print job material summary**. Check issues, returns, outstanding demand and unused reservations before closing. Record actual handover and Supervisor confirmation for completion. Resolve outstanding issues before cancellation. Check released reservations and retain the closure evidence.

## Reconcile a physical count

**Counter.** In **Counts** select **New count**, identify the material and **Begin physical count**. Enter **Counted stock** from the physical observation. Choose **Review count** and **Record count**. For a discrepancy, select **Request adjustment**, explain it, review and submit. Recording or requesting leaves the balance unchanged.

**Independent Director.** In **Adjustments** compare the recorded observation, expected stock, current reservations and signed evidence. Enter the decision reason. Approve only the exact reviewed change or reject with a reason. A stale count needs a fresh observation, even if stock has returned to the original quantity. A proposed deduction below reserved stock must stop for review.

<img src="images/approval.png" width="320" alt="Independent approval of a count of 12 against expected stock of 10, showing the proposed increase of two">

After approval, verify **one** movement for the difference. In the example, 10 becomes 12. Rejection leaves 10 unchanged if no other movements occurred.

## Review records and manage access

- **Factory Manager and Management** can use **Reports** within their grants. Filter current stock for low items, filter movements by receipt or issue and Colombo dates, and review job usage, shortages, returns and wastage, physical counts and adjustments. Compare like materials and units. A date range does not reconstruct a past balance.
- **Print** covers the visible report page. Where **Download CSV** is offered, it uses the applied filters across pages. Narrow an oversized result. Keep downloads and printouts in approved storage and collect paper immediately.
- **Management** reviews **Business audit** for the original action, decision and resulting record. **System Administrator** reviews **Security audit** for account actions. Use **Users and roles** to check account status. New accounts start inactive. Escalate role or credential requests through the designated administrator. The synthetic credential exercise is confined to the demo environment.

For practice, use the [walkthrough and measurement sheet](uat.md). For an outage, record the time, action and reference without credentials and use the [support procedure](handover.md).
