using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuditReadViews : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_control_audit_events_scope_recorded",
                schema: "control",
                table: "audit_events",
                columns: new[] { "scope", "recorded_at", "id" });

            // The runtime role stays insert-only on control.audit_events. It reads each scope through its own
            // owner-defined view, which omits the scope and operation receipt columns. Granting only SELECT keeps
            // the automatically updatable views read-only for the runtime.
            migrationBuilder.Sql("""
                CREATE VIEW control.business_audit_events WITH (security_barrier = true) AS
                SELECT id, actor_id, action, target_type, target_id, recorded_at, reason, correlation_id,
                       before_data, after_data, related_refs
                FROM control.audit_events
                WHERE scope = 'business';

                CREATE VIEW control.security_audit_events WITH (security_barrier = true) AS
                SELECT id, actor_id, action, target_type, target_id, recorded_at, reason, correlation_id,
                       before_data, after_data, related_refs
                FROM control.audit_events
                WHERE scope = 'security';

                REVOKE ALL ON TABLE control.business_audit_events, control.security_audit_events FROM PUBLIC;
                GRANT SELECT ON TABLE control.business_audit_events, control.security_audit_events TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP VIEW control.security_audit_events;
                DROP VIEW control.business_audit_events;
                """);

            migrationBuilder.DropIndex(
                name: "ix_control_audit_events_scope_recorded",
                schema: "control",
                table: "audit_events");
        }
    }
}
