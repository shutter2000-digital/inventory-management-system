using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobDraftFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "jobs",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    external_reference = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    external_reference_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false, collation: "C"),
                    title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    current_requirement_revision = table.Column<long>(type: "bigint", nullable: false),
                    original_approved_revision = table.Column<long>(type: "bigint", nullable: true),
                    current_approved_revision = table.Column<long>(type: "bigint", nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_jobs", x => x.id);
                    table.CheckConstraint("ck_jobs_identity", "btrim(external_reference) <> '' AND btrim(external_reference_key) <> '' AND btrim(title) <> ''");
                    table.CheckConstraint("ck_jobs_lifecycle", "status IN ('draft', 'active', 'completed', 'cancelled')\nAND (original_approved_revision IS NULL) = (current_approved_revision IS NULL)\nAND (status <> 'draft' OR original_approved_revision IS NULL)\nAND (status NOT IN ('active', 'completed') OR original_approved_revision IS NOT NULL)");
                    table.CheckConstraint("ck_jobs_revisions", "version >= 0 AND current_requirement_revision > 0\nAND (original_approved_revision IS NULL OR\n    (original_approved_revision > 0 AND original_approved_revision <= current_approved_revision\n    AND current_approved_revision <= current_requirement_revision))");
                    table.ForeignKey(
                        name: "fk_jobs_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_jobs_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_requirement_revisions",
                schema: "ims",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    operation_receipt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    line_count = table.Column<int>(type: "integer", nullable: false),
                    approved_by = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_requirement_revisions", x => new { x.job_id, x.revision });
                    table.CheckConstraint("ck_job_requirement_revisions_evidence", "(approved_by IS NULL) = (approved_at IS NULL)\nAND (approved_at IS NULL OR approved_at >= created_at)\nAND (revision = 1 OR coalesce(btrim(reason), '') <> '')");
                    table.CheckConstraint("ck_job_requirement_revisions_number", "revision > 0 AND line_count BETWEEN 0 AND 100");
                    table.ForeignKey(
                        name: "fk_job_requirement_revisions_approved_by",
                        column: x => x.approved_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_requirement_revisions_created_by",
                        column: x => x.created_by,
                        principalSchema: "identity",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_requirement_revisions_jobs",
                        column: x => x.job_id,
                        principalSchema: "ims",
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_requirement_revisions_receipts",
                        column: x => x.operation_receipt_id,
                        principalSchema: "control",
                        principalTable: "operation_receipts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_requirements",
                schema: "ims",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    material_id = table.Column<Guid>(type: "uuid", nullable: false),
                    base_unit_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity_precision = table.Column<short>(type: "smallint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_requirements", x => x.id);
                    table.UniqueConstraint("ak_job_requirements_job_id_id", x => new { x.job_id, x.id });
                    table.CheckConstraint("ck_job_requirements_precision", "quantity_precision BETWEEN 0 AND 6");
                    table.ForeignKey(
                        name: "fk_job_requirements_jobs",
                        column: x => x.job_id,
                        principalSchema: "ims",
                        principalTable: "jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_requirements_materials",
                        column: x => x.material_id,
                        principalSchema: "ims",
                        principalTable: "materials",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_requirements_units_of_measure",
                        column: x => x.base_unit_id,
                        principalSchema: "ims",
                        principalTable: "units_of_measure",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_requirement_revision_lines",
                schema: "ims",
                columns: table => new
                {
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision = table.Column<long>(type: "bigint", nullable: false),
                    requirement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    required_quantity = table.Column<decimal>(type: "numeric", nullable: false),
                    requirement_version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_requirement_revision_lines", x => new { x.job_id, x.revision, x.requirement_id });
                    table.CheckConstraint("ck_job_requirement_lines_quantity", "required_quantity > 0 AND required_quantity <= 999999999999.999999 AND scale(required_quantity) <= 6");
                    table.CheckConstraint("ck_job_requirement_lines_version", "requirement_version BETWEEN 1 AND revision");
                    table.ForeignKey(
                        name: "fk_job_requirement_lines_identity",
                        columns: x => new { x.job_id, x.requirement_id },
                        principalSchema: "ims",
                        principalTable: "job_requirements",
                        principalColumns: new[] { "job_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_job_requirement_lines_revision",
                        columns: x => new { x.job_id, x.revision },
                        principalSchema: "ims",
                        principalTable: "job_requirement_revisions",
                        principalColumns: new[] { "job_id", "revision" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_job_requirement_revision_lines_job_id_requirement_id",
                schema: "ims",
                table: "job_requirement_revision_lines",
                columns: new[] { "job_id", "requirement_id" });

            migrationBuilder.CreateIndex(
                name: "IX_job_requirement_revisions_approved_by",
                schema: "ims",
                table: "job_requirement_revisions",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "IX_job_requirement_revisions_created_by",
                schema: "ims",
                table: "job_requirement_revisions",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ux_job_requirement_revisions_receipt",
                schema: "ims",
                table: "job_requirement_revisions",
                column: "operation_receipt_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_job_requirements_base_unit_id",
                schema: "ims",
                table: "job_requirements",
                column: "base_unit_id");

            migrationBuilder.CreateIndex(
                name: "IX_job_requirements_material_id",
                schema: "ims",
                table: "job_requirements",
                column: "material_id");

            migrationBuilder.CreateIndex(
                name: "ux_job_requirements_job_material",
                schema: "ims",
                table: "job_requirements",
                columns: new[] { "job_id", "material_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_jobs_created_by",
                schema: "ims",
                table: "jobs",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_updated_at",
                schema: "ims",
                table: "jobs",
                columns: new[] { "updated_at", "id" });

            migrationBuilder.CreateIndex(
                name: "IX_jobs_updated_by",
                schema: "ims",
                table: "jobs",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ux_jobs_external_reference_key",
                schema: "ims",
                table: "jobs",
                column: "external_reference_key",
                unique: true);

            migrationBuilder.Sql("""
                ALTER TABLE ims.jobs
                    ALTER COLUMN status SET DEFAULT 'draft',
                    ADD CONSTRAINT fk_jobs_current_requirement_revision
                        FOREIGN KEY (id, current_requirement_revision)
                        REFERENCES ims.job_requirement_revisions (job_id, revision) DEFERRABLE INITIALLY DEFERRED,
                    ADD CONSTRAINT fk_jobs_original_approved_revision
                        FOREIGN KEY (id, original_approved_revision)
                        REFERENCES ims.job_requirement_revisions (job_id, revision) DEFERRABLE INITIALLY DEFERRED,
                    ADD CONSTRAINT fk_jobs_current_approved_revision
                        FOREIGN KEY (id, current_approved_revision)
                        REFERENCES ims.job_requirement_revisions (job_id, revision) DEFERRABLE INITIALLY DEFERRED;

                ALTER TABLE ims.job_requirements ADD CONSTRAINT fk_job_requirements_material_unit
                    FOREIGN KEY (material_id, base_unit_id) REFERENCES ims.materials (id, base_unit_id) ON DELETE RESTRICT;

                CREATE FUNCTION ims.protect_job_identity() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        IF NEW.version <> 0 OR NEW.current_requirement_revision <> 1 OR NEW.status <> 'draft' THEN
                            RAISE EXCEPTION 'A new job must start with its first draft revision' USING ERRCODE = '23514';
                        END IF;
                    ELSIF ROW(NEW.id, NEW.external_reference, NEW.external_reference_key, NEW.title, NEW.created_by, NEW.created_at)
                        IS DISTINCT FROM ROW(OLD.id, OLD.external_reference, OLD.external_reference_key, OLD.title, OLD.created_by, OLD.created_at)
                        OR NEW.version <> OLD.version + 1
                        OR NEW.current_requirement_revision NOT BETWEEN OLD.current_requirement_revision AND OLD.current_requirement_revision + 1
                        OR (OLD.status = 'draft' AND NEW.status = 'draft' AND NEW.current_requirement_revision = OLD.current_requirement_revision)
                        OR (OLD.original_approved_revision IS NOT NULL AND NEW.original_approved_revision IS DISTINCT FROM OLD.original_approved_revision)
                        OR (OLD.current_approved_revision IS NOT NULL AND coalesce(NEW.current_approved_revision, 0) < OLD.current_approved_revision)
                    THEN
                        RAISE EXCEPTION 'Job identity, original approval and revision chronology are protected' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_job$;
                CREATE TRIGGER protect_job_identity BEFORE INSERT OR UPDATE ON ims.jobs
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_job_identity();

                CREATE FUNCTION ims.require_job_approval_evidence() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_approval$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM ims.jobs AS job
                        WHERE job.id = NEW.id AND job.original_approved_revision IS NOT NULL AND (
                            job.original_approved_revision IS DISTINCT FROM (
                                SELECT min(revision) FROM ims.job_requirement_revisions
                                WHERE job_id = job.id AND approved_by IS NOT NULL
                            )
                            OR NOT EXISTS (
                                SELECT 1 FROM ims.job_requirement_revisions AS revision
                                WHERE revision.job_id = job.id AND revision.revision = job.current_approved_revision
                                    AND revision.approved_by IS NOT NULL
                            )
                        )
                    ) THEN
                        RAISE EXCEPTION 'Approved job pointers must reference its first and current signed snapshots' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_job_approval$;
                CREATE CONSTRAINT TRIGGER require_job_approval_evidence AFTER INSERT OR UPDATE ON ims.jobs
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_job_approval_evidence();

                CREATE FUNCTION ims.check_job_requirement_basis() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_requirement_basis$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.materials AS material
                        WHERE material.id = NEW.material_id AND material.base_unit_id = NEW.base_unit_id
                            AND material.allowed_decimal_places = NEW.quantity_precision AND material.is_active
                    ) THEN
                        RAISE EXCEPTION 'A new requirement requires the active material quantity definition' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_requirement_basis$;
                CREATE TRIGGER check_job_requirement_basis BEFORE INSERT ON ims.job_requirements
                    FOR EACH ROW EXECUTE FUNCTION ims.check_job_requirement_basis();

                CREATE FUNCTION ims.require_job_identity_snapshot() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_requirement_identity$
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM ims.job_requirement_revision_lines
                        WHERE job_id = NEW.job_id AND requirement_id = NEW.id) THEN
                        RAISE EXCEPTION 'A requirement identity requires a snapshot line' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_requirement_identity$;
                CREATE CONSTRAINT TRIGGER require_job_identity_snapshot AFTER INSERT ON ims.job_requirements
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_job_identity_snapshot();

                CREATE FUNCTION ims.check_job_revision_claim() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_claim$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM control.operation_receipts
                        WHERE id = NEW.operation_receipt_id AND actor_id = NEW.created_by AND committed_at IS NULL
                            AND created_at = NEW.created_at
                            AND (current_user <> 'ims_runtime' OR action = CASE WHEN NEW.revision = 1
                                THEN 'CreateJobDraft' ELSE 'SetDraftJobRequirement' END)
                    ) THEN
                        RAISE EXCEPTION 'A job revision requires its pending business operation' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_job_claim$;
                CREATE TRIGGER check_job_revision_claim BEFORE INSERT ON ims.job_requirement_revisions
                    FOR EACH ROW EXECUTE FUNCTION ims.check_job_revision_claim();

                CREATE FUNCTION ims.check_job_revision_line() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_line$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM ims.job_requirement_revisions AS revision
                        JOIN control.operation_receipts AS receipt ON receipt.id = revision.operation_receipt_id
                        JOIN ims.job_requirements AS requirement ON requirement.id = NEW.requirement_id AND requirement.job_id = NEW.job_id
                        WHERE revision.job_id = NEW.job_id AND revision.revision = NEW.revision AND receipt.committed_at IS NULL
                            AND scale(NEW.required_quantity) <= requirement.quantity_precision
                            AND (NEW.requirement_version = NEW.revision OR EXISTS (
                                SELECT 1 FROM ims.job_requirement_revision_lines AS origin
                                WHERE origin.job_id = NEW.job_id AND origin.requirement_id = NEW.requirement_id
                                    AND origin.revision = NEW.requirement_version
                                    AND origin.requirement_version = origin.revision
                                    AND origin.required_quantity = NEW.required_quantity
                            ))
                    ) THEN
                        RAISE EXCEPTION 'Only a pending snapshot accepts exact lines for the same job' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_job_line$;
                CREATE TRIGGER check_job_revision_line BEFORE INSERT ON ims.job_requirement_revision_lines
                    FOR EACH ROW EXECUTE FUNCTION ims.check_job_revision_line();

                CREATE FUNCTION ims.require_complete_job_revision() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_snapshot$
                BEGIN
                    IF NEW.line_count <> (SELECT count(*) FROM ims.job_requirement_revision_lines
                            WHERE job_id = NEW.job_id AND revision = NEW.revision)
                        OR NOT EXISTS (
                            SELECT 1 FROM control.operation_receipts AS receipt JOIN ims.jobs AS job ON job.id = NEW.job_id
                            WHERE receipt.id = NEW.operation_receipt_id AND receipt.committed_at IS NOT NULL
                                AND receipt.result_metadata->>'targetId' = NEW.job_id::text
                                AND job.current_requirement_revision = NEW.revision
                                AND job.updated_by = NEW.created_by AND job.updated_at = NEW.created_at
                        )
                    THEN
                        RAISE EXCEPTION 'A job revision requires its complete lines, current pointer and committed outcome' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END;
                $ims_job_snapshot$;
                CREATE CONSTRAINT TRIGGER require_complete_job_revision AFTER INSERT ON ims.job_requirement_revisions
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_complete_job_revision();

                CREATE FUNCTION ims.protect_job_requirement_history() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_history$
                BEGIN
                    RAISE EXCEPTION 'Job requirement identities and snapshots are immutable' USING ERRCODE = '23514';
                END;
                $ims_job_history$;
                CREATE TRIGGER protect_job_requirement_identity BEFORE UPDATE OR DELETE ON ims.job_requirements
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_job_requirement_history();
                CREATE TRIGGER protect_job_requirement_revision BEFORE UPDATE OR DELETE ON ims.job_requirement_revisions
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_job_requirement_history();
                CREATE TRIGGER protect_job_requirement_line BEFORE UPDATE OR DELETE ON ims.job_requirement_revision_lines
                    FOR EACH ROW EXECUTE FUNCTION ims.protect_job_requirement_history();

                CREATE FUNCTION ims.protect_job_material_precision() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_precision$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.job_requirements WHERE material_id = OLD.id) THEN
                        RAISE EXCEPTION 'Job history protects material precision' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_job_precision$;
                CREATE TRIGGER protect_job_material_precision BEFORE UPDATE OF allowed_decimal_places ON ims.materials
                    FOR EACH ROW WHEN (OLD.allowed_decimal_places <> NEW.allowed_decimal_places)
                    EXECUTE FUNCTION ims.protect_job_material_precision();

                CREATE FUNCTION ims.protect_job_unit_meaning() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $ims_job_unit$
                BEGIN
                    IF EXISTS (SELECT 1 FROM ims.job_requirements WHERE base_unit_id = OLD.id) THEN
                        RAISE EXCEPTION 'Job history protects the base unit meaning' USING ERRCODE = '23514';
                    END IF;
                    RETURN NEW;
                END;
                $ims_job_unit$;
                CREATE TRIGGER protect_job_unit_meaning BEFORE UPDATE ON ims.units_of_measure
                    FOR EACH ROW WHEN (
                        ROW(OLD.code, OLD.name, OLD.symbol, OLD.max_decimal_places)
                        IS DISTINCT FROM ROW(NEW.code, NEW.name, NEW.symbol, NEW.max_decimal_places))
                    EXECUTE FUNCTION ims.protect_job_unit_meaning();

                GRANT SELECT ON ims.jobs, ims.job_requirements, ims.job_requirement_revisions, ims.job_requirement_revision_lines
                    TO ims_runtime;
                GRANT INSERT (id, external_reference, external_reference_key, title, version, current_requirement_revision,
                    created_by, created_at, updated_by, updated_at) ON ims.jobs TO ims_runtime;
                GRANT UPDATE (version, current_requirement_revision, updated_by, updated_at) ON ims.jobs TO ims_runtime;
                GRANT INSERT ON ims.job_requirements, ims.job_requirement_revision_lines TO ims_runtime;
                GRANT INSERT (job_id, revision, operation_receipt_id, created_by, created_at, reason, line_count)
                    ON ims.job_requirement_revisions TO ims_runtime;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER protect_job_unit_meaning ON ims.units_of_measure;
                DROP TRIGGER protect_job_material_precision ON ims.materials;
                ALTER TABLE ims.jobs DROP CONSTRAINT fk_jobs_current_requirement_revision,
                    DROP CONSTRAINT fk_jobs_original_approved_revision, DROP CONSTRAINT fk_jobs_current_approved_revision;
                """);

            migrationBuilder.DropTable(
                name: "job_requirement_revision_lines",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "job_requirements",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "job_requirement_revisions",
                schema: "ims");

            migrationBuilder.DropTable(
                name: "jobs",
                schema: "ims");

            migrationBuilder.Sql("""
                DROP FUNCTION ims.protect_job_identity(), ims.require_job_approval_evidence(), ims.check_job_requirement_basis(),
                    ims.require_job_identity_snapshot(), ims.check_job_revision_claim(), ims.check_job_revision_line(),
                    ims.require_complete_job_revision(), ims.protect_job_requirement_history(), ims.protect_job_material_precision(),
                    ims.protect_job_unit_meaning();
                """);
        }
    }
}
