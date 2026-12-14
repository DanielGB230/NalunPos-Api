using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Sequences;

/// <summary>
/// Generador de SKU respaldado por la tabla <c>TenantSequences</c>. El incremento
/// y la lectura del valor se hacen en una sola sentencia atómica, por lo que dos
/// creaciones simultáneas del mismo tenant nunca reciben el mismo número.
/// </summary>
public sealed class SqlServerSkuGenerator : ISkuGenerator
{
    private const string ProductSequenceName = "ProductSku";
    private const string SkuPrefix = "PRD-";
    private const int SkuNumericWidth = 6;

    private const string NextValueSql = """
        MERGE [dbo].[TenantSequences] WITH (HOLDLOCK) AS target
        USING (SELECT @tenantId AS TenantId, @name AS Name) AS source
        ON target.TenantId = source.TenantId AND target.Name = source.Name
        WHEN MATCHED THEN
            UPDATE SET LastValue = target.LastValue + 1
        WHEN NOT MATCHED THEN
            INSERT (TenantId, Name, LastValue)
            VALUES (source.TenantId, source.Name, 1)
        OUTPUT INSERTED.LastValue;
        """;

    private readonly PosDbContext _context;

    public SqlServerSkuGenerator(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<string> GenerateNextAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (tenantId == PlatformScope.TenantId)
        {
            throw new ArgumentException("El ID del tenant es requerido para generar un SKU.", nameof(tenantId));
        }

        var connection = _context.Database.GetDbConnection();
        bool openedHere = false;

        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
            openedHere = true;
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = _context.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = NextValueSql;

            var tenantParameter = command.CreateParameter();
            tenantParameter.ParameterName = "@tenantId";
            tenantParameter.DbType = DbType.Guid;
            tenantParameter.Value = tenantId;
            command.Parameters.Add(tenantParameter);

            var nameParameter = command.CreateParameter();
            nameParameter.ParameterName = "@name";
            nameParameter.DbType = DbType.String;
            nameParameter.Size = 50;
            nameParameter.Value = ProductSequenceName;
            command.Parameters.Add(nameParameter);

            object? scalar = await command.ExecuteScalarAsync(cancellationToken);
            if (scalar is null || scalar is DBNull)
            {
                throw new InvalidOperationException(
                    "La secuencia de SKU no devolvió el siguiente valor.");
            }

            long nextValue = Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
            return SkuPrefix + nextValue.ToString($"D{SkuNumericWidth}", CultureInfo.InvariantCulture);
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync();
            }
        }
    }
}
