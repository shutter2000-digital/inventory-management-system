import { useState } from "react"
import { CircleCheck, CircleHelp, TriangleAlert } from "lucide-react"
import { PageHeader } from "@/components/shared/page-header"
import { SectionHeader } from "@/components/shared/page-layout"
import { EmptyState, LoadingState } from "@/components/shared/states"
import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert"
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle, AlertDialogTrigger,
} from "@/components/ui/alert-dialog"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardContent, CardHeader } from "@/components/ui/card"
import { Field, FieldDescription, FieldError, FieldLabel } from "@/components/ui/field"
import { Input } from "@/components/ui/input"
import { Pagination, PaginationContent, PaginationItem } from "@/components/ui/pagination"
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table"

const samples = [
  { code: "DEMO-001", name: "Sample label roll", state: "Ready", style: "border-success/40 text-success" },
  { code: "DEMO-002", name: "Sample carton", state: "Low stock", style: "border-warning/40 text-warning" },
  { code: "DEMO-003", name: "Sample shelving bin", state: "Baseline pending", style: "border-info/40 text-info" },
]

export function DesignSystemPage() {
  const [search, setSearch] = useState("")
  const [page, setPage] = useState(1)
  const matches = samples.filter((sample) => [sample.code, sample.name].join(" ").toLowerCase().includes(search.trim().toLowerCase()))
  const pageCount = Math.max(1, Math.ceil(matches.length / 2))

  return (
    <>
      <PageHeader title="Design system" description="Development examples with synthetic data." />
      <Card>
        <CardHeader><SectionHeader title="Table and filters" /></CardHeader>
        <CardContent className="space-y-4">
          <Field className="max-w-xs">
            <FieldLabel htmlFor="sample-search">Search examples</FieldLabel>
            <Input id="sample-search" type="search" value={search} onChange={(event) => {
              setSearch(event.target.value)
              setPage(1)
            }} />
          </Field>
          {matches.length ? (
            <Table>
              <TableHeader><TableRow><TableHead>Code</TableHead><TableHead>Name</TableHead><TableHead>Status</TableHead></TableRow></TableHeader>
              <TableBody>
                {matches.slice((page - 1) * 2, page * 2).map((sample) => (
                  <TableRow key={sample.code}>
                    <TableCell className="font-medium tabular-nums">{sample.code}</TableCell>
                    <TableCell>{sample.name}</TableCell>
                    <TableCell><Badge variant="outline" className={sample.style}>{sample.state}</Badge></TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          ) : <EmptyState title="No examples match" description="Change or clear the search." />}
          <Pagination>
            <PaginationContent>
              <PaginationItem><Button variant="outline" disabled={page === 1} onClick={() => setPage(page - 1)}>Previous</Button></PaginationItem>
              <PaginationItem className="px-2 text-sm tabular-nums">Page {page} of {pageCount}</PaginationItem>
              <PaginationItem><Button variant="outline" disabled={page === pageCount} onClick={() => setPage(page + 1)}>Next</Button></PaginationItem>
            </PaginationContent>
          </Pagination>
        </CardContent>
      </Card>
      <Card>
        <CardHeader><SectionHeader title="Forms and feedback" /></CardHeader>
        <CardContent className="space-y-4">
          <Field className="max-w-xs" data-invalid>
            <FieldLabel htmlFor="sample-code">Example code (required)</FieldLabel>
            <Input id="sample-code" aria-invalid aria-describedby="sample-error" required />
            <FieldDescription>Use the code supplied on the label.</FieldDescription>
            <FieldError id="sample-error">Enter an example code.</FieldError>
          </Field>
          <Alert className="border-success/30 text-success">
            <CircleCheck aria-hidden="true" /><AlertTitle>Example saved</AlertTitle>
          </Alert>
          <Alert className="border-warning/30 text-warning">
            <TriangleAlert aria-hidden="true" /><AlertTitle>Review required</AlertTitle>
            <AlertDescription>Verify the example before confirming.</AlertDescription>
          </Alert>
          <Alert className="border-info/30 text-info">
            <CircleHelp aria-hidden="true" /><AlertTitle>Reference information</AlertTitle>
          </Alert>
          <LoadingState label="Loading examples…" />
          <AlertDialog>
            <AlertDialogTrigger asChild><Button variant="destructive">Open example confirmation</Button></AlertDialogTrigger>
            <AlertDialogContent>
              <AlertDialogHeader><AlertDialogTitle>Discard the example?</AlertDialogTitle>
                <AlertDialogDescription>This confirmation demonstrates the destructive action pattern.</AlertDialogDescription>
              </AlertDialogHeader>
              <AlertDialogFooter><AlertDialogCancel>Cancel</AlertDialogCancel><AlertDialogAction onClick={() => { setSearch(""); setPage(1) }}>
                Discard example edits
              </AlertDialogAction></AlertDialogFooter>
            </AlertDialogContent>
          </AlertDialog>
        </CardContent>
      </Card>
    </>
  )
}
