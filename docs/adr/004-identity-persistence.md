# ADR-004 — Persisted staff identity and initial provisioning

**Status** — Implemented for IMS-006. Account ownership and recovery decisions remain open. IMS-007 and IMS-008 govern session and permission behavior.

Use ASP.NET Core Identity with UUID staff and role keys in the shared InventoryDbContext. Keep named accounts, password hashes, framework stamps and lockout metadata, active status, authorization version, mandatory password change, and UTC timestamps in the `identity` schema. Email and phone remain optional. Seed the five predefined role codes with stable IDs. [ADR-011](011-authorization-foundation.md) defines their permission mappings.

Provision the first administrator by explicit operator command with temporary credentials from protected configuration. A PostgreSQL transaction serializes provisioning requests with a transaction-scoped advisory lock and commits the account, its sole `SYSTEM_ADMIN` membership, and a singleton marker together. The marker records account UUID and UTC time. A repeat for the same account is a read-only success. Existing users or administrator assignments require separate recovery or administration procedures.

The IMS-006 runtime grant covers reads, user inserts and updates, and the inserts used by bootstrap. Claims, tokens, external login tables, and their sequences receive no runtime grants in this scope. [ADR-010](010-staff-authentication.md) defines how IMS-007 uses account state and how it grants access to sessions and security events.
