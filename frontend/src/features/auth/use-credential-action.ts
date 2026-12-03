import { useRef, useState } from "react"
import { ApiError } from "@/lib/api/client"
import { useAuthSession } from "@/lib/auth/use-session"

type Operation = "sign-in" | "change-password" | "sign-out"
type Feedback = { title: string; message?: string; csrf?: boolean }

function credentialFeedback(error: unknown, operation: Operation): Feedback {
  const code = error instanceof ApiError ? error.code : undefined
  switch (code) {
    case "auth.invalidCredentials":
      return { title: operation === "change-password" ? "The current password is incorrect." : "Username or password is incorrect." }
    case "auth.rateLimited": {
      const seconds = (error as ApiError).retryAfterSeconds
      const wait = seconds === undefined ? "Try again in a little while."
        : seconds > 60 ? "Try again in about " + Math.ceil(seconds / 60) + " minutes."
        : "Try again in " + Math.max(1, seconds) + (seconds === 1 ? " second." : " seconds.")
      return { title: "Too many attempts.", message: wait }
    }
    case "csrf.invalid":
      return { title: "Refresh form security.", message: "Refresh the form before submitting again.", csrf: true }
    case "request.invalid":
      return { title: "Check your entries.", message: operation === "change-password"
        ? "Use a new password that meets the requirements below." : "Use your assigned username and password." }
    case "auth.required":
    case "auth.passwordChangeRequired":
      return { title: "Verify your session to continue." }
    case "auth.forbidden":
    case "auth.httpsRequired":
      return { title: "This request cannot be completed.", message: "Contact your system administrator if the problem continues." }
    case "client.networkError":
    case "client.invalidResponse":
    case "server.unavailable":
      return { title: "The service is unavailable.", message: "Check your connection and verify your session." }
    default:
      return { title: "The request could not be completed.", message: "Try again when the service is available." }
  }
}

export function useCredentialAction(operation: Operation) {
  const { auth } = useAuthSession()
  const [problem, setProblem] = useState<Feedback>()
  const [refreshing, setRefreshing] = useState(false)
  const [tokenRefreshed, setTokenRefreshed] = useState(false)
  const active = useRef(false)

  async function submit(send: () => Promise<void>) {
    if (active.current) return
    active.current = true
    setProblem(undefined)
    setTokenRefreshed(false)
    try {
      await send()
    } catch (error) {
      setProblem(credentialFeedback(error, operation))
    } finally {
      active.current = false
    }
  }

  async function refreshToken() {
    if (active.current) return
    active.current = true
    setRefreshing(true)
    try {
      await auth.refreshCsrf()
      setProblem(undefined)
      setTokenRefreshed(true)
    } catch {
      setProblem({ title: "Form security is unavailable.", message: "Check your connection and try refreshing again.", csrf: true })
    } finally {
      active.current = false
      setRefreshing(false)
    }
  }

  return { problem, refreshing, tokenRefreshed, submit, refreshToken }
}
