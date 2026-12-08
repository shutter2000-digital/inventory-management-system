using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InventoryDbContext))]
[Migration("20261208120000_StaffAccountReceipts")]
public sealed class StaffAccountReceipts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(ReceiptGuard("""
            AND ((receipt.action IN ('CreateStaffAccount', 'SetStaffAccountStatus', 'ApplyDemoStaffRoles')
                  AND event.scope = 'security' AND event.target_type = 'staff_account')
              OR (receipt.action NOT IN ('CreateStaffAccount', 'SetStaffAccountStatus', 'ApplyDemoStaffRoles')
                  AND event.scope = 'business'))
            """));
        migrationBuilder.Sql("""
            CREATE TRIGGER link_pending_staff_security_audit BEFORE INSERT ON control.audit_events
                FOR EACH ROW WHEN (NEW.scope = 'security' AND NEW.operation_receipt_id IS NOT NULL)
                EXECUTE FUNCTION control.link_pending_business_audit();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $ims_staff_receipt_downgrade$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM control.operation_receipts WHERE action IN
                        ('CreateStaffAccount', 'SetStaffAccountStatus', 'ApplyDemoStaffRoles')
                ) THEN
                    RAISE EXCEPTION 'Cannot downgrade across committed staff account receipts';
                END IF;
            END;
            $ims_staff_receipt_downgrade$;
            DROP TRIGGER link_pending_staff_security_audit ON control.audit_events;
            """);
        migrationBuilder.Sql(ReceiptGuard("AND event.scope = 'business'"));
    }

    private static string ReceiptGuard(string scopePredicate) => $$"""
        CREATE OR REPLACE FUNCTION control.require_committed_operation_receipt() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $ims_receipt$
        BEGIN
            IF NOT EXISTS (
                SELECT 1 FROM control.operation_receipts AS receipt
                JOIN control.audit_events AS event ON event.operation_receipt_id = receipt.id
                    AND event.actor_id = receipt.actor_id AND event.action = receipt.action
                    {{scopePredicate}}
                WHERE receipt.id = NEW.id AND receipt.committed_at IS NOT NULL
                    AND jsonb_typeof(receipt.result_metadata->'status') = 'number'
                    AND receipt.result_metadata->>'status' ~ '^2[0-9]{2}$'
                    AND receipt.result_metadata ? 'body'
                    AND receipt.result_metadata->>'targetId' = event.target_id
            ) THEN
                RAISE EXCEPTION 'A completed operation requires its outcome and matching audit' USING ERRCODE = '23514';
            END IF;
            RETURN NULL;
        END;
        $ims_receipt$;
        REVOKE EXECUTE ON FUNCTION control.require_committed_operation_receipt() FROM PUBLIC;
        """;
}
