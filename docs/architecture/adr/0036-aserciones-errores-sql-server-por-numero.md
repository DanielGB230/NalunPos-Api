# ADR 0036: Aserciones de errores de SQL Server por número, independientes del idioma

## Estado

Aceptado.

## Contexto

Las pruebas de aislamiento entre tenants verificaban el resultado de las políticas de Row-Level Security comparando texto del mensaje de `SqlException`:

```csharp
Assert.Contains("block predicate", exRole.InnerException?.Message ?? exRole.Message, StringComparison.OrdinalIgnoreCase);
```

SQL Server localiza los mensajes según el idioma de la sesión o de la instancia. En una instancia con idioma predeterminado `Español` (LCID 3082, SQL Server 2022 16.0.1220.3) el mismo bloqueo produce:

```text
SqlException.Number=33504 State=1 Class=16
La operación intentada falló debido a que el objeto de destino 'PosIntegrationTests.dbo.Roles'
tiene un predicado de bloqueo en conflicto con esta operación...
```

El bloqueo cross-tenant funciona igual, pero la aserción falla porque el mensaje no contiene `block predicate`. La misma operación con `SET LANGUAGE us_english` devuelve exactamente el mismo número (33504) y el texto en inglés, lo que confirma que el número es el dato estable y el texto el dato traducible.

El problema no era exclusivo de esa aserción: `TenantIsolationIntegrationTests` y `RowLevelSecurityIntegrationTests` también comparaban fragmentos de mensaje (`FOREIGN KEY`, nombres de restricciones `CK_*` / `FK_*`). Los identificadores de restricción no se traducen, pero seguían dependiendo de leer el texto de la excepción y no había ninguna regla que impidiera introducir nuevas aserciones traducibles.

## Decisión

### 1. Comparar `SqlException.Number`, nunca el texto

- **`tests/Pos.IntegrationTests/Support/SqlServerErrorNumbers.cs`**: única fuente de verdad de los números esperados.
  - `BlockPredicateViolation = 33504`.
  - `ConstraintViolation = 547`.
- **`tests/Pos.IntegrationTests/Support/SqlExceptionAssert.cs`**: única puerta de entrada para inspeccionar excepciones de base de datos. Recorre `InnerException` hasta encontrar `SqlException`, compara `Number` y expone `AssertBlockPredicateViolation` y `AssertConstraintViolation`.
- Las aserciones de las pruebas se reducen a una llamada al helper; la operación, el resultado esperado y la fuerza de la prueba de aislamiento no cambian.

### 2. Identificador de restricción como única lectura de texto permitida

`SqlException` no expone el nombre de la restricción como propiedad. Para no debilitar las pruebas de `CHECK`/`FOREIGN KEY` (varias restricciones comparten el número 547), `AssertConstraintViolation` compara además el identificador de la restricción (`CK_Users_PlatformRole`, `FK_Users_Roles_TenantId_RoleId`, `CK_CashRegisters_BranchId_NotEmpty`). Un identificador de objeto del esquema no se localiza y nunca cambia con el idioma. Esta lectura está confinada al helper para que el escáner la supervise en un solo punto.

### 3. Guarda de arquitectura

- **`tests/Pos.Architecture.Tests/Support/SqlExceptionMessageAssertionScanner.cs`**: escáner Roslyn (mismo mecanismo que el resto de guardas de ADR 0016) que detecta invocaciones a `Assert` con acceso a `.Message` sobre variables, parámetros o `catch` de `DbException`, `DbUpdateException`, `DbUpdateConcurrencyException` o `SqlException`.
- **`tests/Pos.Architecture.Tests/SqlErrorAssertionGovernanceTests.cs`**: una prueba recorre `tests/Pos.IntegrationTests` y falla si encuentra una aserción de ese tipo fuera de `Support/SqlExceptionAssert.cs`; pruebas sintéticas cubren `Assert.Contains`, `Assert.True`, `catch (SqlException)`, `DbException` crudo y cadenas con `InnerException?.Message`, y verifican que no se marcan excepciones propias ni mensajes de DTOs.
- El escáner no necesita modelo semántico: identifica el tipo por nombre sintáctico y sigue la raíz de la expresión (`ex.InnerException?.Message ?? ex.Message`, `sql!.Message`, casts y `as`).

### 4. Referencias oficiales

- Error 33504 (block predicate de Row-Level Security): «Database Engine events and errors (31000 to 41399)», <https://learn.microsoft.com/sql/relational-databases/errors-events/database-engine-events-and-errors-31000-to-41399>.
- Error 547 (violación de restricción `CHECK`/`FOREIGN KEY`): «Database Engine events and errors (0 to 999)», <https://learn.microsoft.com/sql/relational-databases/errors-events/database-engine-events-and-errors-0-to-999>.
- Comportamiento de los block predicates: «Row-Level Security», <https://learn.microsoft.com/sql/relational-databases/security/row-level-security> («any operations that violate the predicate will fail with an error»).

## Alternativas consideradas y desechadas

| Alternativa | Razón de descarte |
|-------------|-------------------|
| Ejecutar las pruebas con `SET LANGUAGE us_english` | Requiere permisos y una conexión controlada por la prueba; oculta el defecto en instalaciones localizadas y no impide que vuelva a introducirse |
| Comparar `SqlException.State` o `Class` | No identifican la causa: `State` varía con la sentencia y `Class` es la severidad |
| Comparar el texto del mensaje con varias traducciones | Crece sin límite, se rompe con nuevas versiones y no aporta precisión sobre el número |
| Eliminar la comprobación del nombre de restricción y dejar solo 547 | Debilita la aserción: cualquier `CHECK`/`FK` de la tabla satisfaría la prueba |
| Regex o análisis de texto plano | Falsos positivos/negativos con comentarios y cadenas; descartado por ADR 0016 |

## Consecuencias

### Positivas

- Las pruebas de aislamiento pasan con SQL Server en cualquier idioma; el número 33504 se verificó empíricamente en español y en inglés.
- Una regla automática impide reintroducir aserciones dependientes de texto traducible en `Pos.IntegrationTests`.
- La fuerza de las pruebas de seguridad se mantiene: misma operación, mismo bloqueo esperado y, además, restricción concreta verificada.

### Negativas y límites aceptados

- El escáner es sintáctico: no resuelve alias de tipos ni variables intermedias ajenas a la cadena de excepción. Cubre el patrón real del repositorio y las variantes documentadas en sus pruebas.
- `SqlException.Number` es estable para una causa, pero SQL Server puede añadir nuevos números para causas nuevas; se declaran en `SqlServerErrorNumbers` y se documentan con su referencia oficial.
- Sin cambios en código de producción, OpenAPI ni paquetes.
