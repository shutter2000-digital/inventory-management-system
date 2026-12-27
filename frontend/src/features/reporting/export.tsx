import { useState } from "react"
import { Download } from "lucide-react"
import { Button } from "@/components/ui/button"
import { ApiError } from "@/lib/api/client"
import { zApiProblemDetails } from "@/lib/api/generated/zod.gen"
import { hasPermission, permissions as p } from "@/lib/auth/permissions"
import { useVerifiedStaff } from "@/lib/auth/use-session"

export type ReportExportPath =
  | "/api/v1/reports/stock-balances/export"
  | "/api/v1/reports/movements/export"
  | "/api/v1/reports/job-usage/export"
  | "/api/v1/reports/returns-waste/export"

type QueryValue = string | number | boolean | undefined

/** Fetches an authorized CSV export and hands it to the browser as a download. Paging is never sent. */
export async function downloadReportCsv(path: ReportExportPath, query: Readonly<Record<string, QueryValue>>, signal: AbortSignal) {
  const url = new URL(path, window.location.origin)
  for (const [key, value] of Object.entries(query)) {
    if (value !== undefined && value !== "" && key !== "page" && key !== "pageSize") url.searchParams.set(key, String(value))
  }
  let response: Response
  try {
    response = await fetch(url.pathname + url.search, {
      headers: { Accept: "text/csv, application/problem+json" }, credentials: "same-origin", redirect: "error", signal,
    })
  } catch {
    throw new ApiError("The API could not be reached.", "client.networkError")
  }
  const contentType = response.headers.get("Content-Type")?.split(";")[0].trim().toLowerCase()
  if (!response.ok) {
    const payload: unknown = contentType === "application/problem+json" ? await response.json().catch(() => undefined) : undefined
    const problem = zApiProblemDetails.safeParse(payload).data
    throw new ApiError("The export failed.", problem?.code ?? "request.failed", response.status, problem)
  }
  if (contentType !== "text/csv") throw new ApiError("The API returned an unexpected response.", "client.invalidResponse", response.status)
  const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(response.headers.get("Content-Disposition") ?? "")?.[1]
  const blob = await response.blob()
  // A completed response can outlive the requesting session on a shared workstation.
  signal.throwIfAborted()
  const link = document.createElement("a")
  link.download = name ? decodeURIComponent(name) : "ims-report.csv"
  link.href = URL.createObjectURL(blob)
  try {
    document.body.append(link)
    link.click()
  } finally {
    link.remove()
    URL.revokeObjectURL(link.href)
  }
}

function exportMessage(error: unknown) {
  if (error instanceof ApiError) {
    if (error.code === "report.exportTooLarge") return "Too many rows to export (at most 10,000). Narrow the filters and try again."
    if (error.status === 403 || error.status === 401) return "Your account cannot export this report."
    if (error.status === 400) return "Check the filters and try again."
  }
  return "The export could not be downloaded. Try again."
}

/** Shown only with reports.export; the server repeats every check and records the export in the security audit. */
export function ExportCsvButton({ path, query, disabled = false }: {
  path: ReportExportPath; query: Readonly<Record<string, QueryValue>>; disabled?: boolean
}) {
  const { account, scope } = useVerifiedStaff()
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<string>()
  if (!hasPermission(account, p.reportsExport)) return null
  const download = async () => {
    setPending(true)
    setError(undefined)
    try {
      await downloadReportCsv(path, query, scope.signal)
    } catch (failure) {
      setError(exportMessage(failure))
    } finally {
      setPending(false)
    }
  }
  return <div className="flex flex-col gap-1 print:hidden">
    <Button variant="outline" disabled={disabled || pending} onClick={() => void download()}>
      <Download aria-hidden="true" />{pending ? "Preparing CSV…" : "Download CSV"}
    </Button>
    {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
  </div>
}
