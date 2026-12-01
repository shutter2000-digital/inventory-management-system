using Microsoft.EntityFrameworkCore.Migrations;

namespace Inventory.Infrastructure.Persistence.Migrations;

public partial class FoundationSchemas : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema("ims");
        migrationBuilder.EnsureSchema("identity");
        migrationBuilder.EnsureSchema("control");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP SCHEMA control;");
        migrationBuilder.Sql("DROP SCHEMA identity;");
        migrationBuilder.Sql("DROP SCHEMA ims;");
    }
}
