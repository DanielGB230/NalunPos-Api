# ADR 0023: Contrato Canónico de Roles, Resolución de Identidad Fail-Closed y Sesión de Autenticación bajo RLS

- **Estado:** Aceptado
- **Fecha:** 2026-11-11
- **Actualización:** 2026-12-01 — endurecimiento del login: anti-enumeración temporal y bloqueo progresivo por cuenta (F1.I.1); acotado del contador/exponente y reset condicional (F1.I.1.c).
- **Actualización:** 2026-12-04 — deuda del hasher (parámetros Argon2id en `Verify`) **cerrada en F1.J.0**: parseo PHC, derivación con los parámetros del hash y rehash transparente al login.
- **Actualización:** 2026-12-05 — el rehash transparente deja de pasar por `User.UpdatePassword` y usa `User.RehashPassword`; se documenta la distinción rehash/cambio de contraseña y se añade guarda de arquitectura (F1.J.0.1).
- **Contexto:** Durante la auditoría de seguridad previa a la integración con el frontend (`NalunPos-Front`), se identificaron vulnerabilidades y acoplamientos críticos en la emisión del contrato de sesión y en la gestión de roles bajo Row-Level Security (RLS) en SQL Server 2022:
  1. `ITokenGenerator` conservaba un overload legado (`GenerateToken(User)`) que emitía el literal `"User"` y omitía `ClaimTypes.Role` para los roles operativos de tenant (`TenantAdmin`, `Supervisor`, `InventoryManager`, `Cajero`), mientras `LoginResponse` tampoco exponía el nombre canónico del rol.
  2. **Riesgo crítico P1 (escalación por colisión de nombre / `RoleId` insuficiente):** Un rol personalizado de tenant llamado `"SuperAdmin"` (con variaciones de mayúsculas o espacios) o una combinación inconsistente `SuperAdminRoleId` + `TenantId != null` podía inducir confusión entre roles de plataforma y de tenant.
  3. El aprovisionamiento de roles de sistema estaba fragmentado: `DefaultRoleSeeder` definía los 4 roles con sus permisos solo para tests, mientras `CreateTenantCommandHandler` creaba únicamente `TenantAdmin` y `Cajero` sin permisos.
  4. `AuthUserLookup` mezclaba consulta cross-tenant con un `try/catch (InvalidOperationException)` implícito para tolerar `InMemory`, duplicando SQL crudo y sin garantizar el cierre balanceado de conexión y la restauración previa del `SESSION_CONTEXT`.
  5. En HTTP, los callbacks de `HybridCache.GetOrCreateAsync` se ejecutan bajo `ExecutionContext.SuppressFlow()`, donde `IHttpContextAccessor.HttpContext` es `null`, requiriendo preservar la identidad del request sin efectos laterales en los getters ni snapshots mutables en `CurrentTenantContext`.

---

## Decisión

### 1. Nombres Canónicos de Roles, Reserva Estricta y Guardas Roslyn
- **Constantes únicas en Dominio:**
  - Plataforma: `PlatformRoles.SuperAdmin` (`"SuperAdmin"`).
  - Tenant: `TenantRoles.TenantAdmin` (`"TenantAdmin"`), `TenantRoles.Supervisor` (`"Supervisor"`), `TenantRoles.InventoryManager` (`"InventoryManager"`), `TenantRoles.Cajero` (`"Cajero"`).
- **Conjuntos congelados e insensibles a mayúsculas/espacios (`Pos.Domain.Common.RoleNames`):**
  - `RoleNames.TenantSystem` (`FrozenSet<string>` con `StringComparer.OrdinalIgnoreCase`) y `RoleNames.Reserved` (`PlatformRoles.SuperAdmin` + `TenantSystem`).
  - `RoleNames.IsReserved(string? name)` y `RoleNames.IsTenantSystemRole(string? name)` aplican `Trim()` previo con comparación `OrdinalIgnoreCase`.
- **Gobernanza sintáctica en `Pos.Architecture.Tests` (`RoleGovernanceTests` + `ReservedRoleLiteralScanner`):**
  - Prohibido usar literales reservados de rol en código de producción (`src/`) fuera de `PlatformRoles.cs` y `TenantRoles.cs`, con ratchet sellado permanentemente en `0`.

### 2. Aprovisionamiento Único y Factorías de Dominio en `Role`
- **Catálogo único (`Pos.Application.Common.Authorization.DefaultTenantRoleCatalog`):** Define `IReadOnlyList<TenantRoleDefinition> All` como única fuente de verdad (nombre canónico vía `TenantRoles`, descripción y permisos) consumida tanto por `CreateTenantCommandHandler` en producción como por `DefaultRoleSeeder` en pruebas/siembra idempotente.
- **Factorías de `Role` en Dominio:**
  - `Role.Create(...)`: exclusivo para roles personalizados del tenant; rechaza con `DomainException` cualquier nombre que satisfaga `RoleNames.IsReserved(...)`.
  - `Role.CreateSystemRole(...)`: exclusivo para los 4 roles de sistema del tenant; exige `TenantGuard.RequireTenantId(...)` y valida pertenencia a `RoleNames.TenantSystem`, normalizando al nombre canónico exacto.
  - `Role.CreatePlatformRole(...)`: exclusivo para `SuperAdmin`; exige `id == Role.SuperAdminRoleId`, `tenantId == PlatformScope.TenantId` y `name == PlatformRoles.SuperAdmin` (`StringComparison.Ordinal`).

### 3. Resolución Estricta de `SuperAdmin` (Cierre de P1 en Todas las Capas)
- Un usuario es **`SuperAdmin` de plataforma únicamente cuando se cumplen de manera simultánea**: `user.RoleId == Role.SuperAdminRoleId` **y** `user.TenantId == null`.
- **Defensa en profundidad capa por capa:**
  - **Dominio:** `User.ChangeRole` impide asignar `Role.SuperAdminRoleId` a cualquier usuario con `TenantId`; `Role.Create` bloquea nombres reservados.
  - **Aplicación:** `CreateRoleCommandValidator` (error code `RoleErrorCodes.NameReserved` = `"role.name_reserved"`) y `CreateRoleCommandHandler` rechazan crear roles con nombre reservado; `UpdateUserRoleCommandHandler` exige coincidencia exacta con `tenantId` del contexto y rechaza explícitamente `Role.SuperAdminRoleId`.
  - **Infraestructura (`AuthUserLookup`):** Si `user.RoleId == Role.SuperAdminRoleId || !user.TenantId.HasValue` fuera de la combinación válida `(SuperAdminRoleId, null)`, falla cerrado retornando `null` (HTTP `401`). Para usuarios de tenant, tras resolver el rol bajo `TenantId`, si el nombre de rol está vacío o equivale a `PlatformRoles.SuperAdmin` (`OrdinalIgnoreCase`), también falla cerrado retornando `null` (`401`).
  - **Infraestructura (`JwtTokenGenerator`):** Falla cerrado con `InvalidOperationException` ante cualquier combinación inconsistente entre `user.RoleId`, `roleName` y `user.TenantId`.

### 4. Contrato Estable HTTP y JWT (`ITokenGenerator`, `JwtTokenGenerator`, `LoginResponse`)
- **`ITokenGenerator` (`Pos.Application.Common.Interfaces`)** expone **un único método**:
  ```csharp
  string GenerateToken(User user, string roleName);
  ```
- **`JwtTokenGenerator`:** Rechaza `user == null` (`ArgumentNullException`) y `roleName` nulo, vacío o en blanco (`ArgumentException.ThrowIfNullOrWhiteSpace`). Emite exactamente estos claims (con expiración de 60 minutos vía `TimeProvider`):
  - `ClaimTypes.NameIdentifier` (`user.Id`)
  - `ClaimTypes.Email` (`user.Email.Value`)
  - `ClaimTypes.Name` (`user.FullName`)
  - `"roleId"` (`user.RoleId`)
  - `ClaimTypes.Role` (nombre canónico normalizado)
  - `"tenantId"` (`user.TenantId`, **únicamente** para usuarios de tenant; **jamás** emitido para `SuperAdmin`).
- **`LoginResponse`:**
  ```csharp
  public sealed record LoginResponse(
      string Token,
      Guid UserId,
      Guid RoleId,
      string Role,
      string Email,
      string FullName,
      Guid? TenantId,
      DateTime ExpiresAtUtc);
  ```

### 5. Sesión de Autenticación (`IAuthenticationSessionScope`) y Contexto HTTP sin Efectos Laterales
- **Autenticación bajo RLS (`IAuthenticationSessionScope` / `SqlServerAuthenticationSessionScope`):**
  - Cero `try/catch (InvalidOperationException)` ni condicionales de proveedor en `src/Pos.Infrastructure/Authentication/` (protegido por `AuthenticationGovernanceTests` con ratchet en `0`).
  - `SqlServerAuthenticationSessionScope` registra el estado inicial de la conexión y los valores previos de `SESSION_CONTEXT('TenantId')` y `SESSION_CONTEXT('IsSuperAdmin')`:
    1. Activa `AllowGlobalUserLookup = 1` solo durante la consulta de `Users` por email mediante `ElevateGlobalUserLookupAsync` + `await using`; el reset ocurre al disponer la elevación con `CancellationToken.None` y nunca enmascara la excepción primaria (ADR 0030 §6).
    2. Para usuarios de tenant, fija `AllowGlobalUserLookup = 0`, `IsSuperAdmin = 0` y `TenantId = user.TenantId` mediante `SetTenantScopeAsync` para resolver el `Role` bajo RLS real de SQL Server.
    3. Al disponer (`DisposeAsync`), restaura los valores previos de `SESSION_CONTEXT` (forzando `AllowGlobalUserLookup = 0`) y cierra la conexión solo si estaba cerrada al inicio; si el restablecimiento falla, cierra la conexión también cuando era ajena (fail-closed; ADR 0030 §6).
- **Resolución HTTP explícita y getters puros (`ExecutionContext.SuppressFlow()` de `HybridCache`):**
  - `TenantClaimsResolver` (`Pos.Infrastructure.Multitenancy`) constituye la fuente única de parseo de `HttpContext.Items["TenantId"]` y claims (`tenantId`, `tenant_id`, `tid`), devolviendo `(Guid? TenantId, bool IsSuperAdmin)` donde `IsSuperAdmin = user.IsInRole(PlatformRoles.SuperAdmin) && TenantId is null`.
  - `TenantResolutionMiddleware` valida `context.User.Identity?.IsAuthenticated == true`, resuelve con `TenantClaimsResolver` y fija el estado explícitamente en el scope DI mediante `ITenantSetter.SetTenantId` / `SetSuperAdmin` (y `context.Items["TenantId"]` si hay tenant). Los requests anónimos no reciben estado manual (`TenantId = null`, `IsSuperAdmin = false`).
  - `CurrentTenantContext` expone getters **puros y sin efectos laterales** (`_hasManualTenantId` desambigua `SetTenantId(null)` de contexto sin fijar). Al haberse fijado en el scope DI antes de la ejecución de handlers/caché, los callbacks de `HybridCache.GetOrCreateAsync` bajo `ExecutionContext.SuppressFlow()` (donde `HttpContext == null`) preservan el contexto correcto para `PosDbContext` y `TenantSessionContextInterceptor`.

### 6. Convención de `ValidationResultFactory` para Códigos Específicos
- En `Pos.Application.Common.Validation.ValidationResultFactory.CreateError`:
  - Cuando existe **exactamente un fallo** (`failureList.Count == 1`) con un único `ErrorCode` personalizado que contiene punto (`'.'`, p. ej. `RoleErrorCodes.NameReserved = "role.name_reserved"`), el `DomainError.Code` resultante promueve ese código específico y `PosProblemDetailsFactory` lo serializa en `extensions["code"]` del `ProblemDetails` RFC 9457 (además del detalle en `errors`).
  - En validaciones múltiples o genéricas se mantiene `Validation.Error`.

### 7. Contrato Estricto hacia `NalunPos-Front` (Fail-Closed)
- `NalunPos-Front` debe basar el acceso y los privilegios de UI exclusivamente en el campo canónico `Role` de `LoginResponse` y/o el claim `role` (`ClaimTypes.Role`) del JWT validado en servidor:
  - **Roles canónicos reconocidos:** `SuperAdmin`, `TenantAdmin`, `Supervisor`, `InventoryManager`, `Cajero`.
  - **Política Fail-Closed:** Si el rol está ausente, vacío, nulo o no coincide con uno de los nombres canónicos esperados para el módulo/vista, el frontend debe otorgar **cero privilegios** y denegar el acceso al módulo.

### 8. Endurecimiento del Login: Anti-Enumeración Temporal y Bloqueo Progresivo por Cuenta

#### 8.1 Anti-enumeración por tiempo
- **Problema:** responder de inmediato cuando el email no existe (o el usuario está inactivo o bloqueado) permite inferir la existencia de la cuenta midiendo el tiempo de respuesta, incluso con un mensaje genérico.
- **Diseño:**
  - `IDummyPasswordHash` (Application) expone un único `PasswordHash`; `DummyPasswordHash` (Infrastructure) es **singleton** y calcula el hash una sola vez, de forma perezosa y thread-safe, con `IPasswordHasher.HashPassword` (mismos parámetros Argon2id: `m=65536`, `t=3`, `p=1`). No hay literales de hash sueltos ni parámetros duplicados.
  - `LoginCommandHandler` ejecuta `IPasswordHasher.Verify` **exactamente una vez** en todos los caminos: usuario inexistente, inactivo y bloqueado verifican contra el hash ficticio; el usuario existente y no bloqueado verifica contra su hash real.
  - La respuesta es idéntica en todos los casos: HTTP `401` con `code = "Auth.InvalidCredentials"`.
  - Las pruebas unitarias asertan **qué hash** se verificó (identidad del `PasswordHash` inyectado), nunca tiempos reales; la integración solo compara el contrato HTTP (mismo status y mismo `code`) para usuario desconocido y contraseña incorrecta.

#### 8.2 Bloqueo progresivo por cuenta
- **Persistencia:** `Users.FailedLoginAttempts` (`int NOT NULL DEFAULT 0`) y `Users.LockoutEndUtc` (`datetime2 NULL`), migración `AddUserLoginLockout`. No se crea una tabla de intentos: una fila por cuenta ya está cubierta por la política RLS existente.
- **Política configurable (`LoginLockout`):** `LoginLockoutOptions` con `MaxFailedAttempts = 5`, `BaseLockoutSeconds = 60`, `GrowthFactor = 2.0`, `MaxLockoutSeconds = 900`. Se valida con DataAnnotations + `IValidatableObject` (el tope nunca puede ser menor que la base) y se registra con `ValidateOnStart()`; `IStartupValidator.Validate()` detiene el arranque antes de cualquier acceso a base de datos (ADR 0035).
- **Evaluación:** `User.IsLockedOutAt(utcNow)` compara `LockoutEndUtc` contra `TimeProvider`; un bloqueo vencido no bloquea y el contador **solo se reinicia con un login exitoso**. Un intento fallido durante un bloqueo vigente no se registra ni se audita.
- **Duración:** `base * growth^(nuevoConteo - umbral)`, acotada a `MaxLockoutSeconds`; con `GrowthFactor <= 1` se usa la duración base. El cálculo vive en la sentencia SQL, no duplicado en C#.
- **Contador y exponente acotados:** el contador persistido se limita en la propia sentencia a `MaxFailedAttempts + exponente de saturación`, donde el exponente de saturación es el menor `n` con `base * growth^n >= MaxLockoutSeconds` (0 si `base >= tope`). Con `GrowthFactor > 1` el `POWER` nunca recibe un exponente mayor que ese punto y, al alcanzarlo, se devuelve `MaxLockoutSeconds` sin evaluar `POWER`; con `GrowthFactor <= 1` se usa la base y el contador se acota a `int.MaxValue - 1`. Así ningún `GrowthFactor` validado (1.0–10.0) ni ningún contador persistido puede provocar desbordamiento `float`/`int` ni superar el tope.
- **Atomicidad (`ILoginLockoutStore` / `LoginLockoutStore`):** el incremento y el cálculo del fin de bloqueo se ejecutan en **una única sentencia `UPDATE`** que evalúa los valores originales de la fila. Dos intentos concurrentes no pueden perder incrementos ni sobrescribirse; no hay lectura-modificación-escritura en aplicación ni locks distribuidos. `ResetAsync` reinicia contador y bloqueo en otro `UPDATE` único y **condicional**: solo escribe si `FailedLoginAttempts <> 0` o `LockoutEndUtc IS NOT NULL`, de modo que un login limpio no toca la fila ni altera `UpdatedAtUtc`.
- **RLS:** el login ocurre sin tenant resuelto; el store usa la elevación acotada `IAuthenticationSessionScope.BeginAsync` + `ElevateGlobalUserLookupAsync` (F1.G.12) y, para auditar a un usuario de tenant, `SetTenantScopeAsync`. No se reintroducen `Enable`/`Disable` ni rutas de escape nuevas.
- **Auditoría:** `AuditLogs` con `TableName = "Users"`, `Action = Update`, `TenantId` del usuario (o `PlatformScope.TenantId` para SuperAdmin) y `NewValues` limitado a `FailedLoginAttempts` y `LockoutEndUtc`. No contiene email, contraseña ni hash.
- **Tiempo:** `TimeProvider` en handler, store y agregado; nunca `DateTime.UtcNow`.

#### 8.3 Tabla de decisiones

| Decisión | Alternativa descartada | Motivo |
| --- | --- | --- |
| Hash ficticio inyectado como singleton | Comparar contra un literal o saltar la verificación | Coste Argon2id equivalente en todos los caminos sin recalcular el hash por petición |
| `UPDATE` atómico único con `DATEADD`/`POWER` | Leer, calcular en C# y `SaveChanges` | Evita *lost updates* y bloqueos de aplicación bajo concurrencia real |
| Estado de bloqueo en `Users` | Tabla separada de intentos | Una fila por cuenta, sin `join`, reutiliza la política RLS existente |
| Bloqueo progresivo con tope | Bloqueo fijo o bloqueo indefinido | Frena la fuerza bruta sin permitir un bloqueo permanente de la cuenta |
| Reinicio solo en login exitoso | Reinicio por ventana temporal | Impide que el atacante “espere” para rearmar el contador |
| Mismo `401` genérico para inexistente, inactivo y bloqueado | Mensaje específico de bloqueo | No confirma la existencia ni el estado de la cuenta |
| Auditoría solo al activar/renovar bloqueo vigente | Auditar cada intento fallido | Evita inundar `AuditLogs` durante un ataque de fuerza bruta |
| Acotar contador y exponente en la sentencia | Confiar solo en el rate limiting y dejar `POWER` sin tope | Evita desbordamientos aritméticos con contadores extremos y mantiene el tope contractual |
| `ResetAsync` condicional en la misma sentencia | `UPDATE` incondicional en cada login exitoso | Sin escrituras ni cambios de `UpdatedAtUtc` en logins limpios |

#### 8.4 Riesgo de bloqueo malicioso (DoS) y mitigación
- **Alcance exacto del tope:** `MaxLockoutSeconds` acota la duración de **cada** bloqueo, **no** la indisponibilidad total de la cuenta. Tras cada expiración, un único fallo vuelve a bloquearla, porque el contador solo se reinicia con un login exitoso. Un atacante que conoce el correo puede, por tanto, **renovar el bloqueo indefinidamente** con un intento por ventana.
- **Por qué es inherente:** cualquier bloqueo por cuenta que no pueda distinguir al titular del atacante permite esa negación de servicio dirigida. El tope reduce el coste de intentos del atacante y la ventana de cada bloqueo, pero no elimina el riesgo.
- **Qué lo mitiga hoy:** rate limiting por IP de `/auth/login` (`AuthPolicy`) que encarece y hace visible el ataque desde un origen; respuesta `401` genérica que no confirma que el bloqueo se produjo; el estado es por cuenta y no global, así que no degrada al resto del tenant; el tope permite al titular recuperar el acceso en cuanto el atacante cesa; no se audita cada intento durante un bloqueo vigente (sin amplificación de escritura).
- **Backlog declarado (F1.I.3):** MFA y flujo de recuperación/desbloqueo de cuenta; evaluación de un bloqueo por combinación cuenta+IP en lugar de cuenta global; monitoreo y alertas de picos de bloqueo para distinguir fuerza bruta de DoS dirigido.
- **Residuo de tiempo del camino de contraseña errónea:** cuando el usuario existe y la contraseña es incorrecta, tras Argon2id se ejecuta el `UPDATE` atómico y, si se activa o renueva un bloqueo, un `SELECT` adicional para la auditoría. El camino inexistente/inactivo/bloqueado no paga esos round-trips. Se acepta porque Argon2id (`m=64 MiB`, `t=3`) domina el tiempo (decenas de ms) frente a los round-trips locales (sub-ms), el atacante no puede aislar ese residuo con la variabilidad de la red, y eliminarlo exigiría escribir estado también en el camino inexistente (creando otra señal o amplificación de escritura). La diferencia observable queda además amortiguada porque la auditoría solo se escribe al activar/renovar un bloqueo, no en cada fallo.
- **Decisión aceptada:** se prioriza proteger la credencial frente a la disponibilidad individual de una cuenta; el tope acota cada ventana y el riesgo residual de renovación queda registrado con su plan de mitigación en F1.I.3.

#### 8.5 Rehash transparente vs. cambio de contraseña

- **Métodos de dominio distintos:** `User.RehashPassword(PasswordHash)` y `User.UpdatePassword(PasswordHash, TimeProvider)` no son intercambiables.
  - `RehashPassword` **solo reemplaza el hash**. No emite eventos de dominio, no actualiza `UpdatedAtUtc` y no dispara los efectos de un cambio real de credencial (auditoría y revocación de sesiones que añadirá F1.J.1).
  - `UpdatePassword` representa un **cambio de contraseña real**: actualiza `UpdatedAtUtc` y es el punto donde F1.J.1 enganchará revocación de sesiones y auditoría.
- **Uso:** `LoginCommandHandler` usa `RehashPassword` tras verificar la contraseña y antes de emitir el refresh token, en el mismo `SaveChanges`. `SuperAdminSeeder` usa `UpdatePassword` porque sincronizar el secreto configurado del SuperAdmin es una rotación real de credencial.
- **Por qué `RehashPassword` no actualiza `UpdatedAtUtc`:** `UpdatedAtUtc` se expone en `UserDto`/OpenAPI como la última modificación de la cuenta. Un rehash es una migración interna y transparente que ningún actor solicitó; marcarla como modificación produciría una edición fantasma visible para clientes y auditoría. El delta persistido del rehash queda reducido a la columna `PasswordHash`, sin alterar el resto de la fila ni el contrato HTTP del login.
- **Pruebas:** dominio verifica reemplazo del hash, rechazo de hash nulo y que `UpdatedAtUtc` permanece intacto (contrastado con `UpdatePassword`); el handler verifica que el rehash no deja `UpdatedAtUtc`; una regla de `Pos.Architecture.Tests` (`UpdatePassword_MustOnlyBeCalledFrom_RealPasswordChangeOrResetFlows`) impide que `UpdatePassword` vuelva a usarse fuera de un cambio/restablecimiento real, con la excepción documentada del `SuperAdminSeeder`.

---

## Consecuencias

- **Positivas:**
  - Eliminación total de roles ambiguos (`"User"`), colisiones de nombres reservados y vectores de escalación hacia `SuperAdmin`.
  - Contrato único de emisión JWT (`ITokenGenerator.GenerateToken(User, string)`) verificado en pruebas unitarias e integración HTTP real contra SQL Server 2022 con RLS.
  - Desacoplamiento limpio entre obtención de identidad (`TenantResolutionMiddleware` + `TenantClaimsResolver`), fijación explícita por scope (`ITenantSetter`) y lectura pura sin efectos laterales (`CurrentTenantContext`), compatible con `HybridCache` y background workers.
  - El login paga un coste Argon2id equivalente aunque la cuenta no exista, esté inactiva o bloqueada, y la fuerza bruta queda acotada por un bloqueo progresivo persistido y atómico, verificado contra SQL Server real, incluida la concurrencia.
- **Negativas / Trade-offs aceptados:**
  - El bloqueo por cuenta permite una indisponibilidad dirigida renovable (ver §8.4): `MaxLockoutSeconds` acota cada bloqueo, no la renovación; el rate limiting por IP lo encarece y el riesgo residual queda como backlog de F1.I.3.
  - `IPasswordHasher` pasa a registrarse como singleton (es stateless) para compartir el hash ficticio precalculado; los consumidores que dependían de su ciclo scoped deben asumir que no mantiene estado por petición.
  - `TenantResolutionMiddleware` pasa a formar parte de la lista blanca explícita de `SetSuperAdmin` en `Pos.Architecture.Tests` junto a `OutboxProcessorBackgroundService` y `PendingInvoicePlatformReader`, al ser el único punto HTTP autorizado para propagar identidad de plataforma ya validada desde el JWT.
  - Los roles personalizados creados por tenants distintos a los 4 canónicos (`TenantAdmin`, `Supervisor`, `InventoryManager`, `Cajero`) recibirán en `LoginResponse.Role` su nombre propio; el frontend aplicará política *fail-closed* si espera un rol canónico de sistema.
  - **Deuda técnica (parámetros Argon2id en `Verify`) — cerrada en F1.J.0:** `PasswordHasher.VerifyPassword` parsea ahora `m`/`t`/`p`/versión del hash PHC y deriva con esos valores, nunca con constantes del proceso; el parseo está separado de la derivación para que una excepción de infraestructura se propague en vez de convertirse en «contraseña incorrecta». `NeedsRehash` detecta hashes con coste inferior a la política vigente y `LoginCommandHandler` los rehashea tras el login exitoso, dentro de la misma transacción que persiste el refresh token. Un hash emitido con otros parámetros ya verifica correctamente y el coste puede rotarse de forma gradual.

