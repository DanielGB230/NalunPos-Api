# ADR 0037: Proxy inverso, IP real y transporte HTTPS

- **Estado:** Aceptado
- **Fecha:** 2026-12-02
- **Actualización:** 2026-12-03 — F1.I.2.b (flag explícito `Transport:RequireHttps` y validador puro).
- **Contexto:** F1.I.2 (API: proxy, IP real y HTTPS).

## Contexto

`UseCustomForwardedHeaders` ya existía y confiaba únicamente en proxies/redes declarados en
`ForwardedHeaders:KnownProxies` / `ForwardedHeaders:KnownNetworks`, con loopback como único
valor por defecto. Sin embargo:

- no había validación al arranque: una IP o una red CIDR mal escrita se ignoraba en silencio,
  dejando la API en fail-closed sin que el operador lo supiera;
- `UseHsts` se aplicaba a todo entorno no-Development (incluido Testing/Staging) y
  `UseHttpsRedirection` se aplicaba siempre, aunque la fase exige transporte seguro sólo en
  Production;
- no había una prueba de integración que demostrara que el orden del middleware propaga la IP
  real del cliente a `AuthPolicy` y que un proxy desconocido no puede inyectar
  `X-Forwarded-For`;
- la cookie de refresh ya era `Secure` fuera de Development, pero no se afirmaba en una prueba
  de transporte fuera de Development.

## Decisión

### 1. Orden del middleware

`UseCustomForwardedHeaders` sigue siendo el **primer** middleware del pipeline, antes de
`CorrelationIdMiddleware`, `ExceptionHandler`, HSTS, `UseHttpsRedirection`, CORS,
autenticación, resolución de tenant, autorización y `UseRateLimiter`.

Consecuencia: `AuthPolicy` particiona por `HttpContext.Connection.RemoteIpAddress` ya
reescrita. Con un proxy conocido, dos clientes con distinto `X-Forwarded-For` caen en
particiones distintas. Con un proxy desconocido, `ForwardedHeadersMiddleware` ignora
`X-Forwarded-For` y `X-Forwarded-Proto`; todos los clientes comparten la IP del proxy, lo que
impide el spoofing de partición y de esquema.

### 2. Validación al arranque y política de Production

Se añaden:

- `ForwardedHeadersRules`: reglas puras (límite positivo, IPs válidas, CIDR válidas).
- `ForwardedHeadersOptionsValidator`: único `IValidateOptions<ForwardedHeadersSettings>`,
  registrado con `ValidateOnStart()` y ejecutado por `IStartupValidator` antes de tocar la
  base de datos (mismo patrón que ADR 0035). Es puro: no inyecta `ILogger` ni
  `IHostEnvironment`. La advertencia operativa de Production sin proxies/redes se emite
  exactamente una vez en `UseCustomForwardedHeaders`, usando
  `ForwardedHeadersRules.ShouldWarnAboutEmptyTrustedProxies`.

Política elegida: **advertir, no fallar**, cuando Production no declara `KnownProxies` ni
`KnownNetworks`.

Motivo: la API puede desplegarse legítimamente sin proxy inverso (Kestrel con TLS directo), y
en ese caso confiar sólo en loopback es correcto. Abortar el arranque rompería un despliegue
válido. La propiedad de seguridad ya está garantizada por el fail-closed existente: nunca se
limpian `KnownProxies`/`KnownNetworks`. La advertencia hace visible el riesgo operativo real:
detrás de un proxy sin configuración, todos los clientes comparten la IP del proxy y la IP
real no se propaga. Las entradas mal formadas sí abortan el arranque en cualquier entorno,
porque no existe un despliegue válido con una IP o CIDR inválidos.

### 3. Cookie de refresh fuera de Development

`RefreshTokenCookieWriter` mantiene `Secure = !IsDevelopment()`, `HttpOnly = true`,
`SameSite = Strict`, `Path = /api/v1/auth` y `Max-Age` configurado. Una prueba de integración
en entorno Testing afirma los cuatro atributos sobre el `Set-Cookie` real del login. En
Development se conserva `Secure = false` para permitir HTTP local.

### 4. HSTS y redirección HTTPS gobernados por `Transport:RequireHttps`

`UseHsts` y `UseHttpsRedirection` se ejecutan únicamente cuando `Transport:RequireHttps` es
`true`. El flag es un `bool` explícito, no un gate por nombre de entorno: Production, Staging
y cualquier entorno arbitrario lo heredan activo desde `appsettings.json` (secure default
`true`), mientras que Development y Testing lo desactivan explícitamente
(`appsettings.Development.json` y `CustomWebApplicationFactory`). Un entorno nuevo no queda
silenciosamente sin HTTPS por no llamarse "Production". `ForwardedHeaders` se ejecuta antes,
por lo que `X-Forwarded-Proto: https` evita una redirección innecesaria detrás de un proxy TLS
y `X-Forwarded-Proto: http` sí redirige. El bloque se encapsula en la extensión
`UseTransportSecurity` (mismo patrón que `UseCustomForwardedHeaders`) para que `Program.cs`
sólo componga el pipeline; la extensión no tiene validador propio ni `ValidateOnStart`.

### 5. HTTPS local sin tocar CI

La guía de `docs/developer-commands.md` usa `dotnet dev-certs https --trust` y el perfil
`https` de `launchSettings.json`. Es una operación local del almacén de certificados del
usuario; el pipeline de CI no ejecuta `dotnet dev-certs` ni cambia de perfil.

## Alternativas descartadas

| Alternativa | Razón de descarte |
|---|---|
| Abortar el arranque en Production sin proxies/redes | Rompe el despliegue directo sin proxy, que es válido; el fail-closed de runtime ya protege la spoofing |
| Limpiar `KnownProxies`/`KnownNetworks` para "aceptar todo" | Abre IP-spoofing total: cualquier cliente podría falsificar su IP y su esquema |
| Ignorar entradas inválidas en silencio | Oculta un error de configuración y deja la API en fail-closed sin diagnóstico |
| Mantener el gate por nombre de entorno (`IsProduction()`) | Fail-open: Staging, `Prod` o cualquier entorno nuevo queda sin HSTS/redirección por omisión; el flag explícito conserva el secure default |
| Mantener HSTS en todo entorno no-Development | Fija HSTS en Testing/Staging y dificulta pruebas locales; el flag permite desactivarlo explícitamente en esos entornos |
| `Secure = true` también en Development | Impide probar el flujo de refresh por HTTP local sin certificado |
| Validar sólo con data annotations en el POCO | Impide mensajes con la clave y el valor ofensor; se sigue el patrón puro de ADR 0035 |

## Consecuencias

- **Positivas:** configuración de proxy validada y diagnosticable; anti-spoofing demostrado por
  aserción; transporte seguro gobernado por un flag con default seguro; cookie de refresh
  verificada fuera de Development; CI intacto.
- **Negativas:** en Production sin proxies/redes configurados la IP real no se propaga y el
  rate limiting por IP colapsa en la IP del proxy; la advertencia de arranque es la señal para
  corregirlo. La guía local requiere confiar en el certificado de desarrollo una vez por
  máquina. Con `Transport:RequireHttps=true` detrás de un proxy TLS que termina HTTPS, si el
  proxy no está en `ForwardedHeaders:KnownProxies`/`KnownNetworks` y no envía
  `X-Forwarded-Proto: https`, la API ve HTTP, `UseHttpsRedirection` responde 307 hacia HTTPS y
  el proxy puede reenviar de nuevo HTTP, produciendo un bucle de redirección. La mitigación es
  declarar el proxy y propagar `X-Forwarded-Proto`.
