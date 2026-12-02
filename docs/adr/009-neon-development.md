# ADR-009 — Neon for host development

**Status** — Accepted as a development option. Production hosting remains open under SRS Q-11.

Use a dedicated Neon PostgreSQL project or branch for daily host development. It avoids running Docker and PostgreSQL on the workstation while preserving PostgreSQL behavior and EF migrations. Retain local Compose PostgreSQL for offline development, reproducible database tests, and independent CI. Keep the same-origin Docker option available with either database.

Use separate direct Neon connections with distinct runtime and migration roles. Normalize PostgreSQL URLs through validated URI parsing and the Npgsql connection builder. Require certificate and hostname verification for Neon. Use a small runtime pool and a non-pooled migration connection. Evaluate a pooled Neon endpoint separately after exercising the planned transaction and advisory lock behavior.

The PowerShell launcher isolates project processes, starts host watchers or the matching Compose project, and waits for readiness. Operators request migration explicitly. Bootstrap is a separate command. Use synthetic data and keep development branch credentials and local environment files private.
