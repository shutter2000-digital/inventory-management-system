using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorizationFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "after_data",
                schema: "control",
                table: "audit_events",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "before_data",
                schema: "control",
                table: "audit_events",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "correlation_id",
                schema: "control",
                table: "audit_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "related_refs",
                schema: "control",
                table: "audit_events",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "permissions",
                schema: "identity",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_permissions", x => x.key);
                    table.CheckConstraint("ck_identity_permissions_description", "btrim(description) <> ''");
                    table.CheckConstraint("ck_identity_permissions_key", "key ~ '^[a-z][a-z0-9]*([.][a-z][a-z0-9]*)+$'");
                });

            migrationBuilder.CreateTable(
                name: "role_permissions",
                schema: "identity",
                columns: table => new
                {
                    role_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_role_permissions", x => new { x.role_id, x.permission_key });
                    table.ForeignKey(
                        name: "fk_identity_role_permissions_permissions",
                        column: x => x.permission_key,
                        principalSchema: "identity",
                        principalTable: "permissions",
                        principalColumn: "key",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_identity_role_permissions_roles",
                        column: x => x.role_id,
                        principalSchema: "identity",
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                schema: "identity",
                table: "permissions",
                columns: new[] { "key", "description" },
                values: new object[,]
                {
                    { "adjustments.approve", "Approve/reject another user's adjustment request" },
                    { "adjustments.read", "View requests, approval status and posted references" },
                    { "adjustments.request", "Submit adjustment with reason and current evidence" },
                    { "audit.business.read", "Review business audit events and relevant metadata" },
                    { "audit.security.read", "Review account, role and authentication-related audit records" },
                    { "catalogue.configure", "Manage approved categories and units (FR-ADM-01)" },
                    { "counts.read", "View counts and discrepancy records" },
                    { "counts.record", "Record a physical observation" },
                    { "jobs.activate", "Activate authorized draft job" },
                    { "jobs.close", "Complete or cancel a job and release outstanding reservations" },
                    { "jobs.create", "Create draft job" },
                    { "jobs.exception.approve", "Authorize documented requirement/closure exceptions" },
                    { "jobs.read", "View job records and material requirements/readiness" },
                    { "jobs.release", "Release remaining job reservation" },
                    { "jobs.reserve", "Allocate available stock to active job" },
                    { "jobs.update", "Update permitted job details and material requirements" },
                    { "materials.archive", "Archive eligible materials subject to FR-MAT-04" },
                    { "materials.create", "Create materials" },
                    { "materials.read", "View material catalogue; limited fields for O" },
                    { "materials.update", "Update permitted master data, precision and thresholds subject to BR-07/12" },
                    { "opening.approve", "Approve and commit signed-off opening baseline" },
                    { "opening.prepare", "Prepare validated opening baseline/manual entry" },
                    { "reports.export", "Export authorized report scope, if SRS FR-RPT-04 implemented" },
                    { "reports.read", "View dashboard and standard inventory reports" },
                    { "stock.balance.read", "View on-hand, reserved, available and low-stock status" },
                    { "stock.correction.approve", "Approve and post a valid compensating correction requested by another user" },
                    { "stock.correction.request", "Propose compensating correction of a posted record" },
                    { "stock.issue.post", "Post reserved/unreserved issue, including approved non-job purpose" },
                    { "stock.movements.read", "View full movement history and supporting references" },
                    { "stock.receipt.post", "Post verified receipt" },
                    { "stock.return.post", "Post verified reusable return linked to original issue" },
                    { "stock.waste.post", "Record in-stock damage or post-issue waste" },
                    { "suppliers.archive", "Archive suppliers while retaining historical references" },
                    { "suppliers.create", "Create supplier records" },
                    { "suppliers.read", "View supplier records and approved contact details" },
                    { "suppliers.update", "Update supplier details" },
                    { "users.create", "Create a named account" },
                    { "users.password.reset", "Initiate controlled password recovery" },
                    { "users.read", "View account administration metadata" },
                    { "users.roles.assign", "Assign/revoke approved predefined roles" },
                    { "users.status.manage", "Activate/deactivate accounts" }
                });

            migrationBuilder.InsertData(
                schema: "identity",
                table: "role_permissions",
                columns: new[] { "permission_key", "role_id" },
                values: new object[,]
                {
                    { "adjustments.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "counts.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "jobs.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "materials.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "reports.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "stock.balance.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "stock.movements.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "suppliers.read", new Guid("6a8b48df-e184-42d9-88a7-ac78024341b9") },
                    { "adjustments.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "adjustments.request", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "catalogue.configure", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "counts.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "counts.record", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.activate", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.close", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.create", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.release", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.reserve", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "jobs.update", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "materials.archive", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "materials.create", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "materials.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "materials.update", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "opening.prepare", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "reports.export", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "reports.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.balance.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.correction.request", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.issue.post", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.movements.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.receipt.post", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.return.post", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "stock.waste.post", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "suppliers.archive", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "suppliers.create", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "suppliers.read", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "suppliers.update", new Guid("77fd659b-262b-4016-bf65-deb06914e4a6") },
                    { "audit.security.read", new Guid("9b02c30f-a1a8-4a8a-a777-a5094d245716") },
                    { "users.create", new Guid("9b02c30f-a1a8-4a8a-a777-a5094d245716") },
                    { "users.password.reset", new Guid("9b02c30f-a1a8-4a8a-a777-a5094d245716") },
                    { "users.read", new Guid("9b02c30f-a1a8-4a8a-a777-a5094d245716") },
                    { "users.roles.assign", new Guid("9b02c30f-a1a8-4a8a-a777-a5094d245716") },
                    { "users.status.manage", new Guid("9b02c30f-a1a8-4a8a-a777-a5094d245716") },
                    { "adjustments.approve", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "adjustments.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "adjustments.request", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "audit.business.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "catalogue.configure", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "counts.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "counts.record", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.activate", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.close", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.create", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.exception.approve", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.release", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.reserve", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "jobs.update", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "materials.archive", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "materials.create", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "materials.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "materials.update", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "opening.approve", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "opening.prepare", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "reports.export", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "reports.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.balance.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.correction.approve", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.correction.request", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.issue.post", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.movements.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.receipt.post", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.return.post", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "stock.waste.post", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "suppliers.archive", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "suppliers.create", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "suppliers.read", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "suppliers.update", new Guid("fa5f798e-2673-4d3e-b848-306c43af5d87") },
                    { "materials.read", new Guid("fbb90953-b0b6-47db-af62-e2285be1b29f") },
                    { "stock.balance.read", new Guid("fbb90953-b0b6-47db-af62-e2285be1b29f") }
                });

            migrationBuilder.CreateIndex(
                name: "ix_identity_role_permissions_permission_key",
                schema: "identity",
                table: "role_permissions",
                column: "permission_key");

            migrationBuilder.Sql("""
                REVOKE ALL ON TABLE identity.permissions, identity.role_permissions FROM PUBLIC;
                DO $grants$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = 'ims_runtime') THEN
                        REVOKE ALL ON TABLE identity.permissions, identity.role_permissions FROM ims_runtime;
                        GRANT SELECT ON TABLE identity.permissions, identity.role_permissions TO ims_runtime;
                        GRANT DELETE ON TABLE identity.user_roles TO ims_runtime;
                    END IF;
                END
                $grants$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $grants$
                BEGIN
                    IF EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = 'ims_runtime') THEN
                        REVOKE DELETE ON TABLE identity.user_roles FROM ims_runtime;
                    END IF;
                END
                $grants$;
                """);

            migrationBuilder.DropTable(
                name: "role_permissions",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "permissions",
                schema: "identity");

            migrationBuilder.DropColumn(
                name: "after_data",
                schema: "control",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "before_data",
                schema: "control",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "correlation_id",
                schema: "control",
                table: "audit_events");

            migrationBuilder.DropColumn(
                name: "related_refs",
                schema: "control",
                table: "audit_events");
        }
    }
}
