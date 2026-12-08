import { useEffect, useSyncExternalStore } from "react"
import { useQueryClient } from "@tanstack/react-query"
import { protectedQueryKey } from "@/lib/auth/session"
import { jobExceptionRequestTypes } from "@/lib/navigation/job-paths"
import { useAuthSession } from "@/lib/auth/use-session"
import { businessOperations, type BusinessCommand, type BusinessServices } from "./business-operations"

export function useBusinessOperation() {
  const { session, auth } = useAuthSession()
  const queries = useQueryClient()
  if (session.status !== "authenticated") throw new Error("Business operations require a protected route.")
  const { scope } = session
  const store = businessOperations(scope)
  const state = useSyncExternalStore(store.subscribe, store.snapshot)
  useEffect(() => store.restore(), [store])
  const key = protectedQueryKey(scope, "catalogue", "mutation")
  const services: BusinessServices = {
    isCurrent: () => {
      const current = auth.getSnapshot()
      return current.status === "authenticated" && current.scope === scope
        && !current.pending && !current.denied && !scope.signal.aborted
    },
    csrf: async (signal) => (await auth.getCsrf(signal)).requestToken,
    invalidateCsrf: auth.invalidateCsrf,
    handleProtectedError: (error) => auth.handleProtectedError(error, key),
    refresh: (references) => {
      if (scope.signal.aborted) return
      if (references.some((reference) => reference.type === "staff_account")) {
        void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "users") })
        void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "audit", "security") })
        return
      }
      if (references.some((reference) => reference.type === "write_off_request" || reference.type === "post_issue_waste_request" || reference.type === "correction_request" || jobExceptionRequestTypes.includes(reference.type))) {
        void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "reporting") })
      }
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "stock") })
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "opening") })
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "jobs") })
      void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "audit", "business") })
      void import("@/features/catalogue/api").then(({ refreshCatalogue }) => {
        if (scope.signal.aborted) return
        const current = auth.getSnapshot()
        if (current.status === "authenticated" && current.scope === scope) refreshCatalogue(queries, current, references)
        else void queries.invalidateQueries({ queryKey: protectedQueryKey(scope, "catalogue") })
      })
    },
  }
  return {
    state,
    submit: <T>(command: BusinessCommand<T>) => store.submit(command, services),
    check: () => store.check(services),
    retry: () => store.retry(services),
    dismiss: store.dismiss,
    clearReviewedReminder: store.clearReviewedReminder,
  }
}
