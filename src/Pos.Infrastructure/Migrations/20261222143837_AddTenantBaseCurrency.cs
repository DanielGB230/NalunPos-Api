using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pos.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantBaseCurrency : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BaseCurrency",
                table: "Tenants",
                type: "nchar(3)",
                fixedLength: true,
                maxLength: 3,
                nullable: true);

            // Backfill por tenant: si todos sus productos comparten una única moneda se usa esa;
            // si no hay productos o hay más de una moneda distinta se usa USD.
            migrationBuilder.Sql(
                """
                UPDATE t
                SET t.BaseCurrency =
                    CASE
                        WHEN c.CurrencyCount = 1 THEN c.OnlyCurrency
                        ELSE N'USD'
                    END
                FROM Tenants AS t
                OUTER APPLY (
                    SELECT COUNT(DISTINCT p.PriceCurrency) AS CurrencyCount,
                           MAX(p.PriceCurrency) AS OnlyCurrency
                    FROM Products AS p
                    WHERE p.TenantId = t.Id
                ) AS c;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "BaseCurrency",
                table: "Tenants",
                type: "nchar(3)",
                fixedLength: true,
                maxLength: 3,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nchar(3)",
                oldFixedLength: true,
                oldMaxLength: 3,
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BaseCurrency",
                table: "Tenants");
        }
    }
}
