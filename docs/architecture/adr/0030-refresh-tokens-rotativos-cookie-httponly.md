# ADR 0030: Refresh Tokens Rotativos con Cookie HttpOnly y Detección de Reuso por Familia

- **Estado:** Aceptado
- **Fecha:** 2026-11-19
- **Actualización:** 2026-12-04 — F1.J.0: `POST /auth/refresh` pasa a una política de rate limiting propia (`RefreshPolicy`); valores y justificación en §3.1.
- **Actualización:** 2026-12-11 — F1.J.1: la cookie y las operaciones de sesión se separan por audiencia (`Origin`); ver ADR 0041.
- **Contexto:** Implementación de F1.G para completar el sistema de autenticación con refresh tokens rotativos, cookie HttpOnly `nalunpos_rt`, endpoints `POST /api/v1/auth/refresh`, `POST /api/v1/auth/logout`, `GET /api/v1/auth/me`, y migración del modelo de datos.

## Decisión

### 1. Refresh Token Rotativo (Rotating Refresh Tokens)
- **Token opaco de 256 bits** generado con `RandomNumberGenerator` (claro, solo para transporte en cookie).
- **Solo hash SHA-256** se persiste en BD (`RefreshTokens.TokenHash`, `CHAR(64)`).
- **Familia de tokens** (`FamilyId`): cada login crea una nueva familia; cada refresh rota el token dentro de la misma familia.
- **Revocación atómica**: el token actual se revoca y el nuevo se inserta en la misma transacción (`ExecuteUpdateAsync` condicional + `INSERT`).
- **Detección de reuso**: si un token ya revocado se presenta de nuevo → se revoca **toda la familia** (`ReuseDetected`) y se retorna 401. La rotación concurrente dentro de la ventana de tolerancia se rige por el ADR 0031 (409 `Auth.RefreshConcurrent`, sin revocar la familia).
- **Vigencia configurable** (`RefreshTokenDays`, default 7) vía `RefreshTokenOptions` con `ValidateDataAnnotations().ValidateOnStart()`.
- **Vigencia absoluta de la familia** (`FamilyExpiresAtUtc`): el primer token la fija como `CreatedAtUtc + FamilyAbsoluteDays` (default 30) y todos los rotados la heredan. La expiración deslizante de cada token nunca la supera (ADR 0033).

### 2. Cookie HttpOnly por audiencia
- **Nombre**: `nalunpos_rt` para la Web del tenant y `nalunpos_admin_rt` para el Admin de plataforma (configurables mediante `Auth:Audiences`; ADR 0041).
- **Atributos**: `HttpOnly`, `SameSite=Strict`, `Path=/api/v1/auth`.
- **Secure**: `true` fuera de Development; `SameAsRequest` en Development.
- **Max-Age**: calculado desde el vencimiento **efectivo** del token emitido (`ExpiresAtUtc − ahora`), que puede estar recortado por la vigencia absoluta de la familia; mínimo 1 segundo y nunca negativo (ADR 0033).
- **Limpieza en error**: solo se borra la cookie de la audiencia actual con `Auth.RefreshTokenInvalid`. Los errores recuperables (403 por audiencia o estado de tenant, 401 `Auth.UserInvalid`, 409 `Auth.RefreshConcurrent` y fallos de login) conservan la cookie (ADR 0032/0041).
- **Logout**: borra únicamente la cookie de la audiencia resuelta, de forma idempotente (204 aunque no exista).

### 3. Endpoints
| Endpoint | Auth | Descripción |
|---|---|---|
| `POST /api/v1/auth/login` | `AllowAnonymous` + RateLimit `AuthPolicy` | `Origin` → audiencia; credenciales → 200 `LoginResponse` + cookie de esa audiencia; 400 `Auth.AudienceUnresolved`; 403 `Auth.AudienceMismatch` |
| `POST /api/v1/auth/refresh` | `AllowAnonymous` + RateLimit `RefreshPolicy` | Lee solo la cookie de la audiencia → **valida audiencia/usuario/rol/tenant fail-closed** → rota token → 200 `LoginResponse` + nueva cookie; 400 si `Origin` no resuelve; 403 de audiencia sin consumir ni limpiar; 403 de tenant sin limpiar; 401 `Auth.UserInvalid` sin limpiar; 401 + revocación familia si reuso; 401 + limpieza si token inválido/expirado |
| `POST /api/v1/auth/logout` | `AllowAnonymous` + RateLimit `AuthPolicy` | Revoca token de la cookie de la audiencia (si existe) → borra solo esa cookie → 204 idempotente; 400 si `Origin` no resuelve |
| `GET /api/v1/auth/me` | `Authorize` | Resuelve identidad desde claims JWT → 200 `CurrentUserResponse` (`userId`, `roleId`, `role`, `email`, `fullName`, `tenantId`); 401 si claims incompletos/inconsistentes (fail-closed ADR 0023) |

#### 3.1 Rate limiting de autenticación (F1.J.0)

`refresh` tiene una política **propia** (`RefreshPolicy`, particionada por IP) separada de `AuthPolicy` (login/logout, también por IP). Compartir una sola cuota obligaba a elegir entre dos riesgos opuestos: si se dimensionaba para el refresco automático, quedaba demasiado holgada para frenar la fuerza bruta de credenciales; si se dimensionaba para el login, el tráfico legítimo de refresco la agotaba.

| Política | Endpoints | Producción | Testing | Justificación |
|---|---|---|---|---|
| `AuthPolicy` | `login`, `logout` | 10/min por IP | 5/min | Superficie de adivinación de credenciales; `logout` comparte cuota porque es idempotente y barato. |
| `RefreshPolicy` | `refresh` | 30/min por IP | 4/min | Renovación silenciosa: una pestaña o cliente puede refrescar al expirar el access token, y varias sesiones pueden compartir IP (NAT). 30/min absorbe ese patrón sin abrir una vía de fuerza bruta sobre el token opaco. |

Las pruebas de integración usan valores deliberadamente distintos (`AuthPolicy=5`, `RefreshPolicy=4`) y verifican que agotar una cuota **no** bloquea la otra, en ambos sentidos. Un 429 siempre es `application/problem+json` con `Retry-After` (ADR 0037).

### 4. Modelo de Datos (`RefreshTokens`)
```sql
CREATE TABLE RefreshTokens (
    Id UNIQUEIDENTIFIER PRIMARY KEY,
    UserId UNIQUEIDENTIFIER NOT NULL,
    TokenHash CHAR(64) NOT NULL UNIQUE,
    FamilyId UNIQUEIDENTIFIER NOT NULL,
    ReplacedByTokenHash CHAR(64) NULL,
    RevokedReason NVARCHAR(100) NULL,
    CreatedAtUtc DATETIME2 NOT NULL,
    ExpiresAtUtc DATETIME2 NOT NULL,
    FamilyExpiresAtUtc DATETIME2 NOT NULL, -- ADR 0033
    RevokedAtUtc DATETIME2 NULL
);
-- Índices:
-- IX_RefreshTokens_TokenHash (UNIQUE)
-- IX_RefreshTokens_UserId_FamilyId_Active (UNIQUE WHERE RevokedAtUtc IS NULL)
-- IX_RefreshTokens_ExpiresAtUtc
-- IX_RefreshTokens_RevokedAtUtc (WHERE RevokedAtUtc IS NOT NULL) -- ADR 0033
-- IX_RefreshTokens_UserId
```
- **Migración `AddRefreshTokenFamilyExpiryAndPurgeIndex`** (ADR 0033): añade `FamilyExpiresAtUtc` nullable, hace backfill `FamilyExpiresAtUtc = ExpiresAtUtc` y la deja `NOT NULL`; crea el índice filtrado de purga. No pierde filas.
- **No implementa `ITenantOwnedEntity`**: el aislamiento es por `UserId` y `FamilyId`.
- **No está bajo RLS**: la tabla `RefreshTokens` no tiene `TenantId` ni está cubierta por la `TenantSecurityPolicy`. El acceso se gobierna por hash de token (`TokenHash` único) y `FamilyId` bajo scope de autenticación.
- **Convención UTC**: todas las columnas `*Utc` con `Kind=Utc` vía `UtcDateTimeConvention`.

### 5. Capa Application (Puertos y CQRS)
- **Puertos** en `Pos.Application.Common.Interfaces`:
  - `IRefreshTokenGenerator` → `RefreshTokenMaterial(Token, TokenHash)`
  - `IRefreshTokenStore` → `FindByHashAsync`, `IssueAsync` (devuelve el vencimiento efectivo), `RevokeAsync`, `RevokeFamilyAsync`, `RotateAsync` (devuelve `NewTokenExpiresAtUtc`)
  - `IRefreshTokenPurger` → `PurgeAsync(nowUtc, retention, batchSize)` (ADR 0033)
  - `ICurrentUserClaims` / `CurrentUserClaims` → lectura de claims desde `HttpContext.User`
- **CQRS** (un archivo por comando/query, validador propio, `[AllowsNoTenant][PublicUseCase]`):
  - `RefreshTokenCommand` / `RefreshTokenCommandHandler` → recibe la audiencia resuelta por API; **busca token, valida reuso/expiración, valida audiencia/usuario/rol/tenant fail-closed (ADR 0023/0041), SOLO DESPUÉS rota** el token
  - `LogoutCommand` / `LogoutCommandHandler` → revoca token, idempotente
  - `GetCurrentUserQuery` / `GetCurrentUserQueryHandler` → resuelve identidad desde claims (sin BD)
- **LoginCommandHandler** actualizado: emite y persiste refresh token inicial (`IssueAsync`).

### 6. Capa Infrastructure
- **`RefreshTokenGenerator`**: genera token opaco + hash SHA-256.
- **`RefreshTokenStore`**: usa `IAuthenticationSessionScope` para todas las operaciones (acceso por `TokenHash` y `FamilyId`); rotación atómica con transacción + `ExecuteUpdateAsync` condicional.
- **Reejecución segura de la rotación**: `RotateAsync` envuelve su transacción en `Database.CreateExecutionStrategy()` porque `EnableRetryOnFailure` prohíbe transacciones de usuario fuera de la estrategia. El delegado es reejecutable: abre su propia transacción, reestablece el scope de sesión (`SESSION_CONTEXT` es por conexión) y desvincula las entidades añadidas si el intento falla. La configuración de SQL Server (ensamblado de migraciones, `CommandTimeout` y reintentos) vive en un único `UsePosSqlServer` compartido por producción y pruebas.
- **Elevación acotada de `AllowGlobalUserLookup` (F1.G.12)**: `IAuthenticationSession` expone `ElevateGlobalUserLookupAsync(ct) -> IAsyncDisposable`; los métodos `EnableGlobalUserLookupAsync`/`DisableGlobalUserLookupAsync` se eliminaron para que el uso incorrecto no compile. `RefreshTokenStore` y `AuthUserLookup` usan `await using (await session.ElevateGlobalUserLookupAsync(ct))`, sin `try/finally` duplicados.
- **Restablecimiento y fallo de limpieza**: el reset se ejecuta con `CancellationToken.None` y, si falla, se registra con `ILogger` sin datos sensibles y **nunca** reemplaza la excepción primaria. La sesión queda marcada como descartada y se cierra la conexión.
- **Conexión propia vs. no propia**:
  | Conexión | Reset correcto | Reset falla sin excepción primaria | Reset falla con excepción primaria |
  |---|---|---|---|
  | Propia (abierta por el scope) | Restaura el contexto y cierra | Cierra/descarta; el resultado de la operación se conserva | Cierra/descarta; propaga la excepción primaria |
  | No propia (ya abierta, p. ej. transacción externa) | Restaura el contexto y la deja abierta | Cierra la conexión (fail-closed); si la operación vuelve a usar la sesión, falla con `InvalidOperationException` | Cierra la conexión (fail-closed); propaga la excepción primaria |
- **Garantía del pool**: al cerrar una conexión, el pool de Microsoft.Data.SqlClient restablece el estado de sesión antes de reutilizar la conexión física; `SESSION_CONTEXT` no sobrevive al reuso. Cita: *"The pool resets reusable SQL Server session state before assigning a physical connection to another logical connection"* (Microsoft Learn, **SQL Server connection pooling with Microsoft.Data.SqlClient**). La prueba de integración lee `SESSION_CONTEXT(N'AllowGlobalUserLookup')` en la siguiente conexión y exige `NULL`.
- **Idempotencia y reintentos**: `DisposeAsync` de la elevación y de la sesión son idempotentes; cada intento de `CreateExecutionStrategy` abre y libera su propia sesión antes del reintento.
- **Ejecución unificada (F1.G.13)**: todas las escrituras de `SESSION_CONTEXT` (`SetGlobalUserLookupAsync`, `SetTenantScopeAsync`, `RestoreAsync`) usan `Database.ExecuteSqlRawAsync` con `SqlParameter` tipados, y la lectura del contexto previo usa `Database.SqlQueryRaw<T>` con alias `TenantId`/`IsSuperAdmin`. No quedan `DbCommand` crudos en `SqlServerAuthenticationSessionScope`; los tres caminos comparten la transacción actual, los parámetros y los interceptores de EF.
- **`RefreshTokenConfiguration`**: Fluent API con índices únicos y filtro `RevokedAtUtc IS NULL`.
- **`HttpContextCurrentUserClaims`**: implementa `ICurrentUserClaims` leyendo claims estándar (`NameIdentifier`, `roleId`, `Role`, `Email`, `Name`, `tenantId`).
- **`AuthUserLookup.FindByIdAsync`**: nuevo método para re-validar usuario/rol en refresh (misma lógica fail-closed que `FindByEmailAsync`).
- **`RefreshTokenPurger`**: borrado por lotes con `ExecuteDeleteAsync` sobre subquery de IDs (ADR 0033).
- **DI**: registro de `IRefreshTokenGenerator`, `IRefreshTokenStore`, `IRefreshTokenPurger`, `ICurrentUserClaims`, `RefreshTokenOptions` (singleton POCO para inyección directa en handlers).

### 7. Capa API
- **`RefreshTokenCookieWriter`**: escribe/borra cookie con atributos correctos.
- **`ResultExtensions.ToAuthResultAsync`**: usa `IProblemDetailsService.WriteAsync` para garantizar `application/problem+json` en errores.
- **`AuthController`**: endpoints ultra-delgados, delegan en `IDispatcher`, no acceden a `result.Value`.
- **CORS**: `AllowCredentials()` solo con `CorsSettings:AllowedOrigins` explícitos (ya existente).
- **`RefreshTokenPurgeBackgroundService`**: `BackgroundService` nativo con `PeriodicTimer` y un scope por ejecución; `Enabled`, `IntervalMinutes`, `RetentionDays` y `BatchSize` configurables con `ValidateOnStart()` (ADR 0033).

### 8. OpenAPI y Migración
- **Migración `AddRefreshTokens`**: `has-pending-model-changes` limpio.
- **Snapshot OpenAPI actualizado**: nuevos paths `/auth/refresh`, `/auth/logout`, `/auth/me` y schema `CurrentUserResponse`.

### 9. Acceso a RefreshTokens bajo `IAuthenticationSessionScope`
- `RefreshTokenStore` usa `IAuthenticationSessionScope` (patrón `SqlServerAuthenticationSessionScope`) para elevar temporalmente `AllowGlobalUserLookup` y consultar `RefreshTokens` **sin filtro de tenant** (la tabla no tiene RLS ni `TenantId`).
- **No usa `IgnoreQueryFilters()` suelto**: el scope maneja `SESSION_CONTEXT` (`AllowGlobalUserLookup`, `IsSuperAdmin`, `TenantId`) de forma balanceada y segura.
- **F1.G.12**: la elevación se expresa con `await using` y un objeto `IAsyncDisposable`; el restablecimiento nunca lanza para no enmascarar la excepción primaria. La tabla de decisión para conexión propia/no propia está en §6.

## Justificación
- **Seguridad**: Rotación + detección de reuso mitiga robo de refresh token (RFC 6749, OWASP).
- **HttpOnly + SameSite=Strict + Path acotado**: defensa en profundidad contra XSS/CSRF.
- **Fail-closed**: re-validación de usuario/rol en cada refresh (ADR 0023).
- **Scope de autenticación consistente**: `RefreshTokenStore` usa el mismo patrón de scope que `AuthUserLookup`, con acceso gobernado por `TokenHash` y `FamilyId`.
- **Sin BD en `/me`**: identidad resuelta 100% desde claims JWT.
- **Logout idempotente**: UX robusta, sin errores si no hay cookie.

## Consecuencias
- **Nueva tabla `RefreshTokens`** con índices únicos compuestos.
- **Nueva configuración `RefreshToken`** (validada al arranque).
- **Cookies** requieren HTTPS en producción (`Secure=true`).
- **Tests de arquitectura** validan validadores, atributos, y ausencia de `result.Value` en controladores.

## Deuda Técnica Explícita
1. ~~**Ventana de tolerancia para refresh concurrentes / reuso detectado**: si dos peticiones concurrentes usan el mismo refresh token válido, una ganará la rotación y la otra detectará reuso (`ReuseDetected`) revocando **toda la familia** (`FamilyId`) y cerrando todas las sesiones del usuario en ese login. No hay reintento automático; el cliente debe volver a loguearse.~~ **RESUELTA** en el ADR 0031 (ventana de tolerancia `RefreshToken:RotationLeewaySeconds`; el perdedor recibe 409 `Auth.RefreshConcurrent` sin revocar la familia).
2. ~~**Vigencia absoluta de la familia**: no hay expiración máxima de la `FamilyId` independientemente de la rotación; una familia puede vivir indefinidamente mientras se rotan tokens. Futura mejora: añadir `FamilyExpiresAtUtc` y purgar familias expiradas.~~ **RESUELTA** en el ADR 0033 (`FamilyExpiresAtUtc` fijada en el primer token y heredada en cada rotación; `RefreshToken:FamilyAbsoluteDays`).
3. ~~**Purga de tokens expirados/revocados**: no hay job de limpieza automática de `RefreshTokens` antiguos; la tabla crece indefinidamente. Futura mejora: job periódico que elimine tokens con `RevokedAtUtc` o `ExpiresAtUtc` anterior a umbral configurable.~~ **RESUELTA** en el ADR 0033 (`IRefreshTokenPurger` + `RefreshTokenPurgeBackgroundService`, borrado por lotes con retención configurable).

## Alternativas Consideradas
1. **Refresh token sin rotación**: rechazado por riesgo de robo prolongado.
2. **Refresh token en BD sin familia**: rechazado; sin familia no se detecta reuso.
3. **Refresh token en header Authorization**: rechazado; cookie HttpOnly es más seguro contra XSS.
4. **`/me` consultando BD**: rechazado; claims JWT ya tienen la info (ADR 0029 vigencia única).

## Referencias
- ADR 0001 (Clean Architecture), ADR 0008 (Multi-tenancy), ADR 0018 (TimeProvider), ADR 0023 (Roles/Session), ADR 0026 (UTC), ADR 0029 (Access Token Lifetime), ADR 0033 (Vigencia absoluta y purga de refresh tokens).
- Microsoft Learn: [SQL Server connection pooling with Microsoft.Data.SqlClient](https://learn.microsoft.com/en-us/sql/connect/ado-net/sql-server-connection-pooling) y [sp_set_session_context (Transact-SQL)](https://learn.microsoft.com/en-us/sql/relational-databases/system-stored-procedures/sp-set-session-context-transact-sql).
- RFC 6749 (OAuth 2.0), RFC 9457 (ProblemDetails), RFC 6265 (Cookies).