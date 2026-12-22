# ADR 0043: Moneda base inmutable del tenant y backfill de la migración

- **Estado:** Aceptado
- **Fecha:** 2026-12-22
- **Contexto:** Cada tenant necesita una moneda base fija sobre la que operar, pero los tenants existentes no la tienen y sus productos ya usan `PriceCurrency`. No puede haber un valor por defecto oculto al aprovisionar ni modificar la moneda después.
- **Ámbito:** `Tenant.BaseCurrency`, aprovisionamiento de tenants y `GET /api/v1/tenant-settings`. No cambia el aislamiento multi-tenant ni el contrato de productos.

## Decisión

1. **Fuente única ISO 4217:** el catálogo vigente de 178 códigos (3 letras mayúsculas) vive en `Pos.Domain` (`Iso4217Currencies`), sin paquetes de pago. `Money` y `Tenant.BaseCurrency` delegan en él; `BaseCurrency` exige mayúsculas exactas.
2. **Obligatoria e inmutable:** `POST /api/v1/platform/tenants` exige `baseCurrency`. Ausente devuelve `400` con `code = Tenant.BaseCurrencyRequired`; inválida devuelve `400` con `code = Tenant.BaseCurrencyInvalid`. No existe endpoint ni comando para modificarla.
3. **Backfill de la migración:** la columna `Tenants.BaseCurrency` se crea `nchar(3)` nullable, se rellena y se altera a `NOT NULL` en la misma migración. Por cada tenant se toma la moneda de sus productos de `Products.PriceCurrency` si existe una única moneda distinta; si no tiene productos o tiene más de una moneda, se asigna `'USD'`.
4. **Lectura autenticada:** `GET /api/v1/tenant-settings` está marcado `[RequiresTenant]` y `[AuthenticatedOnly]`. El handler resuelve el tenant exclusivamente desde `ICurrentTenantContext.RequireTenantId()` y devuelve `{ baseCurrency }`.

## Consecuencias

- Todo tenant existente queda con una moneda base válida tras desplegar la migración; los tenants sin historial o con productos mixtos arrancan en `USD`.
- La moneda de un tenant nunca se toma de parámetros del cliente ni puede leerse la de otro tenant por la API de configuración.
- El catálogo ISO se mantiene en un solo lugar del dominio y puede actualizarse sin tocar validadores.
