export function createOperationKey(): string {
  return crypto.randomUUID()
}

export function wasIdempotencyReplayed(headers: Headers): boolean {
  return headers.get("Idempotency-Replayed")?.toLowerCase() === "true"
}
