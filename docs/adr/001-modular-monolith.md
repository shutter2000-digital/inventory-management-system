# ADR-001 — Modular monolith and project references

**Status** — Accepted for the development foundation.

The backend builds as one deployable ASP.NET Core API. `Inventory.Api` references Application and Infrastructure. Application references Domain. Infrastructure references Application and Domain. Domain is independent of the other projects and of HTTP and database frameworks. The architecture tests enforce the direct project graph.

The API uses ASP.NET Core configuration, dependency injection, structured logs, Problem Details, Development OpenAPI and separate liveness and readiness endpoints. Public liveness reports process health. Readiness checks the database and applied migrations and belongs on the internal API route. The [API design](../architecture/api-design.md) describes the later versioned business contracts and client generation.

This decision establishes the code boundaries. The [baseline decisions in IMS-001](../planning/development-backlog.md) govern the business model and production requirements.
