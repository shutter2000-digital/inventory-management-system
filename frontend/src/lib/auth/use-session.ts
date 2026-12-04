import { createContext, useContext, useSyncExternalStore } from "react"
import type { AuthSession } from "./session"

export const AuthContext = createContext<AuthSession | null>(null)

export function useAuthSession() {
  const auth = useContext(AuthContext)
  if (!auth) throw new Error("Authentication is unavailable outside AppProviders.")
  const session = useSyncExternalStore(auth.subscribe, auth.getSnapshot)
  return { auth, session }
}

export function useVerifiedStaff() {
  const { session } = useAuthSession()
  if (session.status !== "authenticated") throw new Error("This feature requires a verified staff session.")
  return session
}
