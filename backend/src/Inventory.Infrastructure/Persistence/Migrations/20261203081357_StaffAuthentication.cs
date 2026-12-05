using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StaffAuthentication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "control");

            migrationBuilder.CreateTable(
                name: "audit_events",
                schema: "control",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                    scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    action = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    target_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_control_audit_events", x => x.id);
                    table.CheckConstraint("ck_control_audit_events_scope", "scope = 'security' OR (scope = 'business' AND actor_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_control_audit_events_actor",
                        column: x => x.actor_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "sessions",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ticket_key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    authorization_version = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    idle_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    absolute_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_sessions", x => x.id);
                    table.CheckConstraint("ck_identity_sessions_authorization_version", "authorization_version >= 1");
                    table.CheckConstraint("ck_identity_sessions_expiry", "created_at <= last_seen_at AND last_seen_at < idle_expires_at AND idle_expires_at <= absolute_expires_at");
                    table.CheckConstraint("ck_identity_sessions_revocation", "(revoked_at IS NULL) = (revoked_reason IS NULL) AND (revoked_at IS NULL OR revoked_at >= created_at)");
                    table.CheckConstraint("ck_identity_sessions_ticket_key_hash", "ticket_key_hash ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_identity_sessions_users",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_audit_events_actor_id",
                schema: "control",
                table: "audit_events",
                column: "actor_id");

            migrationBuilder.CreateIndex(
                name: "ix_control_audit_events_recorded",
                schema: "control",
                table: "audit_events",
                column: "recorded_at");

            migrationBuilder.CreateIndex(
                name: "ix_identity_sessions_absolute_expiry",
                schema: "identity",
                table: "sessions",
                column: "absolute_expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_identity_sessions_idle_expiry",
                schema: "identity",
                table: "sessions",
                column: "idle_expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_identity_sessions_user_revocation",
                schema: "identity",
                table: "sessions",
                columns: new[] { "user_id", "revoked_at" });

            migrationBuilder.CreateIndex(
                name: "ux_identity_sessions_ticket_key_hash",
                schema: "identity",
                table: "sessions",
                column: "ticket_key_hash",
                unique: true);

            migrationBuilder.Sql("""
                GRANT SELECT, INSERT ON TABLE identity.sessions TO ims_runtime;
                GRANT UPDATE (last_seen_at, idle_expires_at, revoked_at, revoked_reason)
                    ON TABLE identity.sessions TO ims_runtime;
                GRANT USAGE ON SCHEMA control TO ims_runtime;
                GRANT INSERT ON TABLE control.audit_events TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("REVOKE USAGE ON SCHEMA control FROM ims_runtime;");

            migrationBuilder.DropTable(
                name: "audit_events",
                schema: "control");

            migrationBuilder.DropTable(
                name: "sessions",
                schema: "identity");
        }
    }
}
