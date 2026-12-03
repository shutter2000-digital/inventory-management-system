import { useQuery } from "@tanstack/react-query"
import { CircleCheck, RefreshCw } from "lucide-react"
import { PageHeader } from "@/components/shared/page-header"
import { ErrorState, LoadingState } from "@/components/shared/states"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card"
import { apiRequest } from "@/lib/api/client"
import type { GetLivenessData } from "@/lib/api/generated/types.gen"
import { zGetLivenessResponse } from "@/lib/api/generated/zod.gen"

const liveHealthPath = "/health/live" satisfies GetLivenessData["url"]
const liveHealth = zGetLivenessResponse.refine(({ status }) => status === "Healthy")

export function SystemStatusPage() {
  const health = useQuery({
    queryKey: ["health", "live"],
    queryFn: ({ signal }) => apiRequest(liveHealthPath, liveHealth, { expectedStatus: 200, signal }),
    networkMode: "always",
    refetchOnWindowFocus: false,
  })

  return (
    <>
      <PageHeader
        title="Inventory Management System"
        description="Check the API connection for this development environment."
      />
      <Card className="max-w-2xl">
        <CardHeader>
          <CardTitle>
            <h2>API connection</h2>
          </CardTitle>
          <CardDescription>Checks whether the API process responds.</CardDescription>
          <CardAction>
            <Button variant="outline" size="sm" onClick={() => void health.refetch()} disabled={health.isFetching}>
              <RefreshCw aria-hidden="true" />
              Refresh
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent>
          {health.isPending || health.isFetching ? (
            <LoadingState label="Checking API connection…" />
          ) : health.isError ? (
            <ErrorState title="API unavailable" description="Check that the API is running, then refresh." />
          ) : (
            <div role="status">
              <Badge variant="outline" className="border-success/40 bg-success/10 text-success">
                <CircleCheck aria-hidden="true" />
                API reachable
              </Badge>
            </div>
          )}
        </CardContent>
      </Card>
    </>
  )
}
