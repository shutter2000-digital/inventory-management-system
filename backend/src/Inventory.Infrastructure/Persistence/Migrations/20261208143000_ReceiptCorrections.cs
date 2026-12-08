using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208143000_ReceiptCorrections")]
public sealed class ReceiptCorrections : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE ims.stock_postings DROP CONSTRAINT ck_stock_postings_kind;
            ALTER TABLE ims.stock_postings ADD CONSTRAINT ck_stock_postings_kind
                CHECK (kind IN ('receipt', 'issue', 'in_stock_waste', 'opening', 'reusable_return', 'adjustment', 'receipt_correction'));
            ALTER TABLE ims.stock_movements DROP CONSTRAINT ck_stock_movements_quantity;
            ALTER TABLE ims.stock_movements ADD CONSTRAINT ck_stock_movements_quantity CHECK (
                quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6
                AND ((kind IN ('receipt', 'opening', 'reusable_return') AND quantity_delta > 0)
                OR (kind IN ('issue', 'in_stock_waste', 'receipt_correction') AND quantity_delta < 0)
                OR (kind = 'adjustment' AND quantity_delta <> 0)));

            CREATE TABLE ims.receipt_correction_requests (
                id uuid PRIMARY KEY,
                target_movement_id uuid NOT NULL REFERENCES ims.stock_movements(id),
                material_id uuid NOT NULL,
                base_unit_id uuid NOT NULL,
                quantity numeric NOT NULL CHECK (quantity > 0 AND quantity <= 999999999999.999999 AND scale(quantity) <= 6),
                on_hand numeric NOT NULL,
                reserved numeric NOT NULL CHECK (reserved >= 0 AND on_hand >= reserved),
                stock_version bigint NOT NULL,
                physical_version bigint NOT NULL CHECK (physical_version >= 0 AND stock_version >= physical_version),
                target_token text NOT NULL CHECK (target_token ~ '^[0-9a-f]{64}$'),
                requested_by uuid NOT NULL REFERENCES identity.users(id),
                requested_at timestamptz NOT NULL,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                delivery_evidence_reference text NOT NULL CHECK (length(btrim(delivery_evidence_reference)) BETWEEN 1 AND 128),
                reconciliation_reference text NOT NULL CHECK (length(btrim(reconciliation_reference)) BETWEEN 1 AND 128),
                FOREIGN KEY (material_id, base_unit_id) REFERENCES ims.materials(id, base_unit_id)
            );
            CREATE INDEX ix_receipt_corrections_target ON ims.receipt_correction_requests(target_movement_id);
            CREATE INDEX ix_receipt_corrections_queue ON ims.receipt_correction_requests(requested_at DESC, id DESC);
            CREATE INDEX ix_receipt_corrections_mine ON ims.receipt_correction_requests(requested_by, requested_at DESC, id DESC);

            CREATE TABLE ims.receipt_correction_decisions (
                request_id uuid PRIMARY KEY REFERENCES ims.receipt_correction_requests(id),
                actor_id uuid NOT NULL REFERENCES identity.users(id),
                recorded_at timestamptz NOT NULL,
                operation_receipt_id uuid NOT NULL UNIQUE REFERENCES control.operation_receipts(id),
                reason text NOT NULL CHECK (length(btrim(reason)) BETWEEN 1 AND 1000),
                posting_id uuid UNIQUE REFERENCES ims.stock_postings(id) DEFERRABLE INITIALLY DEFERRED,
                movement_id uuid UNIQUE REFERENCES ims.stock_movements(id) DEFERRABLE INITIALLY DEFERRED,
                CHECK ((posting_id IS NULL) = (movement_id IS NULL))
            );
            GRANT SELECT, INSERT ON ims.receipt_correction_requests, ims.receipt_correction_decisions TO ims_runtime;

            CREATE TRIGGER protect_receipt_correction_requests BEFORE UPDATE OR DELETE ON ims.receipt_correction_requests
                FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_ledger_history();
            CREATE TRIGGER protect_receipt_correction_decisions BEFORE UPDATE OR DELETE ON ims.receipt_correction_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.protect_stock_ledger_history();

            CREATE TRIGGER protect_receipt_correction_requests_truncate BEFORE TRUNCATE ON ims.receipt_correction_requests
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_ledger_history();
            CREATE TRIGGER protect_receipt_correction_decisions_truncate BEFORE TRUNCATE ON ims.receipt_correction_decisions
                FOR EACH STATEMENT EXECUTE FUNCTION ims.protect_stock_ledger_history();

            CREATE FUNCTION ims.require_receipt_correction_basis(req ims.receipt_correction_requests) RETURNS void
            LANGUAGE plpgsql SET search_path = pg_catalog AS $basis$
            BEGIN
                PERFORM 1 FROM ims.stock_positions AS position WHERE position.material_id = req.material_id FOR NO KEY UPDATE;
                IF NOT EXISTS (
                    SELECT 1 FROM ims.stock_movements AS original
                    JOIN ims.stock_postings AS source ON source.id = original.posting_id
                    JOIN control.operation_receipts AS receipt ON receipt.id = source.operation_receipt_id
                        AND receipt.action = 'PostStockReceipt' AND receipt.committed_at IS NOT NULL
                    JOIN ims.materials AS material ON material.id = original.material_id
                    JOIN ims.stock_positions AS position ON position.material_id = material.id
                    WHERE original.id = req.target_movement_id AND original.kind = 'receipt' AND source.kind = 'receipt'
                        AND original.material_id = req.material_id AND original.base_unit_id = req.base_unit_id
                        AND material.is_active AND material.base_unit_id = req.base_unit_id AND position.opening_established
                        AND EXISTS (SELECT 1 FROM ims.opening_establishments WHERE material_id = material.id)
                        AND position.version = req.stock_version AND position.physical_version = req.physical_version
                        AND position.on_hand = req.on_hand AND position.reserved = req.reserved
                        AND scale(req.quantity) <= material.allowed_decimal_places
                        AND req.quantity <= position.on_hand - position.reserved
                        AND req.quantity <= original.quantity_delta - COALESCE((
                            SELECT sum(previous.quantity)
                            FROM ims.receipt_correction_requests AS previous
                            JOIN ims.receipt_correction_decisions AS decided ON decided.request_id = previous.id
                            WHERE previous.target_movement_id = original.id AND decided.posting_id IS NOT NULL), 0)
                        AND NOT EXISTS (
                            SELECT 1 FROM ims.stock_movements AS later
                            WHERE later.material_id = original.material_id AND later.quantity_delta < 0
                              AND later.position_physical_version > original.position_physical_version
                              AND NOT EXISTS (
                                  SELECT 1 FROM ims.receipt_correction_decisions AS prior_effect
                                  JOIN ims.receipt_correction_requests AS prior_request ON prior_request.id = prior_effect.request_id
                                  WHERE prior_effect.movement_id = later.id AND prior_request.target_movement_id = original.id
                              )
                        )
                ) THEN
                    RAISE EXCEPTION 'A receipt correction requires the current eligible source and free stock' USING ERRCODE = '23514';
                END IF;
            END;
            $basis$;

            CREATE FUNCTION ims.check_receipt_correction_request() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $request$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts
                    WHERE id = NEW.operation_receipt_id AND action = 'CreateCorrectionRequest'
                        AND actor_id = NEW.requested_by AND created_at = NEW.requested_at AND committed_at IS NULL
                ) THEN
                    RAISE EXCEPTION 'A correction request requires its pending submission receipt' USING ERRCODE = '23514';
                END IF;
                PERFORM ims.require_receipt_correction_basis(NEW);
                RETURN NEW;
            END;
            $request$;
            CREATE TRIGGER check_receipt_correction_request BEFORE INSERT ON ims.receipt_correction_requests
                FOR EACH ROW EXECUTE FUNCTION ims.check_receipt_correction_request();

            CREATE FUNCTION ims.check_receipt_correction_decision() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $decision$
            DECLARE req ims.receipt_correction_requests;
            BEGIN
                SELECT * INTO req FROM ims.receipt_correction_requests WHERE id = NEW.request_id;
                IF req.id IS NULL OR req.requested_by = NEW.actor_id
                    OR NOT ims.stock_control_has_appointment(NEW.actor_id, 'controls.director.decide') OR NOT EXISTS (
                    SELECT 1 FROM control.operation_receipts
                    WHERE id = NEW.operation_receipt_id AND actor_id = NEW.actor_id AND created_at = NEW.recorded_at
                        AND committed_at IS NULL AND action = CASE WHEN NEW.posting_id IS NULL
                            THEN 'RejectCorrectionRequest' ELSE 'ApproveCorrectionRequest' END
                ) THEN
                    RAISE EXCEPTION 'A correction requires an independent decision and pending receipt' USING ERRCODE = '23514';
                END IF;
                IF NEW.posting_id IS NOT NULL THEN
                    PERFORM ims.require_receipt_correction_basis(req);
                END IF;
                RETURN NEW;
            END;
            $decision$;
            CREATE TRIGGER check_receipt_correction_decision BEFORE INSERT ON ims.receipt_correction_decisions
                FOR EACH ROW EXECUTE FUNCTION ims.check_receipt_correction_decision();

            CREATE FUNCTION ims.require_receipt_correction_effect() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $effect$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1 FROM ims.receipt_correction_decisions AS decision
                    JOIN ims.receipt_correction_requests AS req ON req.id = decision.request_id
                    JOIN ims.stock_movements AS movement ON movement.id = decision.movement_id AND movement.posting_id = NEW.id
                    JOIN ims.stock_positions AS position ON position.material_id = req.material_id
                    WHERE decision.posting_id = NEW.id AND decision.actor_id = NEW.actor_id
                        AND decision.operation_receipt_id = NEW.operation_receipt_id AND decision.recorded_at = NEW.recorded_at
                        AND movement.kind = 'receipt_correction' AND movement.material_id = req.material_id
                        AND movement.base_unit_id = req.base_unit_id AND movement.quantity_delta = -req.quantity
                        AND movement.line_no = 1 AND movement.position_physical_version = req.physical_version + 1
                        AND position.physical_version = req.physical_version + 1 AND position.version = req.stock_version + 1
                        AND position.on_hand = req.on_hand - req.quantity AND position.reserved = req.reserved
                        AND (SELECT count(*) FROM ims.stock_movements WHERE posting_id = NEW.id) = 1
                ) THEN
                    RAISE EXCEPTION 'A receipt correction posting requires one exact approved compensation' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $effect$;
            CREATE CONSTRAINT TRIGGER require_receipt_correction_effect AFTER INSERT ON ims.stock_postings
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.kind = 'receipt_correction')
                EXECUTE FUNCTION ims.require_receipt_correction_effect();

            CREATE FUNCTION ims.require_receipt_correction_posting() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog AS $posting$
            BEGIN
                IF NEW.posting_id IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM ims.stock_postings WHERE id = NEW.posting_id AND kind = 'receipt_correction'
                ) THEN
                    RAISE EXCEPTION 'An approved receipt correction needs its physical posting' USING ERRCODE = '23514';
                END IF;
                RETURN NULL;
            END;
            $posting$;
            CREATE CONSTRAINT TRIGGER require_receipt_correction_posting AFTER INSERT ON ims.receipt_correction_decisions
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION ims.require_receipt_correction_posting();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (SELECT 1 FROM ims.receipt_correction_requests) THEN
                    RAISE EXCEPTION 'Receipt correction history prevents downgrade';
                END IF;
            END;
            $guard$;
            DROP TRIGGER require_receipt_correction_effect ON ims.stock_postings;
            DROP TABLE ims.receipt_correction_decisions;
            DROP FUNCTION ims.require_receipt_correction_basis(ims.receipt_correction_requests);
            DROP TABLE ims.receipt_correction_requests;
            DROP FUNCTION ims.check_receipt_correction_request();
            DROP FUNCTION ims.check_receipt_correction_decision();
            DROP FUNCTION ims.require_receipt_correction_effect();
            DROP FUNCTION ims.require_receipt_correction_posting();

            ALTER TABLE ims.stock_postings DROP CONSTRAINT ck_stock_postings_kind;
            ALTER TABLE ims.stock_postings ADD CONSTRAINT ck_stock_postings_kind
                CHECK (kind IN ('receipt', 'issue', 'in_stock_waste', 'opening', 'reusable_return', 'adjustment'));
            ALTER TABLE ims.stock_movements DROP CONSTRAINT ck_stock_movements_quantity;
            ALTER TABLE ims.stock_movements ADD CONSTRAINT ck_stock_movements_quantity CHECK (
                quantity_delta BETWEEN -999999999999.999999 AND 999999999999.999999 AND scale(quantity_delta) <= 6
                AND ((kind IN ('receipt', 'opening', 'reusable_return') AND quantity_delta > 0)
                OR (kind IN ('issue', 'in_stock_waste') AND quantity_delta < 0)
                OR (kind = 'adjustment' AND quantity_delta <> 0)));
            """);
    }
}
