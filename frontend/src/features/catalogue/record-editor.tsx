import { useEffect, useRef, useState, type MutableRefObject, type ReactNode } from "react"
import { Link, useBlocker, useBeforeUnload, useNavigate } from "react-router"
import type { FieldValues, Path, UseFormReturn } from "react-hook-form"
import { ErrorState } from "@/components/shared/states"
import { Button } from "@/components/ui/button"
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from "@/components/ui/alert-dialog"
import { Card, CardContent, CardFooter } from "@/components/ui/card"
import { ApiError } from "@/lib/api/client"
import { isBusinessLocked } from "@/lib/api/business-operations"
import { useBusinessOperation } from "@/lib/api/use-business-operation"
import { catalogueCommand, catalogueHome, recordPath, type CatalogueKind } from "./api"
import { isStale, mapFormErrors, writeError } from "./record-errors"

export function useRecordSave<T extends FieldValues>(form: UseFormReturn<T>, fields: readonly Path<T>[],
  kind: CatalogueKind, id?: string, refresh?: () => void) {
  const operation = useBusinessOperation()
  const navigate = useNavigate()
  const [error, setError] = useState<unknown>()
  const [awaiting, setAwaiting] = useState<string>()
  const leaving = useRef(false)
  const mounted = useRef(true)
  useEffect(() => {
    mounted.current = true
    return () => { mounted.current = false }
  }, [])

  const state = operation.state
  useEffect(() => {
    if (!awaiting || state.phase === "idle" || state.id !== awaiting) return
    if (state.phase !== "recovered" && state.phase !== "replayed" && state.phase !== "committed") return
    const target = state.references?.[0]?.id
    leaving.current = true
    void navigate(target ? recordPath(kind, target) : catalogueHome(kind), { replace: true })
  }, [awaiting, kind, navigate, state])

  async function save(body: unknown) {
    if (awaiting) return
    form.clearErrors()
    setError(undefined)
    const result = await operation.submit(catalogueCommand(kind, id ? "update" : "create", body, id))
    if (!mounted.current) return
    if (result.status === "unresolved") setAwaiting(result.id)
    if (result.status === "rejected") {
      setError(result.error)
      if (result.error instanceof ApiError) mapFormErrors(form, fields, result.error.problem?.errors ?? [])
      if (isStale(result.error)) refresh?.()
    }
    if (result.status === "committed" || result.status === "replayed") {
      leaving.current = true
      void navigate(recordPath(kind, result.data.id), { replace: true })
    }
  }

  return {
    save, error, clearError: () => setError(undefined), leaving,
    locked: isBusinessLocked(state) || !!awaiting,
  }
}

function LeaveGuard({ dirty, leaving }: { dirty: boolean; leaving: MutableRefObject<boolean> }) {
  const blocker = useBlocker(({ currentLocation, nextLocation }) => dirty && !leaving.current
    && currentLocation.pathname !== nextLocation.pathname)
  useBeforeUnload((event) => {
    if (dirty && !leaving.current) event.preventDefault()
  })
  return (
    <AlertDialog open={blocker.state === "blocked"} onOpenChange={(open) => {
      if (!open && blocker.state === "blocked") blocker.reset()
    }}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>Discard unsaved changes?</AlertDialogTitle>
          <AlertDialogDescription>Changes made in this form will be lost if you leave.</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Keep editing</AlertDialogCancel>
          <AlertDialogAction onClick={() => { if (blocker.state === "blocked") blocker.proceed() }}>
            Discard changes
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  )
}

export function RecordForm({ children, onSubmit, dirty, leaving, disabled, submitting, submitLabel, cancelTo }: {
  children: ReactNode
  onSubmit: React.FormEventHandler<HTMLFormElement>
  dirty: boolean
  leaving: MutableRefObject<boolean>
  disabled: boolean
  submitting: boolean
  submitLabel: string
  cancelTo: string
}) {
  return (
    <>
      <LeaveGuard dirty={dirty} leaving={leaving} />
      <form method="post" onSubmit={onSubmit} noValidate autoComplete="off" aria-busy={submitting} className="w-full max-w-3xl">
        <Card>
          <CardContent className="space-y-5">{children}</CardContent>
          <CardFooter className="flex flex-wrap justify-end gap-2 border-t pt-4">
            <Button variant="outline" asChild><Link to={cancelTo}>Cancel</Link></Button>
            <Button type="submit" disabled={disabled || submitting}>{submitting ? "Saving…" : submitLabel}</Button>
          </CardFooter>
        </Card>
      </form>
    </>
  )
}

export function RecordSaveError({ error, latest, onUseLatest }: {
  error: unknown
  latest?: { name: string; code: string; version: string; active: boolean }
  onUseLatest?: () => void
}) {
  if (!error) return null
  return (
    <div className="space-y-3">
      <ErrorState title={isStale(error) ? "Review the latest record" : "Change not saved"} description={writeError(error)} />
      {latest && isStale(error) && <div className="space-y-2 border px-3 py-3">
        <p className="text-sm wrap-break-word">{latest.name} · {latest.code} · version {latest.version}
          {!latest.active && " · Archived"}</p>
        {onUseLatest && <Button type="button" variant="outline" onClick={onUseLatest}>Replace draft with latest values</Button>}
      </div>}
    </div>
  )
}
