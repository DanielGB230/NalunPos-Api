# ADR 0040 — Entrega por Vertical Slices

- **Estado:** Aceptado
- **Fecha:** 2026-12-09
- **Ámbito:** Ritmo de entrega de `NalunPos-Api` y `NalunPos-Front`; no altera la arquitectura ni el contrato OpenAPI v1

---

## Contexto

Tras cuatro meses de construcción de la base, el bloque de Auth, Roles, Sesión y Tenants quedó cerrado y verificado en ambos repositorios: API en `d332c9e` y Frontend en `4c40b83`. Ese cierre incluyó el contrato canónico de roles y sesión bajo RLS, refresh tokens rotativos con cookie `HttpOnly`, snapshot determinista de OpenAPI v1, workers bajo RLS, auditoría de autorización y guardas de CI.

La base se construyó con una secuencia horizontal por fases y micro-bloques: contrato, dominio, aplicación, persistencia, API y finalmente clientes. Ese orden estabilizó los cimientos, pero tiene costos que ya no se justifican:

- una capacidad no es demostrable hasta que todas las capas cierran;
- los micro-bloques multiplican la coordinación entre módulos y acumulan integración tardía;
- el trabajo pendiente se percibe como capas técnicas, no como capacidades del negocio;
- la deuda de una capa bloquea capacidades completas de otras capas.

El requisito es cambiar el **ritmo** de entrega sin cambiar la **arquitectura**. El detalle operativo canónico vive en la [Guía de Entrega por Vertical Slices](https://github.com/DanielGB230/NalunPos-Front/blob/main/docs/guides/vertical-slice.md) del repositorio frontend.

---

## Decisión

Se adopta la entrega por **vertical slices** para todo trabajo nuevo en ambos repositorios.

> **Principio rector (literal):** el vertical slice cambia el **RITMO** de entrega, **no la ARQUITECTURA**. Se respeta el monolito modular, un handler por archivo, los límites entre módulos, el aislamiento multi-tenant y las guardas de CI. Cada slice se diseña para escalar. Está prohibido construir «a la bolada», saltarse invariantes o duplicar capacidades: **primero se busca y se reutiliza**. Pragmatismo significa **sin sub-fases y sin sobreingeniería (YAGNI)**, no significa **sin diseño**.

Los criterios de aprobación son **exactamente cuatro** y se enumeran en la sección (a); los invariantes que nunca pasan como deuda se resumen en (b). No se admiten sub-fases ni micro-bloques: si una capacidad no cabe, se reduce el alcance, no se fragmenta por capa técnica. La reutilización se busca antes de crear y la arquitectura vigente no se altera.

El frontend adopta la misma decisión en el [ADR 0019](https://github.com/DanielGB230/NalunPos-Front/blob/main/docs/architecture/adr/0019-entrega-por-vertical-slices.md). La guía canónica es única y vive en `docs/guides/vertical-slice.md` del repositorio frontend.

---

## Resumen de la guía canónica

La guía completa se mantiene en el repositorio frontend para no duplicar contenido. Este resumen fija lo que el backend debe cumplir.

### (a) Criterios de aprobación de un slice

Un slice se aprueba solo si cumple **exactamente** estos cuatro criterios:

1. **Commit nuevo + push con SHA y CI en verde en ambos repos (API y Front).** No se usa `--amend` ni `--force`.
2. **Mínimo 2 pruebas de integración reales contra SQL Server pasando:** una funcional de punta a punta y una obligatoria de aislamiento cross-tenant. Prohibidas las baterías de unitarias con mocks; solo se añaden pruebas donde hay riesgo.
3. **Flujo funcional completo en NalunPos-Web.**
4. **Atomicidad estricta en operaciones críticas:** un único `SaveChangesAsync` que incluya `StockLevel` + `InventoryMovement` + `OutboxMessages`.

Las mejoras menores de UI/UX o ergonomía se anotan como deuda técnica y las absorbe el siguiente slice, sin micro-fases.

### (b) Invariantes que NUNCA pasan como deuda

El detalle completo está en la [sección 3 de la guía](https://github.com/DanielGB230/NalunPos-Front/blob/main/docs/guides/vertical-slice.md#3-b-invariantes-que-nunca-pasan-como-deuda). En resumen:

- **Multi-tenant (pool model):** toda entidad de negocio implementa `ITenantOwnedEntity` con `TenantGuard (Guid tenantId)`, `Global Query Filters`, RLS de SQL Server con `SESSION_CONTEXT`, comandos con `[RequiresTenant]` + `[HasPermission]` y claves de caché `cache:{tenantId}:...`.
- **Stock y concurrencia multi-caja:** toda mutación actualiza `StockLevel` (`RowVersion`, `409 Conflict` ante colisión) e inserta el asiento inmutable en `InventoryMovement` (ledger append-only) más los eventos en `OutboxMessages`, todo en un único `SaveChangesAsync`.
- **Monolito modular:** carpetas por módulo, sin referencias cruzadas (comunicación vía `IntegrationEvents`), `TimeProvider`, propiedades `*Utc` y `Guid.CreateVersion7()`.
- **OpenAPI v1:** todo cambio de endpoints o DTOs actualiza `docs/api/openapi.v1.json` y regenera `libs/shared/data-access/src/generated/openapi.types.ts` con `npm run api:types` en el Front antes de tocar componentes.
- **Frontend (NalunPos-Web):** HTTP solo en `@nalunpos/shared/data-access`, componentes `standalone: true` + `OnPush`, Signals/Signal Forms (cero `ReactiveFormsModule`), Tailwind v4 + SCSS (cero `.css`), 0 `any`, 0 `eslint-disable`.

### (c) Deuda absorbible

Ramas de error poco probables, cobertura de casos extremos ya cubiertos por otras pruebas, optimizaciones dentro del presupuesto, normalización documental, refactors internos sin cambio de contrato y E2E de caminos secundarios. Siempre con fecha, motivo y condición de salida. La deuda que toca un invariante no es absorbible.

### (d) Plantilla de slice

Búsqueda y **plan previo de 5 líneas con archivos exactos** (capacidad, actor/resultado, archivos API, persistencia/contrato, archivos Front) → contrato y modelo → dominio → aplicación y persistencia → endpoint bajo `/api/v1/...` → clientes y UI → pruebas reales → cierre con guardas y documentación.

El **stock inicial es un caso de uso de Inventario**, no un campo editable de Products: se registra con `StockLevel` + `InventoryMovement` para que Ventas/Caja descuente stock real sin esperar al Slice 3. Las pruebas mínimas son 2 de integración reales contra SQL Server (funcional y aislamiento cross-tenant), no baterías de unitarias con mocks. El PR declara capacidad, archivos exactos, reutilización encontrada, pruebas y deuda absorbible.

### (e) Orden de módulos

Orden de dependencia, no calendario: plataforma/tenants (cerrado) → auth/roles/usuarios (cerrado) → estructura operativa (sucursales, almacenes, cajas, dispositivos) → catálogo (categorías, productos, proveedores, clientes) → inventario (ledger/stock, ajustes, transferencias) → compras → ventas/POS → cobros y facturación → notificaciones y gobierno de IA → reportes y previsión. Un módulo no empieza si su contrato aguas arriba sigue abierto.

### (f) Regla de reutilización

Primero buscar; luego extender la capacidad canónica; solo al final crear. La búsqueda se evidencia en el PR. Prohibido duplicar handlers, queries, servicios o capacidades con otro nombre para «no tocar lo existente».

---

## Alternativas evaluadas

| Alternativa                                                | Motivo de rechazo                                                                                                                           |
| :--------------------------------------------------------- | :------------------------------------------------------------------------------------------------------------------------------------------ |
| Mantener la secuencia horizontal por capas y micro-bloques | El valor sigue sin ser demostrable hasta cerrar todas las capas y la coordinación crece con cada micro-bloque.                              |
| Entregar módulos completos «big bang»                      | Aumenta el tamaño del cambio, el riesgo de integración y el tiempo sin retroalimentación; choca con el presupuesto de revisión y CI.        |
| Adoptar «moverse rápido» sin invariantes                   | Duplica capacidades, relaja multi-tenancy y contratos, y traslada el costo a incidentes; contradice los ADRs 0001, 0002, 0008, 0019 y 0024. |
| Crear una fábrica de features sin criterios de cierre      | Produce slices incompletos y deuda no registrada; no hay evidencia de capacidad ni de no regresión.                                         |

---

## Consecuencias

**Positivas**

- Cada entrega demuestra una capacidad real y permite retroalimentación temprana.
- Se reduce la integración tardía y el trabajo en curso por capa.
- La reutilización se vuelve una decisión explícita y verificable en el PR.
- El estado del producto se explica por capacidades, no por porcentajes de capas.
- La arquitectura, el contrato OpenAPI y las guardas de CI se conservan sin cambios.

**Costos y límites**

- Exige disciplina de alcance: un slice grande se reduce, no se subdivide en fases.
- Requiere buscar y documentar reutilización antes de escribir código nuevo.
- Algunas capacidades dependen de contratos aguas arriba y no pueden adelantarse; el orden de módulos lo hace explícito.
- La deuda absorbible debe registrarse; no desaparece por entregar más rápido.

**Lo que no cambia**

- El monolito modular, la separación por módulos y el handler único por archivo.
- El aislamiento multi-tenant, RLS y la resolución del tenant desde el token.
- El contrato canónico de roles, la sesión fail-closed y las políticas de autorización.
- El snapshot OpenAPI, la detección de deriva y el versionado de integration events.
- Las guardas de compilación estricta, pruebas de arquitectura, integración con SQL Server y auditoría de dependencias.

---

## Evidencia de aplicación

- Guía canónica: `NalunPos-Front/docs/guides/vertical-slice.md`.
- ADR equivalente del frontend: `NalunPos-Front/docs/architecture/adr/0019-entrega-por-vertical-slices.md`.
- Punto de partida verificado: Auth/Roles/Tenants cerrado en API `d332c9e` y Front `4c40b83`, con árbol limpio y CI en verde.
- El primer slice posterior a este ADR debe declarar en su PR: capacidad, archivos exactos, reutilización encontrada, pruebas y deuda absorbible.

---

## Documentos reemplazados

La planificación por fases y micro-bloques (`F1.x`) queda **reemplazada por este ADR 0040** como modo de entrega. Las agrupaciones «Fase 1» a «Fase 5» del índice de ADRs en `docs/architecture/architecture.md` se conservan como **catalogación histórica** de las decisiones, no como secuencia de entrega vigente. Los registros históricos que citan fases o micro-bloques se mantienen sin borrar; cuando se interpreten como plan, deben indicar esta sustitución.
