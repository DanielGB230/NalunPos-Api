# ADR 0046: Confirmación ambigua de transacciones y riesgo de reintento en el alta de productos

- **Estado:** Aceptado
- **Fecha:** 2026-12-26
- **Contexto:** En F1.K.3-API, `EfTransactionManager.ExecuteInTransactionAsync` dejó de reintentar la operación cuando falla `CommitAsync`. Antes de este cambio, el manejo podía propagar una excepción transitoria a la estrategia de ejecución de SQL Server y provocar una segunda ejecución completa de la operación. Este ADR documenta por qué no se reintenta el commit, qué observa el cliente y qué deuda permanece para evitar duplicados ante reintentos del usuario.
- **Relaciona:** ADR 0042 (SKU autogenerado por tenant), ADR 0044 (stock inicial atómico), ADR 0045 (permisos y contrato de productos).

## Decisión

### 1. Un fallo al confirmar no se reintenta

`CommitAsync` cruza una frontera en la que el resultado de SQL Server ya no es observable de forma fiable por el cliente: la transacción pudo haberse confirmado en el servidor antes de que se perdiera o fallara la respuesta. La estrategia de reintentos de EF Core solo es segura para fallos transitorios ocurridos **antes** de iniciar el commit; una vez invocado `CommitAsync`, la implementación:

- marca el commit como intentado (`commitAttempted = true`), de modo que la excepción no vuelve a la estrategia de reintentos;
- limpia el `ChangeTracker` y ejecuta un rollback best-effort (`TryRollbackAsync`) que ignora el error de rollback porque la transacción pudo haberse confirmado o ya estar revertida;
- propaga `OperationCanceledException` sin envolverla;
- envuelve cualquier otra excepción del commit en `InvalidOperationException` con el mensaje `"La transacción no pudo confirmarse; el resultado es incierto y la operación no se reintentará automáticamente."` y conserva la excepción original como `InnerException`.

No se reintenta porque repetir la operación completa podría duplicar escrituras (producto, `StockLevel`, `InventoryMovement` y consumo del contador `TenantSequences`) aunque la primera ya se haya aplicado. La prueba de integración `ProductTransactionSafetyIntegrationTests.CreateProduct_FunctionalHttp_FailedResultRollsBackSkuCounterAndAmbiguousCommitIsNotReplayed` provoca el fallo después de que SQL Server confirmó mediante `FailAfterCommitInterceptor` y verifica que el commit solo se intentó una vez y que el producto persistido una sola vez.

### 2. Qué recibe el cliente

El `GlobalExceptionHandler` de la API no reconoce la `InvalidOperationException` como error de dominio y la mapea a una respuesta HTTP **500** `application/problem+json` genérica:

```text
status: 500
type: "https://tools.ietf.org/html/rfc9110#section-15.6.1"
title: "Error interno del servidor"
detail: "Ocurrió un error inesperado al procesar la solicitud."
correlationId: <id de la solicitud>
```

No se expone código de dominio (`Product.*`) ni detalle interno; la excepción original y su `InnerException` quedan en el log del servidor. El cliente no puede distinguir si la transacción se confirmó o no: el resultado de la operación es incierto y el reintento manual queda bajo responsabilidad del usuario.

### 3. Riesgo de duplicado al reintentar un alta con SKU automático

Si el usuario reintenta el alta después de recibir el 500:

- **SKU automático (sin `sku` en el cuerpo):** el nuevo `POST /api/v1/products` genera otro SKU con el contador del tenant (por ejemplo, el primer intento persistió `PRD-000001` y el reintento crea `PRD-000002`). No existe una clave de idempotencia que relacione ambos intentos, por lo que se crean dos productos distintos; si el alta incluía `initialStock`, también se duplican el stock inicial y el movimiento de inventario. El contador no se revierte cuando la transacción sí se confirmó, por lo que además pueden quedar huecos de numeración si el commit se revierte.
- **SKU manual:** el segundo intento normalmente choca con el índice único `(TenantId, Sku)` y devuelve `409 Product.SkuAlreadyExists`, pero esto no cubre el caso de SKU automático ni garantiza por sí solo que el cliente sepa si el primer intento tuvo éxito.
- En cualquier caso, el reintento del usuario no es seguro sin una forma de reconocer la operación original.

### 4. Deuda: verificación de éxito o clave de idempotencia

Queda pendiente resolver el reintento seguro de altas (y operaciones equivalentes) mediante una de estas estrategias, en un slice posterior con contrato y pruebas propias:

1. **Clave de idempotencia:** el cliente envía una clave estable por intento de alta (por ejemplo `Idempotency-Key`); la API persiste junto con la operación un registro de deduplicación (clave, tenant, huella del request y resultado/estado) dentro de la misma transacción. Un reintento con la misma clave devuelve el resultado original (o el estado de la operación) sin volver a ejecutar la escritura ni consumir un nuevo SKU.
2. **Verificación de éxito:** antes de ejecutar o al recibir un fallo ambiguo, consultar de forma determinista el estado persistido mediante un identificador de operación o una clave de negocio estable. Sin esa clave, la verificación no es posible para un alta con SKU automático.

Mientras esta deuda no se implemente, la API mantiene el comportamiento fail-safe de no reintentar automáticamente y el cliente debe tratar el 500 de commit ambiguo como resultado desconocido, no como fallo seguro de persistencia.

## Consecuencias

- La API prioriza la ausencia de escrituras duplicadas automáticas frente a la disponibilidad de reintentar el commit.
- El fallo de confirmación se observa como 500 genérico y requiere correlación con logs del servidor para diagnóstico.
- Los reintentos manuales de alta con SKU automático pueden duplicar productos y stock inicial; la mitigación definitiva queda registrada como deuda en este ADR.
