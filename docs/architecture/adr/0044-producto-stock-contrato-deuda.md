# ADR 0044: Stock inicial atómico, contrato de producto y deuda pendiente

## Contexto
Como parte de la Slice F1.M.2-API, se eliminó `Currency` de `CreateProductRequest` y se añadieron `UnitOfMeasure` (con default `Unit`), `Brand` (opcional, trim, máx. 100) e `InitialStock` (opcional, > 0). El objetivo es que el precio y costo siempre usen la moneda base del tenant, no la enviada por el cliente.

## Decisiones

### 1. Eliminación de `Currency` y uso de moneda base del tenant
- `CreateProductRequest` ya no tiene el campo `Currency`. Enviarlo devuelve `400` automáticamente por la configuración `UnmappedMemberHandling.Disallow` en `Program.cs`.
- `CreateProductCommandHandler` obtiene la moneda base del tenant mediante `_tenantRepository.GetByIdAsync(tenantId)` y usa `Money.Create(amount, tenant.BaseCurrency)`.
- El costo también usa la moneda base del tenant: `request.CostAmount.HasValue ? Money.Create(request.CostAmount.Value, baseCurrency) : null`.

### 2. `UnitOfMeasure` con default `Unit`
- El enum `UnitOfMeasure` ya existe en `src/Pos.Domain/Enums/InventoryEnums.cs` con `Unit=1, Kg=2, Liter=3, Box=4, Gram=5, Meter=6, Pack=7`.
- `CreateProductRequest` tiene `UnitOfMeasure UnitOfMeasure = UnitOfMeasure.Unit` por defecto.
- `Product.Create()` acepta `UnitOfMeasure` como parámetro; el constructor privado lo establece en `Unit` por defecto.
- `ProductDto` expone `UnitOfMeasure` y `Brand`; `Currency` permanece en el DTO como dato de solo lectura derivado de la moneda del `Money` del precio.

### 3. `Brand` opcional (trim, máx. 100)
- Añadido `string? Brand` a la entidad `Product` con validador `SetBrand` que hace `Trim()` y valida `maxLength(100)`.
- `CreateProductCommand` y `CreateProductCommandValidator` aceptan `string? Brand` con validación `brand.Trim().Length <= 100`.
- `UpdateProductCommand` y `UpdateProductCommandValidator` aceptan `string? Brand` con la misma validación.
- `ProductDto` expone `Brand`.
- `ProductConfiguration` mapea `Brand` como `nvarchar(100)` nullable.
- Migración única `20261222151031_AddProductBrand` añade la columna `Brand` nullable.
- `Brand` es editable en Update a través de `UpdateProductCommand`, pero **SKU y Unidad de medida no son editables** (deuda documentada abajo).

### 4. `InitialStock` atómico en la misma transacción
- Se creó `IInitialStockProvisioner` en `src/Pos.Application/Common/Interfaces/IInitialStockProvisioner.cs` con método `AddInitialStockAsync(tenantId, productId, quantity)`.
- Implementación `InitialStockProvisioner` en `src/Pos.Infrastructure/Persistence/Services/InitialStockProvisioner.cs`:
  - Busca el almacén `IsDefault && IsActive` del tenant vía `IWarehouseRepository.GetDefaultAsync()`.
  - Si no existe, devuelve `Result.Failure` con error estable `Product.InitialStockWarehouseNotFound`.
  - Si la cantidad ≤ 0, devuelve `Result.Failure` con error `Product.InitialStockInvalid`.
  - Crea `StockLevel` y `InventoryMovement` (tipo `Adjustment`) en el mismo almacén.
  - Las entidades quedan pendientes de confirmar por el llamador dentro de la misma transacción (un solo `SaveChanges`).
  - Si falla el provisionamiento de stock, no se persiste el producto (el handler de CreateProduct regresa el error antes de `SaveChangesAsync`).
- `CreateProductCommandHandler` orquesta: `Product.Create()` → `_productRepository.AddAsync()` → si `InitialStock.HasValue`, llama `_initialStockProvisioner.AddInitialStockAsync()` → si falla, retorna error sin hacer `SaveChanges` → solo al éxito, llama `_unitOfWork.SaveChangesAsync()`.
- `EfTransactionManager.ExecuteInTransactionAsync` asegura que el commit sea atómico: si `operation` lanza excepción o retorna `Result.Fail`, la transacción se revierte.

### 5. Búsqueda por marca en `GET /products`
- `ProductRepository.GetPagedAsync` migra al patrón `SqlLikePattern.Escape` con `EF.Functions.Like(..., pattern, "\\")`.
- El `SearchTerm` también busca por `Brand` usando `LIKE` con escape compartido:
  ```
  EF.Functions.Like(p.Brand, pattern, "\\") || ... existing conditions
  ```

### 6. Verificación y estado
- **Snapshot OpenAPI**: `docs/api/openapi.v1.json` regenerado con `UPDATE_OPENAPI_SNAPSHOT=true` y verificado sin la variable (`OpenApiDocument_MatchesVersionedSnapshot_WithoutContractDrift` verde). Refleja la eliminación de `currency` del alta y la inclusión de `unitOfMeasure`, `brand` e `initialStock`.
- **Matriz de autorización**: regenerada con `scripts/generate-authorization-matrix.ps1`; sin deriva respecto a ADR 0039.
- **Pruebas de integración nuevas**: `tests/Pos.IntegrationTests/ProductContractM2IntegrationTests.cs` con 2 pruebas HTTP reales contra SQL Server:
  - A) Flujo funcional: moneda base del tenant, stock inicial atómico, búsqueda por marca con escape de comodines, fallo sin almacén default sin persistir producto, y rechazo `400` de `currency`.
  - B) Aislamiento cross-tenant: producto/marca/stock/movimientos ocultos entre tenants y moneda base propia por tenant.
  - Ejecutadas localmente antes del commit: 2/2 verdes; pendiente de confirmación en CI con SQL Server 2022.

## 7. Deuda pendiente (documentada, no resuelta en M.2)
- **Unidad y SKU no editables**: `UpdateProductCommand` no incluye `UnitOfMeasure` ni `SKU`. Cualquier intento de enviarlos en `PATCH /api/v1/products/{id}` será rechazado con `400` por el contrato JSON estricto. Se resolverá en una slice posterior.

## Resumen de cambios
- `src/Pos.Domain/Entities/Product.cs`: `Brand` property, `SetBrand()` validación, `UpdateDetails(string, string?, Barcode?, string?, TimeProvider)` overload.
- `src/Pos.Application/Products/Commands/CreateProductCommand.cs`: elimina `Currency`, añade `UnitOfMeasure`, `Brand`, `InitialStock`; orquesta stock inicial en transacción.
- `src/Pos.Application/Products/Commands/CreateProductCommandValidator.cs`: validaciones de `Brand` y `InitialStock`.
- `src/Pos.Application/Products/Commands/UpdateProductCommand.cs`: añade `Brand` al comando.
- `src/Pos.Application/Products/Commands/UpdateProductCommandValidator.cs`: validación de `Brand`.
- `src/Pos.Application/Products/DTOs/ProductDto.cs`: expone `UnitOfMeasure` y `Brand`, conserva `Currency` de solo lectura.
- `src/Pos.Api/Contracts/Requests/ProductRequests.cs`: elimina `Currency` de `CreateProductRequest`, añade `UnitOfMeasure`, `Brand`, `InitialStock`; `Brand` en `UpdateProductRequest`.
- `src/Pos.Api/Controllers/Tenant/ProductsController.cs`: mapea nuevos campos a comandos.
- `src/Pos.Infrastructure/Persistence/Configurations/ProductConfiguration.cs`: `Brand` máximo 100 nullable.
- `src/Pos.Infrastructure/Migrations/20261222151031_AddProductBrand.cs`: migración única para `Brand`.
- `src/Pos.Infrastructure/Migrations/PosDbContextModelSnapshot.cs`: snapshot actualizado con `Brand`.
- `src/Pos.Application/Common/Interfaces/IInitialStockProvisioner.cs`: nueva interfaz para provisión atómica de stock.
- `src/Pos.Infrastructure/Persistence/Services/InitialStockProvisioner.cs`: implementación reutilizando repositorios de inventario.
- `src/Pos.Infrastructure/Persistence/Repositories/ProductRepository.cs`: búsqueda por marca con `SqlLikePattern.Escape`.
- `docs/api/openapi.v1.json`: snapshot OpenAPI regenerado y verificado sin deriva.
- `tests/Pos.IntegrationTests/ProductContractM2IntegrationTests.cs`: 2 pruebas de integración HTTP reales (Prueba A y Prueba B), verdes localmente.
- `tests/Pos.IntegrationTests/*`: payloads existentes actualizados para quitar `currency` del alta de producto.

## Referencias
- ADR 0043: Moneda base inmutable del tenant.
- ADR 0039: Auditoría, autorización, roles y permisos (matriz de autorización).
- Guía vertical-slice: `NalunPos-Front/docs/guides/vertical-slice.md` (no tocar Front).