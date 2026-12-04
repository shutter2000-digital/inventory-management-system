import { useId, useState, type ReactNode } from "react"
import { Link, useLocation } from "react-router"
import { useForm } from "react-hook-form"
import { Archive, Pencil } from "lucide-react"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState } from "@/components/shared/states"
import {
  AlertDialog, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog"
import { Button } from "@/components/ui/button"
import { NotesField } from "@/components/inventory/field-control"
import { ApiError } from "@/lib/api/client"
import { zCatalogueArchiveRequest } from "@/lib/api/generated/zod.gen"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { catalogueCommand, recordPath, type CatalogueKind, type CatalogueRecord } from "./api"
import { BackToCatalogue } from "./record-page"
import { isStale, writeError } from "./record-errors"

export function RecordDetail({ record, kind, label, edit, archive, refresh, children }: {
  record: CatalogueRecord; kind: CatalogueKind; label: string; edit: boolean; archive: boolean
  refresh: () => void; children: ReactNode
}) {
  const [problem, setProblem] = useState<unknown>()
  return (
    <>
      <BackToCatalogue kind={kind} />
      <PageHeader title={record.name} description={record.code} actions={<>
        {record.active && archive && <ArchiveControl record={record} kind={kind} label={label}
          onFailure={(error) => { setProblem(error); if (isStale(error)) refresh() }} onCommitted={() => setProblem(undefined)} />}
        {record.active && edit && <Button asChild><Link to={`${recordPath(kind, record.id)}/edit`}>
          <Pencil aria-hidden="true" />Edit {label}
        </Link></Button>}
      </>} />
      {!!problem && <ErrorState title={`Could not archive ${label}`} description={writeError(problem)} />}
      {children}
    </>
  )
}

function ArchiveControl({ record, kind, label, onFailure, onCommitted }: {
  record: CatalogueRecord; kind: CatalogueKind; label: string; onFailure: (error: unknown) => void; onCommitted: () => void
}) {
  const location = useLocation()
  const [open, setOpen] = useState(location.state?.archive === true)
  const [revision, setRevision] = useState(record.version)
  const reasonId = useId()
  const form = useForm({ defaultValues: { reason: "" } })
  const { state, submit } = useBusinessOperation()
  const pending = form.formState.isSubmitting
  const locked = isBusinessLocked(state)
  const submitArchive = form.handleSubmit(async (values) => {
    const payload = zCatalogueArchiveRequest.safeParse({ reason: values.reason.trim(), expectedVersion: revision })
    if (!payload.success) {
      form.setError("reason", { type: "validation", message: "Enter an archive reason of up to 1,000 characters." }, { shouldFocus: true })
      return
    }
    const result = await submit(catalogueCommand(kind, "archive", payload.data, record.id))
    if (result.status === "rejected") {
      const field = result.error instanceof ApiError ? result.error.problem?.errors?.find((item) => item.path === "reason") : undefined
      if (field) {
        form.setError("reason", { type: "server", message: field.message }, { shouldFocus: true })
        return
      }
      onFailure(result.error)
    }
    if (result.status === "committed" || result.status === "replayed") onCommitted()
    if (result.status !== "locked") setOpen(false)
  })

  return (
    <AlertDialog open={open} onOpenChange={(next) => {
      if (pending) return
      if (next) {
        setRevision(record.version)
        form.reset()
      }
      setOpen(next)
    }}>
      <AlertDialogTrigger asChild><Button variant="outline" disabled={locked}>
        <Archive aria-hidden="true" />Archive
      </Button></AlertDialogTrigger>
      <AlertDialogContent className="w-[calc(100%-2rem)] sm:max-w-md">
        <AlertDialogHeader>
          <AlertDialogTitle>Archive {label}?</AlertDialogTitle>
          <AlertDialogDescription className="wrap-break-word">
            {record.name} ({record.code}) will be excluded from new routine use. Its historical references will remain available.
          </AlertDialogDescription>
        </AlertDialogHeader>
        <form onSubmit={(event) => void submitArchive(event)} noValidate className="space-y-4">
          <NotesField id={reasonId} label="Archive reason" required maxLength={1000}
            disabled={locked || pending} error={form.formState.errors.reason?.message} {...form.register("reason")} />
          <AlertDialogFooter>
            <AlertDialogCancel disabled={pending}>Cancel</AlertDialogCancel>
            <Button type="submit" variant="destructive" disabled={pending || locked}>
              {pending ? "Archiving…" : `Archive ${label}`}
            </Button>
          </AlertDialogFooter>
        </form>
      </AlertDialogContent>
    </AlertDialog>
  )
}
