# ADR 0041: Audiencia de Sesión y Cookies de Refresh por Cliente

- **Estado:** Aceptado
- **Fecha:** 2026-12-11
- **Contexto:** F1.J.1. Admin de plataforma (`4201`) y Web del tenant (`4200`) llaman a la misma API desde el mismo navegador. Compartir `nalunpos_rt` permitía que la cookie de una aplicación se presentara en el flujo de la otra.
- **Alcance:** `POST /api/v1/auth/login`, `refresh` y `logout`. No cambia el access token JWT, los permisos ni el aislamiento de datos por tenant (ADR 0008/0012).

## Decisión

### 1. Una sola audiencia, derivada de `Origin`

`IClientAudienceResolver` (capa API) resuelve el encabezado HTTP `Origin` contra `Auth:Audiences` y devuelve `Tenant` o `Platform`. La comparación es exacta y ordinal; se exige un único valor del encabezado.

- Desarrollo: `http(s)://localhost:4200` → `Tenant`; `http(s)://localhost:4201` → `Platform`.
- `Origin` ausente, múltiple o desconocido → **400** `Auth.AudienceUnresolved`, sin ejecutar el caso de uso ni escribir/borrar cookies.
- La audiencia nunca se lee del body, de una cabecera propia ni de un parámetro de ruta/query.

`Origin` no autentica al usuario ni sustituye a SameSite, CORS o a la validación del token: es el selector del espacio de sesión de la aplicación cliente. La política de pertenencia se vuelve a comprobar en Application con los datos persistidos del usuario.

### 2. Una cookie por audiencia

`RefreshTokenCookieWriter` obtiene el nombre desde la misma configuración de audiencias y todos sus métodos exigen la audiencia:

| Audiencia | Cookie | Origen de desarrollo |
|---|---|---|
| Tenant | `nalunpos_rt` | `http://localhost:4200` |
| Platform | `nalunpos_admin_rt` | `http://localhost:4201` |

Los nombres son configurables, deben ser tokens RFC 6265 válidos y no pueden coincidir. Conservan `HttpOnly`, `SameSite=Strict`, `Path=/api/v1/auth`, `Secure` fuera de Development y el `Max-Age` efectivo del token (ADR 0030/0033).

Login, refresh y logout leen, escriben o borran **solo** la cookie de la audiencia resuelta. En particular, logout de una audiencia no modifica la cookie de la otra.

### 3. Pertenencia fail-closed

`ClientAudiencePolicy` es la única regla:

- `Platform`: únicamente SuperAdmin sin `TenantId`.
- `Tenant`: usuario con `TenantId` y rol distinto de SuperAdmin.

En login, una combinación incompatible devuelve **403** `Auth.AudienceMismatch` antes de emitir el refresh token y sin tocar cookies. Las credenciales inválidas siguen devolviendo el error de credenciales y conservan una cookie válida previa (ADR 0032).

En refresh, la audiencia se vuelve a validar con el usuario y rol vigentes antes de rotar. Una incompatibilidad devuelve **403** `Auth.AudienceMismatch` sin consumir el token, sin revocar la familia y sin borrar la cookie. Si solo se envía la cookie de la otra audiencia, la cookie esperada está ausente y se aplica la política ordinaria `Auth.RefreshTokenInvalid`; la familia de la otra audiencia no se consulta ni se revoca.

### 4. Configuración validada al arranque

`AuthAudiencesOptionsValidator` es el único mecanismo de validación (`ValidateOnStart`) y exige:

- ambas audiencias, al menos un origen por audiencia y nombres de cookie válidos y distintos;
- orígenes absolutos HTTP/HTTPS, sin path, query, fragment ni userinfo, reutilizando `CorsOriginsRules`;
- ningún origen repetido dentro de una audiencia o compartido entre audiencias;
- todos los orígenes de audiencia incluidos exactamente en `CorsSettings:AllowedOrigins`.

Una configuración incompleta o inconsistente aborta el arranque; no existe una audiencia implícita de respaldo.

## Alternativas descartadas

1. **Una cookie compartida y validar solo el rol en refresh:** mezcla los espacios de sesión y hace que login/logout de una aplicación pueda afectar a la otra.
2. **Audiencia en body o cabecera propia:** el cliente podría declarar una audiencia distinta de la aplicación que originó la petición y duplicaría la fuente de verdad.
3. **Derivar la audiencia del email, rol o token:** no identifica la aplicación cliente antes de autenticar y dispersaría la decisión entre handlers.

## Consecuencias verificables

- SuperAdmin con `Origin` Tenant recibe 403 y no genera refresh token; con `Origin` Platform recibe únicamente `nalunpos_admin_rt`.
- Un administrador de tenant recibe únicamente `nalunpos_rt`; no puede iniciar sesión desde Platform.
- La cookie Platform enviada con `Origin` Tenant no restaura la sesión ni revoca su familia; el caso inverso se comporta igual.
- Un token válido colocado bajo el nombre de cookie de la audiencia contraria produce 403, permanece sin consumir y sigue funcionando en su audiencia.
- El logout de Platform limpia solo `nalunpos_admin_rt`; la cookie Tenant continúa rotando con normalidad.
- Dos pruebas HTTP contra SQL Server real cubren el contrato funcional y el aislamiento; no se usan mocks para estas rutas.

## Referencias

- [ADR 0030](0030-refresh-tokens-rotativos-cookie-httponly.md): rotación y atributos de la cookie.
- [ADR 0031](0031-ventana-tolerancia-rotacion-refresh-token.md): tolerancia de rotación concurrente.
- [ADR 0032](0032-politica-limpieza-cookie-refresh.md): política única de limpieza.
- [ADR 0035](0035-cors-desarrollo-y-validacion-origenes.md): validación de orígenes CORS.
