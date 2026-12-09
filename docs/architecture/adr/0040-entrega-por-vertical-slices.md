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

Reglas vinculantes para el backend:

1. **Un slice es una capacidad observable de punta a punta**, no una capa ni un micro-bloque. Incluye solo las capas que la capacidad necesita.
2. **No se permiten sub-fases ni micro-bloques.** Si no cabe, se reduce el alcance; no se fragmenta por capa técnica.
3. **Cada slice se diseña para escalar:** contrato primero, tenant y RLS, concurrencia optimista donde aplique, idempotencia y outbox cuando cruce módulos.
4. **La arquitectura permanece intacta:** monolito modular, un handler por archivo, límites de módulo, multi-tenant, snapshot OpenAPI y guardas de CI. Romper cualquiera de estos puntos exige un ADR propio, no una excepción dentro del slice.
5. **Reutilización obligatoria:** antes de crear, se busca en `src/Pos.Application`, `src/Pos.Domain`, repositorios, controladores y eventos existentes. Se reutiliza o se extiende la ubicación canónica; no se duplica una capacidad.
6. **Un slice deja el sistema desplegable o reversible:** migraciones versionadas, sin endpoints huérfanos que rompan el arranque y sin deuda que oculte un invariante.
7. **La deuda absorbible se registra** con fecha, motivo y condición de salida. Los invariantes de la guía (sección 3) nunca se registran como deuda.
8. **El cierre exige evidencia:** capacidad demostrada, contrato y snapshot sincronizados, pruebas verdes y CI en verde. No se empuja con CI rojo.

El frontend adopta la misma decisión en el [ADR 0019](https://github.com/DanielGB230/NalunPos-Front/blob/main/docs/architecture/adr/0019-entrega-por-vertical-slices.md). La guía canónica es única y vive en `docs/guides/vertical-slice.md` del repositorio frontend.

---

## Resumen de la guía canónica

La guía completa se mantiene en el repositorio frontend para no duplicar contenido. Este resumen fija lo que el backend debe cumplir.

### (a) Criterios de aprobación de un slice

Valor observable de punta a punta; alcance cerrado; contrato primero; invariantes de dominio probados; tenant/RLS fail-closed; límites de módulo intactos; reutilización verificada; pruebas unitarias, de integración y de arquitectura proporcionales; CI en verde; documentación sincronizada; despliegue o reversión segura; deuda absorbible registrada.

### (b) Invariantes que nunca pasan como deuda

Monolito modular y límites de módulo; un handler por archivo; resolución del tenant desde el token, RLS y filtros globales; contrato canónico de roles y autorización fail-closed; snapshot OpenAPI y eventos versionados; migraciones versionadas, concurrencia e integridad del ledger; UTC con `TimeProvider`; seguridad de secretos; cero `any`/`eslint-disable`/`console.*` en producción; guardas de CI; no duplicar capacidades.

### (c) Deuda absorbible

Ramas de error poco probables, cobertura de casos extremos ya cubiertos por otras pruebas, optimizaciones dentro del presupuesto, normalización documental, refactors internos sin cambio de contrato y E2E de caminos secundarios. Siempre con fecha, motivo y condición de salida. La deuda que toca un invariante no es absorbible.

### (d) Plantilla de slice

Búsqueda y encuadre → contrato y modelo → dominio → aplicación y persistencia → endpoint bajo `/api/v1/...` → clientes y UI → pruebas y smoke → cierre con guardas y documentación. El PR declara capacidad, límites, reutilización encontrada, pruebas y deuda absorbible.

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
- El primer slice posterior a este ADR debe declarar en su PR: capacidad, límites, reutilización encontrada, pruebas y deuda absorbible.

---

## Documentos reemplazados

La planificación por fases y micro-bloques (`F1.x`) queda **reemplazada por este ADR 0040** como modo de entrega. Las agrupaciones «Fase 1» a «Fase 5» del índice de ADRs en `docs/architecture/architecture.md` se conservan como **catalogación histórica** de las decisiones, no como secuencia de entrega vigente. Los registros históricos que citan fases o micro-bloques se mantienen sin borrar; cuando se interpreten como plan, deben indicar esta sustitución.
