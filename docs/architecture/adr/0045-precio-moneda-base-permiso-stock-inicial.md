# ADR 0045: Precio en moneda base del tenant y permiso de inventario para stock inicial

- **Estado:** Aceptado
- **Fecha:** 2026-12-24
- **Contexto:** Slice F1.M.5-API. `PATCH /api/v1/products/{id}/price` todavía aceptaba `currency` del cliente, aunque `Tenant.BaseCurrency` es la fuente única de la moneda desde ADR 0043. Además, `POST /api/v1/products` permitía registrar `initialStock` con solo el permiso `Permissions.Products.Create`, sin exigir el permiso de inventario que protege los ajustes de stock.
- **Relaciona:** ADR 0039 (matriz de autorización), ADR 0043 (moneda base inmutable del tenant), ADR 0044 (contrato de producto y stock inicial atómico).

## Decisión

### 1. `PATCH /api/v1/products/{id}/price` sin `currency`

- `UpdateProductPriceRequest` expone únicamente `priceAmount`. El comando interno conserva `costAmount` opcional, pero no acepta divisa del cliente.
- Enviar `currency` en el cuerpo devuelve `400` `application/problem+json` antes del handler por el contrato JSON estricto (`UnmappedMemberHandling.Disallow` configurado en `Program.cs`).
- `UpdateProductPriceCommandHandler` resuelve el tenant exclusivamente desde `ICurrentTenantContext.RequireTenantId()`, carga `Tenant` con `ITenantRepository` y construye `Money.Create(priceAmount, tenant.BaseCurrency)` (y el costo opcional en la misma moneda base).
- La respuesta `ProductDto.Currency` sigue siendo de solo lectura y refleja la moneda del `Money` del precio persistido.

### 2. `initialStock` exige `Permissions.Inventory.AdjustStock`

- `POST /api/v1/products` sigue declarando `Permissions.Products.Create` como protección primaria del caso de uso.
- Cuando el payload incluye `initialStock`, `CreateProductCommandHandler` verifica que el usuario autenticado esté activo, pertenezca al tenant del contexto y posea `Permissions.Inventory.AdjustStock` mediante `ICurrentUserPermissions`.
- Si falta el permiso, devuelve `403` con `code = Product.InitialStockForbidden`. La comprobación ocurre antes de abrir la transacción, por lo que no persiste producto, `StockLevel`, `InventoryMovement` ni incrementa el contador SKU.
- Sin `initialStock`, el alta solo requiere `Permissions.Products.Create`.
- La matriz generada de ADR 0039 no cambia (sigue derivada de los atributos `[HasPermission]`); ADR 0039 documenta este permiso condicional de caso de uso.

### 3. Productos existentes con otra moneda

No se reescribe ni migra automáticamente el histórico. Los productos ya persistidos conservan su `PriceCurrency`/`CostCurrency` hasta que se actualicen; a partir de esta slice, cualquier actualización de precio escribe precio y costo en la moneda base del tenant. Para dimensionar el histórico antes de operar sobre él se publica la siguiente consulta SQL de diagnóstico (ejecutar con una conexión autorizada con `IsSuperAdmin = 1` para atravesar RLS):

```sql
EXEC sys.sp_set_session_context @key = N'TenantId', @value = NULL;
EXEC sys.sp_set_session_context @key = N'IsSuperAdmin', @value = 1;

-- Cantidad de productos cuyo precio no está en la moneda base de su tenant.
SELECT COUNT(*) AS OtherCurrencyProductCount
FROM dbo.Products AS p
INNER JOIN dbo.Tenants AS t ON t.Id = p.TenantId
WHERE p.PriceCurrency <> t.BaseCurrency;

-- Detalle por tenant y moneda para priorizar actualizaciones.
SELECT t.Id AS TenantId, t.BaseCurrency, p.PriceCurrency, COUNT(*) AS ProductCount
FROM dbo.Products AS p
INNER JOIN dbo.Tenants AS t ON t.Id = p.TenantId
WHERE p.PriceCurrency <> t.BaseCurrency
GROUP BY t.Id, t.BaseCurrency, p.PriceCurrency;

-- Costo en moneda distinta a la base del tenant (informativo).
SELECT COUNT(*) AS OtherCurrencyCostCount
FROM dbo.Products AS p
INNER JOIN dbo.Tenants AS t ON t.Id = p.TenantId
WHERE p.CostCurrency IS NOT NULL
  AND p.CostCurrency <> t.BaseCurrency;
```

Verificación local ejecutada el 2026-12-24 sobre la base de integración migrada `NalunPos_IntegrationTests` (SQLEXPRESS): 4 productos en total, `OtherCurrencyProductCount = 0`, `OtherCurrencyCostCount = 0` (monedas presentes: 1 producto EUR/EUR y 3 productos PEN/PEN).

## Contrato y pruebas

- `docs/api/openapi.v1.json` regenerado con `UPDATE_OPENAPI_SNAPSHOT=true` y verificado sin deriva: `UpdateProductPriceRequest` ya no declara `currency` ni lo exige.
- Pruebas HTTP reales contra SQL Server en `tests/Pos.IntegrationTests/ProductPriceAndInitialStockIntegrationTests.cs`:
  - Funcional: actualización de precio sin `currency` usa `PEN`, envío de `currency` devuelve `400` sin modificar el precio, y usuario sin `Inventory.AdjustStock` recibe `403 Product.InitialStockForbidden` sin persistir producto, stock, movimiento ni consumir SKU; el mismo usuario sí puede crear sin `initialStock`.
  - Cross-tenant: cada tenant actualiza precio con su propia moneda base, no puede modificar productos ajenos (`404 Product.NotFound`) y un rechazo de stock inicial en un tenant no altera estado del otro.
- Matriz de ADR 0039 regenerada con `scripts/generate-authorization-matrix.ps1` y guardas de arquitectura en verde.

## Consecuencias

- Un cliente que todavía envíe `currency` al actualizar precio recibe `400`; el frontend debe dejar de enviarlo y mantener la moneda como dato de solo lectura.
- Las pantallas que ofrezcan `initialStock` deben condicionarse a que el usuario tenga `Inventory.AdjustStock` y traducir `Product.InitialStockForbidden` a un mensaje comprensible.
- No se requiere migración de esquema: `PriceCurrency` y `CostCurrency` se mantienen; la consulta SQL permite medir filas históricas pendientes de actualización.
