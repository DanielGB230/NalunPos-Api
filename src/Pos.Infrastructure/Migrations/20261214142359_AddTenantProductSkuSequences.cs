using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pos.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTenantProductSkuSequences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TenantSequences",
                columns: table => new
                {
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    LastValue = table.Column<long>(type: "bigint", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false, defaultValue: new byte[] { 0 })
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TenantSequences", x => new { x.TenantId, x.Name });
                });

            // Aislamiento multi-tenant también en la tabla de secuencias: sin estas
            // predicados, la numeración podría filtrar o mezclar contadores entre tenants.
            migrationBuilder.Sql(@"
ALTER SECURITY POLICY [Security].[TenantSecurityPolicy]
ADD FILTER PREDICATE [Security].[fn_tenantAccessPredicate]([TenantId]) ON [dbo].[TenantSequences];
");

            migrationBuilder.Sql(@"
ALTER SECURITY POLICY [Security].[TenantSecurityPolicy]
ADD BLOCK PREDICATE [Security].[fn_tenantAccessPredicate]([TenantId]) ON [dbo].[TenantSequences];
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
ALTER SECURITY POLICY [Security].[TenantSecurityPolicy]
DROP FILTER PREDICATE [Security].[fn_tenantAccessPredicate]([TenantId]) ON [dbo].[TenantSequences];
");

            migrationBuilder.Sql(@"
ALTER SECURITY POLICY [Security].[TenantSecurityPolicy]
DROP BLOCK PREDICATE [Security].[fn_tenantAccessPredicate]([TenantId]) ON [dbo].[TenantSequences];
");

            migrationBuilder.DropTable(
                name: "TenantSequences");
        }
    }
}
