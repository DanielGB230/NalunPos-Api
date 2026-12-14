# ADR 0042: SKU autogenerado por tenant

- **Estado:** Aceptado
- **Fecha:** 2026-12-14
- **Contexto:** El catálogo exige `Sku` en la creación de productos, tiene un índice único `(TenantId, Sku)` y no dispone de secuencias. Obligar a escribir un SKU manual frena la captura rápida y favorece duplicados.
- **Ámbito:** `CreateProductCommand` y persistencia de secuencias. No cambia el aislamiento multi-tenant, el contrato de actualización ni el código de barras.

## Decisión

1. **Secuencia por tenant:** la tabla `TenantSequences` guarda `(TenantId, Name, LastValue, RowVersion)` y participa de RLS y del filtro global. El contador de producto se identifica con `Name = 'ProductSku'`.
2. **Incremento atómico:** `MERGE ... WITH (HOLDLOCK)` + `OUTPUT INSERTED.LastValue` reserva el siguiente valor en la misma transacción que el `INSERT` del producto. El formato es `PRD-000001` (ancho mínimo 6; crece si el valor lo supera).
3. **Huecos aceptados:** si una creación falla después de reservar, el valor no se reutiliza. La numeración no promete continuidad, solo unicidad por tenant.
4. **SKU manual respetado:** si la solicitud informa un SKU, se normaliza como hoy y se valida su unicidad. Un duplicado devuelve `409` con el código estable `Product.SkuAlreadyExists`.
5. **Colisión con SKU manual:** si un valor generado ya existe, se salta al siguiente con un límite acotado de intentos. El índice único `(TenantId, Sku)` es la última defensa y su violación también se traduce a `409` con el mismo código.
6. **Inmutabilidad:** `UpdateProductCommand` no expone `Sku`; el SKU no cambia por la API de actualización. No se añade una rama de negocio que hoy no existe.
7. **Código de barras:** sigue siendo opcional, independiente y nunca se autogenera.

## Consecuencias

- Crear un producto sin SKU deja de ser un error de validación y produce un SKU legible y estable por tenant.
- Dos tenants pueden generar el mismo `PRD-000001` sin colisión; el índice y el contador están acotados por tenant.
- La creación concurrente no requiere reintentos de aplicación para el contador: SQL Server serializa el `MERGE` sobre la fila del tenant.
- La secuencia es un detalle de infraestructura; Application solo conoce `ISkuGenerator` e `ITransactionManager`.
