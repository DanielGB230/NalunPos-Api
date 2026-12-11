using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pos.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryMovementTenantOccurredAtUtcIdIndex : Migration
    {
        private static readonly string[] IndexColumns = ["TenantId", "OccurredAtUtc", "Id"];
        private static readonly bool[] IndexDescending = [false, true, false];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_InventoryMovements_TenantId_OccurredAtUtc_Id",
                table: "InventoryMovements",
                columns: IndexColumns,
                descending: IndexDescending);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_InventoryMovements_TenantId_OccurredAtUtc_Id",
                table: "InventoryMovements");
        }
    }
}
