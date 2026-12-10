# ADR-005 — Same-origin packaging and local database operation

**Status** — Accepted for the development foundation. Production hosting remains open under SRS Q-11.

**IMS-001 follow-up.** Company-owned cloud, dedicated subdomain, daily PostgreSQL backups and restore targets are now requirements. Provider, final retention schedule and support ownership remain open. See [Q-11](../requirements/company-validation.md#q-11--production-ownership-and-recovery).

In host development, Vite proxies API requests and liveness to the API. The optional local Compose application serves the compiled SPA and proxies API requests on the same origin. The proxy routes API paths before the SPA fallback. Migration execution uses its own service and credentials.

Use one PostgreSQL database with `ims`, `identity` and `control` schemas. The infrastructure-only EF Core baseline creates these schemas and records migration state. The runtime role can connect and check readiness. The migrator owns schema changes. The application process reads only its runtime connection string. CI uses disposable PostgreSQL with synthetic credentials.

The [database design](../architecture/database-design.md) records the provisional table model. IMS-001 must resolve the affected units, precision, locations, reservations and approval decisions before the production schema is finalized. HTTPS hosting, backup and retention ownership, release controls and restore acceptance are company decisions.
