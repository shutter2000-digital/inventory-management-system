using Inventory.Domain.Catalogue;
using Inventory.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Catalogue;

internal sealed class CatalogueConfiguration :
    IEntityTypeConfiguration<MaterialCategory>,
    IEntityTypeConfiguration<UnitOfMeasure>,
    IEntityTypeConfiguration<Material>,
    IEntityTypeConfiguration<Supplier>,
    IEntityTypeConfiguration<StockPosition>
{
    private const string MaximumQuantity = "999999999999.999999";

    public void Configure(EntityTypeBuilder<MaterialCategory> map)
    {
        Entry(map, "material_categories");
        map.Property(row => row.NameKey).HasColumnName("name_key").HasMaxLength(CatalogueText.NameLength).UseCollation("C");
        map.HasIndex(row => row.NameKey).IsUnique().HasDatabaseName("ux_material_categories_name_key");
    }

    public void Configure(EntityTypeBuilder<UnitOfMeasure> map)
    {
        Entry(map, "units_of_measure", table =>
        {
            table.HasCheckConstraint("ck_units_of_measure_precision", "max_decimal_places BETWEEN 0 AND 6");
            table.HasCheckConstraint("ck_units_of_measure_symbol", "btrim(symbol) <> '' AND btrim(symbol_key) <> ''");
        });
        map.Property(row => row.Symbol).HasColumnName("symbol").HasMaxLength(CatalogueText.SymbolLength);
        map.Property(row => row.SymbolKey).HasColumnName("symbol_key").HasMaxLength(CatalogueText.SymbolLength).UseCollation("C");
        map.Property(row => row.MaxDecimalPlaces).HasColumnName("max_decimal_places");
        map.HasIndex(row => row.SymbolKey).IsUnique().HasDatabaseName("ux_units_of_measure_symbol_key");
    }

    public void Configure(EntityTypeBuilder<Material> map)
    {
        Entry(map, "materials", table =>
        {
            table.HasCheckConstraint("ck_materials_precision", "allowed_decimal_places BETWEEN 0 AND 6");
            table.HasCheckConstraint("ck_materials_low_stock_threshold",
                $"low_stock_threshold BETWEEN 0 AND {MaximumQuantity} AND scale(low_stock_threshold) <= allowed_decimal_places");
        });
        map.Property(row => row.CategoryId).HasColumnName("category_id");
        map.Property(row => row.BaseUnitId).HasColumnName("base_unit_id");
        map.Property(row => row.AllowedDecimalPlaces).HasColumnName("allowed_decimal_places");
        map.Property(row => row.LowStockThreshold).HasColumnName("low_stock_threshold").HasColumnType("numeric");
        map.Property(row => row.Notes).HasColumnName("notes").HasMaxLength(CatalogueText.NotesLength);
        map.HasOne<MaterialCategory>().WithMany().HasForeignKey(row => row.CategoryId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_materials_material_categories");
        map.HasOne<UnitOfMeasure>().WithMany().HasForeignKey(row => row.BaseUnitId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_materials_units_of_measure");
        map.HasIndex(row => new { row.Id, row.BaseUnitId }).IsUnique().HasDatabaseName("ux_materials_id_base_unit");
        map.HasIndex(row => new { row.CategoryId, row.IsActive, row.Name }).HasDatabaseName("ix_materials_category_active_name");
        map.HasIndex(row => new { row.BaseUnitId, row.IsActive }).HasDatabaseName("ix_materials_unit_active");
    }

    public void Configure(EntityTypeBuilder<Supplier> map)
    {
        Entry(map, "suppliers", codeColumn: "reference", codeLength: Supplier.ReferenceLength);
        map.Property(row => row.ContactName).HasColumnName("contact_name").HasMaxLength(CatalogueText.NameLength);
        map.Property(row => row.Phone).HasColumnName("phone").HasMaxLength(Supplier.PhoneLength);
        map.Property(row => row.Email).HasColumnName("email").HasMaxLength(Supplier.EmailLength);
        map.Property(row => row.Notes).HasColumnName("notes").HasMaxLength(CatalogueText.NotesLength);
        map.HasIndex(row => new { row.IsActive, row.Name, row.Id }).HasDatabaseName("ix_suppliers_active_name");
    }

    public void Configure(EntityTypeBuilder<StockPosition> map)
    {
        map.ToTable("stock_positions", "ims", table =>
        {
            table.HasCheckConstraint("ck_stock_positions_quantities",
                $"on_hand BETWEEN 0 AND {MaximumQuantity} AND reserved BETWEEN 0 AND {MaximumQuantity} " +
                "AND on_hand >= reserved AND scale(on_hand) <= 6 AND scale(reserved) <= 6");
            table.HasCheckConstraint("ck_stock_positions_revisions", "physical_version >= 0 AND version >= physical_version");
            table.HasCheckConstraint("ck_stock_positions_pending", "opening_established OR (on_hand = 0 AND reserved = 0 AND physical_version = 0)");
        });
        map.HasKey(row => row.MaterialId).HasName("pk_stock_positions");
        map.Property(row => row.MaterialId).HasColumnName("material_id").ValueGeneratedNever();
        map.Property(row => row.OnHand).HasColumnName("on_hand").HasColumnType("numeric");
        map.Property(row => row.Reserved).HasColumnName("reserved").HasColumnType("numeric");
        map.Property(row => row.PhysicalVersion).HasColumnName("physical_version");
        map.Property(row => row.Version).HasColumnName("version");
        map.Property(row => row.OpeningEstablished).HasColumnName("opening_established");
        map.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        map.Ignore(row => row.Available);
        map.Ignore(row => row.HasRecordedUse);
        map.Ignore(row => row.State);
        map.HasOne<Material>().WithOne().HasForeignKey<StockPosition>(row => row.MaterialId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_stock_positions_materials");
    }

    private static void Entry<T>(EntityTypeBuilder<T> map, string name, Action<TableBuilder<T>>? additionalChecks = null,
        string codeColumn = "code", int codeLength = CatalogueText.CodeLength)
        where T : CatalogueEntry
    {
        // The CLR base shares metadata and behavior. Each catalogue is an independent relational entity.
        var keyColumn = codeColumn + "_key";
        map.HasBaseType((Type?)null);
        map.ToTable(name, "ims", table =>
        {
            table.HasCheckConstraint($"ck_{name}_label",
                $"btrim({codeColumn}) <> '' AND btrim({keyColumn}) <> '' AND btrim(name) <> ''");
            table.HasCheckConstraint($"ck_{name}_version", "version >= 0");
            additionalChecks?.Invoke(table);
        });
        map.HasKey(row => row.Id).HasName($"pk_{name}");
        map.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
        map.Property(row => row.Code).HasColumnName(codeColumn).HasMaxLength(codeLength);
        map.Property(row => row.CodeKey).HasColumnName(keyColumn).HasMaxLength(codeLength).UseCollation("C");
        map.Property(row => row.Name).HasColumnName("name").HasMaxLength(CatalogueText.NameLength);
        map.Property(row => row.IsActive).HasColumnName("is_active");
        map.Property(row => row.Version).HasColumnName("version");
        map.Property(row => row.CreatedAt).HasColumnName("created_at");
        map.Property(row => row.CreatedBy).HasColumnName("created_by");
        map.Property(row => row.UpdatedAt).HasColumnName("updated_at");
        map.Property(row => row.UpdatedBy).HasColumnName("updated_by");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.CreatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName($"fk_{name}_created_by");
        map.HasOne<InventoryUser>().WithMany().HasForeignKey(row => row.UpdatedBy)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName($"fk_{name}_updated_by");
        map.HasIndex(row => row.CreatedBy).HasDatabaseName($"ix_{name}_created_by");
        map.HasIndex(row => row.UpdatedBy).HasDatabaseName($"ix_{name}_updated_by");
        map.HasIndex(row => row.CodeKey).IsUnique().HasDatabaseName($"ux_{name}_{keyColumn}");
    }
}
