using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pos.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddProductTenantSkuUniqueIndex : Migration
    {
        private static readonly string[] TenantIdSkuColumns = ["TenantId", "Sku"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // El SKU es único dentro de cada tenant. EF Core 10 no permite declarar
            // índices sobre propiedades de tipos complejos (Sku.Value); el constraint
            // se crea aquí sobre la columna [Sku].
            migrationBuilder.CreateIndex(
                name: "IX_Products_TenantId_Sku",
                table: "Products",
                columns: TenantIdSkuColumns,
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Products_TenantId_Sku",
                table: "Products");
        }
    }
}
