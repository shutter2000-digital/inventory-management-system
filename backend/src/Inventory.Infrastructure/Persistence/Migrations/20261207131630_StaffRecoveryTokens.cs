using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StaffRecoveryTokens : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "recovery_tokens",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    purpose = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    issued_by = table.Column<Guid>(type: "uuid", nullable: false),
                    issued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_identity_recovery_tokens", x => x.id);
                    table.CheckConstraint("ck_identity_recovery_tokens_closed", "(consumed_at IS NULL OR revoked_at IS NULL) AND (consumed_at IS NULL OR consumed_at >= issued_at) AND (revoked_at IS NULL OR revoked_at >= issued_at)");
                    table.CheckConstraint("ck_identity_recovery_tokens_expiry", "expires_at > issued_at");
                    table.CheckConstraint("ck_identity_recovery_tokens_hash", "token_hash ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_identity_recovery_tokens_purpose", "purpose IN ('enrollment', 'reset')");
                    table.ForeignKey(
                        name: "fk_identity_recovery_tokens_issuer",
                        column: x => x.issued_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_identity_recovery_tokens_user",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_identity_recovery_tokens_issuer",
                schema: "identity",
                table: "recovery_tokens",
                column: "issued_by");

            migrationBuilder.CreateIndex(
                name: "ux_identity_recovery_tokens_hash",
                schema: "identity",
                table: "recovery_tokens",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_identity_recovery_tokens_open",
                schema: "identity",
                table: "recovery_tokens",
                column: "user_id",
                unique: true,
                filter: "consumed_at IS NULL AND revoked_at IS NULL");

            // The runtime records and closes links; it cannot delete them, reopen them or change their hash or expiry.
            migrationBuilder.Sql("""
                GRANT SELECT, INSERT ON TABLE identity.recovery_tokens TO ims_runtime;
                GRANT UPDATE (consumed_at, revoked_at) ON TABLE identity.recovery_tokens TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "recovery_tokens",
                schema: "identity");
        }
    }
}
