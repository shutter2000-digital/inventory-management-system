using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ControlledStockDispositions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_issue_dispositions_kind",
                schema: "ims",
                table: "issue_dispositions");

            migrationBuilder.AddColumn<Guid>(
                name: "write_off_request_id",
                schema: "ims",
                table: "stock_postings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "return_movement_id",
                schema: "ims",
                table: "issue_dispositions",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "waste_request_id",
                schema: "ims",
                table: "issue_dispositions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "post_issue_waste_requests",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_precision = table.Column<short>(type: "smallint", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supersedes_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    evidence_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    evidence_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    issue_movement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requirement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_version = table.Column<long>(type: "bigint", nullable: false),
                    source_token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    issued_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    returned_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    waste_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    verification_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_post_issue_waste_requests", x => x.id);
                    table.CheckConstraint("ck_post_issue_waste_basis", "job_version >= 0 AND issued_quantity > 0 AND returned_quantity >= 0 AND waste_quantity >= 0 AND quantity <= issued_quantity - returned_quantity - waste_quantity AND source_token ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_post_issue_waste_request_evidence", "evidence_kind = 'inspection' AND btrim(evidence_reference) <> '' AND reason !~ '^[[:space:][:punct:]]*$'");
                    table.CheckConstraint("ck_post_issue_waste_request_quantity", "quantity_precision BETWEEN 0 AND 6 AND quantity > 0 AND quantity <= 999999999999.999999 AND scale(quantity) <= quantity_precision");
                    table.CheckConstraint("ck_post_issue_waste_request_state", "(status = 'pending' AND version = 0) OR (status IN ('posted', 'rejected') AND version = 1)");
                    table.CheckConstraint("ck_post_issue_waste_verification", "verification_note !~ '^[[:space:][:punct:]]*$'");
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_job_requirements_requirement_id",
                        column: x => x.requirement_id,
                        principalSchema: "ims",
                        principalTable: "job_requirements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "ims",
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_materials_material_id",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_operation_receipts_request_operat~",
                        column: x => x.request_operation_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_post_issue_waste_requests_superse~",
                        column: x => x.supersedes_request_id,
                        principalSchema: "ims",
                        principalTable: "post_issue_waste_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_stock_movements_issue_movement_id",
                        column: x => x.issue_movement_id,
                        principalSchema: "ims",
                        principalTable: "stock_movements",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_units_of_measure_base_unit_id",
                        column: x => x.base_unit_id,
                        principalSchema: "ims",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_requests_users_requested_by",
                        column: x => x.requested_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_control_appointments",
                schema: "identity",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permission_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    authority_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    appointed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revocation_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_control_appointments", x => x.id);
                    table.CheckConstraint("ck_stock_control_appointments_capability", "permission_key IN ('stock.writeoff.request', 'stock.postissuewaste.request', 'controls.director.decide')");
                    table.CheckConstraint("ck_stock_control_appointments_evidence", "btrim(authority_reference) <> '' AND ((revoked_at IS NULL AND revocation_reference IS NULL) OR (revoked_at IS NOT NULL AND revoked_at >= appointed_at AND coalesce(btrim(revocation_reference), '') <> ''))");
                    table.ForeignKey(
                        name: "FK_stock_control_appointments_permissions_permission_key",
                        column: x => x.permission_key,
                        principalSchema: "identity",
                        principalTable: "permissions",
                        principalColumn: "key",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_control_appointments_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_write_off_requests",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_precision = table.Column<short>(type: "smallint", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    supersedes_request_id = table.Column<Guid>(type: "uuid", nullable: true),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    evidence_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    evidence_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    reviewed_on_hand = table.Column<decimal>(type: "numeric", nullable: false),
                    reviewed_reserved = table.Column<decimal>(type: "numeric", nullable: false),
                    stock_version = table.Column<long>(type: "bigint", nullable: false),
                    physical_version = table.Column<long>(type: "bigint", nullable: false),
                    inspection_note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_write_off_requests", x => x.id);
                    table.CheckConstraint("ck_write_off_basis", "stock_version >= physical_version AND physical_version >= 0 AND reviewed_on_hand >= reviewed_reserved AND reviewed_reserved >= 0 AND quantity <= reviewed_on_hand");
                    table.CheckConstraint("ck_write_off_inspection", "inspection_note !~ '^[[:space:][:punct:]]*$'");
                    table.CheckConstraint("ck_write_off_request_evidence", "evidence_kind = 'inspection' AND btrim(evidence_reference) <> '' AND reason !~ '^[[:space:][:punct:]]*$'");
                    table.CheckConstraint("ck_write_off_request_quantity", "quantity_precision BETWEEN 0 AND 6 AND quantity > 0 AND quantity <= 999999999999.999999 AND scale(quantity) <= quantity_precision");
                    table.CheckConstraint("ck_write_off_request_state", "(status = 'pending' AND version = 0) OR (status IN ('posted', 'rejected') AND version = 1)");
                    table.ForeignKey(
                        name: "FK_stock_write_off_requests_materials_material_id",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_write_off_requests_operation_receipts_request_operati~",
                        column: x => x.request_operation_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_write_off_requests_stock_write_off_requests_supersede~",
                        column: x => x.supersedes_request_id,
                        principalSchema: "ims",
                        principalTable: "stock_write_off_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_write_off_requests_units_of_measure_base_unit_id",
                        column: x => x.base_unit_id,
                        principalSchema: "ims",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_write_off_requests_users_requested_by",
                        column: x => x.requested_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "post_issue_waste_decisions",
                schema: "ims",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    review_token_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    resulting_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_post_issue_waste_decisions", x => x.request_id);
                    table.CheckConstraint("ck_post_issue_waste_decision", "resulting_version = 1 AND reason !~ '^[[:space:][:punct:]]*$' AND ((outcome = 'posted' AND review_token_digest IS NOT NULL AND review_token_digest ~ '^[0-9a-f]{64}$') OR (outcome = 'rejected' AND review_token_digest IS NULL))");
                    table.ForeignKey(
                        name: "FK_post_issue_waste_decisions_operation_receipts_operation_rec~",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_decisions_post_issue_waste_requests_reques~",
                        column: x => x.request_id,
                        principalSchema: "ims",
                        principalTable: "post_issue_waste_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_post_issue_waste_decisions_users_decided_by",
                        column: x => x.decided_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_write_off_decisions",
                schema: "ims",
                columns: table => new
                {
                    request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by = table.Column<Guid>(type: "uuid", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    review_token_digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    resulting_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_write_off_decisions", x => x.request_id);
                    table.CheckConstraint("ck_write_off_decision", "resulting_version = 1 AND reason !~ '^[[:space:][:punct:]]*$' AND ((outcome = 'posted' AND review_token_digest IS NOT NULL AND review_token_digest ~ '^[0-9a-f]{64}$') OR (outcome = 'rejected' AND review_token_digest IS NULL))");
                    table.ForeignKey(
                        name: "FK_stock_write_off_decisions_operation_receipts_operation_rece~",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_write_off_decisions_stock_write_off_requests_request_~",
                        column: x => x.request_id,
                        principalSchema: "ims",
                        principalTable: "stock_write_off_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_stock_write_off_decisions_users_decided_by",
                        column: x => x.decided_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                schema: "identity",
                table: "permissions",
                columns: new[] { "key", "description" },
                values: new object[,]
                {
                    { "controls.director.decide", "Exercise an explicit Director appointment with the required decision and resource scope" },
                    { "stock.postissuewaste.request", "Submit verified post-issue waste requests within stock and job scope" },
                    { "stock.writeoff.request", "Submit verified in-stock write-off requests within standard stock scope" }
                });

            migrationBuilder.CreateIndex(
                name: "ux_stock_postings_write_off_request",
                schema: "ims",
                table: "stock_postings",
                column: "write_off_request_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_postings_write_off",
                schema: "ims",
                table: "stock_postings",
                sql: "write_off_request_id IS NULL OR kind = 'in_stock_waste'");

            migrationBuilder.CreateIndex(
                name: "ux_issue_dispositions_waste_request",
                schema: "ims",
                table: "issue_dispositions",
                column: "waste_request_id",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_dispositions_kind",
                schema: "ims",
                table: "issue_dispositions",
                sql: "(kind = 'reusable_return' AND return_movement_id IS NOT NULL AND waste_request_id IS NULL) OR (kind = 'post_issue_waste' AND return_movement_id IS NULL AND waste_request_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_decisions_decided_by",
                schema: "ims",
                table: "post_issue_waste_decisions",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_decisions_operation_receipt_id",
                schema: "ims",
                table: "post_issue_waste_decisions",
                column: "operation_receipt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_base_unit_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                column: "base_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_issue_movement_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                column: "issue_movement_id");

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_job_id_status",
                schema: "ims",
                table: "post_issue_waste_requests",
                columns: new[] { "job_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_material_id_status",
                schema: "ims",
                table: "post_issue_waste_requests",
                columns: new[] { "material_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_request_operation_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                column: "request_operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_requested_by_requested_at_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                columns: new[] { "requested_by", "requested_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_requirement_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                column: "requirement_id");

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_status_requested_at_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                columns: new[] { "status", "requested_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_post_issue_waste_requests_supersedes_request_id",
                schema: "ims",
                table: "post_issue_waste_requests",
                column: "supersedes_request_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stock_control_appointments_permission_key",
                schema: "identity",
                table: "stock_control_appointments",
                column: "permission_key");

            migrationBuilder.CreateIndex(
                name: "ux_stock_control_appointments_active",
                schema: "identity",
                table: "stock_control_appointments",
                columns: new[] { "user_id", "permission_key" },
                unique: true,
                filter: "revoked_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_decisions_decided_by",
                schema: "ims",
                table: "stock_write_off_decisions",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_decisions_operation_receipt_id",
                schema: "ims",
                table: "stock_write_off_decisions",
                column: "operation_receipt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_requests_base_unit_id",
                schema: "ims",
                table: "stock_write_off_requests",
                column: "base_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_requests_material_id_status",
                schema: "ims",
                table: "stock_write_off_requests",
                columns: new[] { "material_id", "status" });

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_requests_request_operation_id",
                schema: "ims",
                table: "stock_write_off_requests",
                column: "request_operation_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_requests_requested_by_requested_at_id",
                schema: "ims",
                table: "stock_write_off_requests",
                columns: new[] { "requested_by", "requested_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_requests_status_requested_at_id",
                schema: "ims",
                table: "stock_write_off_requests",
                columns: new[] { "status", "requested_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_stock_write_off_requests_supersedes_request_id",
                schema: "ims",
                table: "stock_write_off_requests",
                column: "supersedes_request_id",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_issue_dispositions_waste_request",
                schema: "ims",
                table: "issue_dispositions",
                column: "waste_request_id",
                principalSchema: "ims",
                principalTable: "post_issue_waste_requests",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_postings_write_off_request",
                schema: "ims",
                table: "stock_postings",
                column: "write_off_request_id",
                principalSchema: "ims",
                principalTable: "stock_write_off_requests",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(RequestAndDecisionGuards);
            migrationBuilder.Sql(EffectGuards);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(RemoveControlGuards);

            migrationBuilder.DropForeignKey(
                name: "fk_issue_dispositions_waste_request",
                schema: "ims",
                table: "issue_dispositions");

            migrationBuilder.DropForeignKey(
                name: "fk_stock_postings_write_off_request",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropTable(
                name: "post_issue_waste_decisions",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "stock_control_appointments",
                schema: "identity");

            migrationBuilder.DropTable(
                name: "stock_write_off_decisions",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "post_issue_waste_requests",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "stock_write_off_requests",
                schema: "ims");

            migrationBuilder.DropIndex(
                name: "ux_stock_postings_write_off_request",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_postings_write_off",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropIndex(
                name: "ux_issue_dispositions_waste_request",
                schema: "ims",
                table: "issue_dispositions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_issue_dispositions_kind",
                schema: "ims",
                table: "issue_dispositions");

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "permissions",
                keyColumn: "key",
                keyValue: "controls.director.decide");

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "permissions",
                keyColumn: "key",
                keyValue: "stock.postissuewaste.request");

            migrationBuilder.DeleteData(
                schema: "identity",
                table: "permissions",
                keyColumn: "key",
                keyValue: "stock.writeoff.request");

            migrationBuilder.DropColumn(
                name: "write_off_request_id",
                schema: "ims",
                table: "stock_postings");

            migrationBuilder.DropColumn(
                name: "waste_request_id",
                schema: "ims",
                table: "issue_dispositions");

            migrationBuilder.AlterColumn<Guid>(
                name: "return_movement_id",
                schema: "ims",
                table: "issue_dispositions",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_issue_dispositions_kind",
                schema: "ims",
                table: "issue_dispositions",
                sql: "kind = 'reusable_return'");
        }
    }
}
