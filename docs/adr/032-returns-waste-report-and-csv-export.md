# ADR 032 - Returns and wastage report and audited CSV export

**Status** Proposed for team review with IMS-034, IMS-035 and IMS-040. The output formats and their priority remain open under Q-09c; this increment does not settle them.

## Returns and wastage report

`GET /reports/returns-waste` lists one row per committed reusable return, approved in-stock write-off and approved post-issue waste. Reusable returns and write-offs come from their stock movements. Post-issue waste comes from approved `post_issue_waste` dispositions, because it changes accountability but not stock. Each row states its `stockEffect` (`increase`, `decrease` or `none`) so the report cannot be read as a second deduction. Pending and rejected requests, reasons and evidence references are excluded. Totals per material and base unit cover the whole filtered set and never combine units. Count, page and totals are read in one repeatable-read transaction. Job usage gains `postIssueWaste`, which is already part of net issued.

The report needs `reports.read`, `stock.movements.read` and `jobs.read`, a reporting role and standard stock-history visibility. It is a date-range view of events, not a historical balance.

## CSV export

Each report that has a JSON view gains `GET /reports/{report}/export` for `stock-balances`, `movements`, `job-usage` and `returns-waste`. The previously proposed single `/reports/{reportKey}/export` route was split so that each export declares exactly the permissions of its own report plus `reports.export`. The export reuses the report's filter parser and scope checks, including supplier and job scope for movements. `page` and `pageSize` are ignored and every matching row is exported.

- **Size.** More than 10,000 matching rows returns 422 `report.exportTooLarge`. A file is never silently truncated. The proposed 366-day history window is not yet enforced; the row cap bounds the work instead.
- **Format.** UTF-8 with byte-order mark, CRLF line endings and RFC 4180 quoting so that Excel opens it directly. Quantities are exact invariant decimals. Times are UTC and dates are Colombo business dates, as in the JSON.
- **Formula injection.** A text cell beginning with `=`, `+`, `-`, `@`, tab or carriage return gets a leading apostrophe. Plain signed numbers are left numeric.
- **Disclosure.** Columns mirror the JSON fields the same caller may already read; private reasons and evidence are not added. Responses are `Cache-Control: no-store`.
- **Audit.** Every export writes a security-scope `report.exported` event with the report key, applied filters and row count before the file is returned. Free-text search is recorded only as `[provided]`. If the audit write fails, the export fails. Security scope is used because an export has no business operation receipt, which business-scope audit rows require.

## Print

The reports page adds a browser **Print** action. The printout names the report, the applied filters and the Colombo print time, and states that only the visible page is printed. No PDF is generated.

## IMS-034, IMS-035 and IMS-040 verification update

Ordinary gross, returned and net quantities retain their existing meanings. Job usage and CSV now also show executed replacement and overrun issues and each source's reusable returns. Count only decisions with a movement. Aggregate returns per movement before summing by requirement. A return after closure updates current usage while the signed closure stays fixed. Additional issues never fill ordinary shortages. The CSV appends four columns after active shortage.

The proposed paper copies use the current authorized record, the corresponding reporting role and permissions, and `reports.export`. Issue slips come from a committed issue posting. They show the original issued amount as a positive quantity, exclude private notes and suppress job references without `jobs.read`. Job summaries use one approved readiness response including its observation time. Neither reads any additional records. Browser printing cannot prove delivery of a physical copy. CSV remains a separately audited server export. An in-flight download is cancelled when the requesting session ends.

## Open questions

- Q-09c: confirm CSV and PDF priority, printed issue slips and job summaries.
- Whether `reports.export` should be granted more narrowly than all managers, and whether exports need a stricter retention or review rule.
- Whether the 10,000-row cap and the 366-day window match company practice.
