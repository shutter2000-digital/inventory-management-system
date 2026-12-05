export interface PageResponse<T> {
  items: T[]
  page: number
  pageSize: number
  totalCount: number
}

const quantitySyntax = /^-?(0|[1-9][0-9]{0,11})([.][0-9]{1,6})?$/
const revisionSyntax = /^(0|[1-9][0-9]{0,18})$/
const maxRevision = "9223372036854775807"

export function isDecimalString(value: string): boolean {
  return quantitySyntax.exec(value)?.[0] === value
}

export function isRevisionString(value: string): boolean {
  return revisionSyntax.exec(value)?.[0] === value
    && (value.length < maxRevision.length || value <= maxRevision)
}
