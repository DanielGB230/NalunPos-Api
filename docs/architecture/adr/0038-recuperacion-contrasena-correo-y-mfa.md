# ADR 0038: Recuperación de contraseña, canal de correo y MFA

- **Estado:** Aceptado
- **Fecha:** 2026-12-03
- **Contexto:** F1.I.3 (seguridad de autenticación). Resuelve la deuda declarada en ADR 0023 §8.4.
- **Relaciona:** ADR 0008, ADR 0013, ADR 0014, ADR 0023 §8.4, ADR 0024, ADR 0026, ADR 0028, ADR 0029, ADR 0030, ADR 0033, ADR 0034.
- **Naturaleza:** decisión documental. Esta tarea **no** introduce código de producción, pruebas, paquetes, migraciones ni cambios en el snapshot OpenAPI.

## Resumen de la decisión

1. **Recuperación de contraseña self-service** con token opaco de un solo uso, persistido únicamente como SHA-256, vigencia de 30 minutos, respuesta `202` indistinguible y rate limit propio.
2. **Canal de correo transaccional gratuito:** Resend como primario y SMTP2GO como respaldo, más un flujo asistido por administrador cuando el usuario no tiene correo utilizable.
3. **MFA:** TOTP (RFC 6238) con códigos de recuperación en la primera fase, obligatorio para `SuperAdmin`, `TenantAdmin` y `Supervisor`; passkeys WebAuthn en una fase posterior.
4. **Mitigaciones complementarias:** bloqueo por combinación cuenta+IP con umbral global de cuenta como respaldo y alertas de intentos de autenticación.
5. **Deuda del hasher** documentada y agendada (parámetros PHC ignorados y `try` que envuelve la derivación), sin implementarla en esta tarea.

---

## 1. Contexto y deuda

### 1.1 Lo que ADR 0023 §8.4 dejó abierto

ADR 0023 §8.4 aceptó que el bloqueo por cuenta permite una indisponibilidad dirigida renovable: `MaxLockoutSeconds` acota **cada** bloqueo, no la indisponibilidad total, porque el contador solo se reinicia con un login exitoso. Un atacante que conoce el correo puede renovar el bloqueo con un intento por ventana. Las mitigaciones actuales son el rate limiting por IP de `/auth/login`, la respuesta `401` genérica, el alcance por cuenta y la auditoría solo al activar/renovar un bloqueo.

El mismo apartado declaró como backlog de F1.I.3:

- MFA y flujo de recuperación/desbloqueo de cuenta.
- Evaluación de un bloqueo por combinación cuenta+IP en lugar de cuenta global.
- Monitoreo y alertas de picos de bloqueo para distinguir fuerza bruta de DoS dirigido.

Este ADR cierra ese backlog con una decisión única y fases de implementación.

### 1.2 Estado verificado del código en la base `0461ff2`

| Elemento | Hecho verificado | Consecuencia |
|---|---|---|
| `User` | Tiene `FailedLoginAttempts`, `LockoutEndUtc`, `IsLockedOutAt` y `UpdatePassword`; **no** tiene campos de MFA ni de recuperación. | El modelo de datos de MFA y de reset es nuevo. |
| `AuthController` | Expone `login`, `refresh`, `logout`, `me` y `ping`. **No** existe endpoint de cambio ni de recuperación de contraseña. | La superficie HTTP de recuperación es nueva. |
| `RefreshToken` | Solo persiste `TokenHash` (SHA-256), `FamilyId`, motivo y fechas de revocación. | El patrón «token opaco, solo hash» ya está establecido. |
| `IUserSessionRevoker` | `RevokeAllAsync(userId, reason)` revoca en bloque todos los refresh tokens activos del usuario (ADR 0034). | El reset puede invalidar sesiones sin crear un mecanismo nuevo. |
| `LoginCommandHandler` | Valida credenciales, reinicia bloqueo, valida estado de tenant, emite access token y refresh token inicial. | El MFA debe insertarse **después** de validar la contraseña y **antes** de emitir tokens. |
| `LoginLockoutOptions` | 5 fallos, bloqueo base de 60 s, factor 2.0, tope de 900 s. | El bloqueo cuenta+IP se calibra sobre esta política. |
| `AccessTokenLifetimeOptions` | Vigencia por defecto de 60 minutos, rango válido 5–120. | La revocación de refresh tokens no invalida el access token ya emitido (residuo acotado, §2.5). |
| `AuthPolicy` | 10 peticiones/minuto por IP en producción; las pruebas de integración lo sustituyen por 5. | El reset necesita una política propia. |
| `CreateUserCommandValidator` | Contraseña con mínimo de 6 caracteres y sin reglas de complejidad. | La recuperación reutiliza la política vigente; elevarla es una decisión de producto separada. |
| `AuditLog` | `TenantId` no nullable; la identidad de plataforma se audita con `PlatformScope.TenantId` (`Guid.Empty`). | Las alertas y la auditoría de recuperación deben reutilizar ese patrón. |
| `PasswordHasher` | Argon2id `m=65536`, `t=3`, `p=1`; `Verify` ignora `m`/`t`/`p` del PHC y el `try` de `VerifyPassword` envuelve la derivación. | Deuda registrada en §7; no se corrige aquí. |

### 1.3 El riesgo concreto

Sin recuperación self-service, un usuario bloqueado o que olvida su contraseña depende de intervención manual sobre la base de datos. Eso convierte el bloqueo dirigido de ADR 0023 §8.4 en una denegación de servicio efectiva y empuja a operaciones inseguras (restablecer hashes a mano, compartir credenciales, desactivar el bloqueo). Además, las identidades privilegiadas (`SuperAdmin`, `TenantAdmin`, `Supervisor`) siguen protegidas solo por contraseña.

---

## 2. Flujo de recuperación de contraseña

### 2.1 Superficie HTTP

| Método y ruta | Autenticación | Propósito |
|---|---|---|
| `POST /api/v1/auth/password-reset/request` | Anónima | Solicitar el envío de un enlace/código de recuperación. |
| `POST /api/v1/auth/password-reset/confirm` | Anónima, token en el cuerpo | Canjear el token y fijar la nueva contraseña. |
| `POST /api/v1/auth/password/change` | Access token vigente | Cambio voluntario con contraseña actual. |

El token **nunca** viaja en la URL. Se envía en el cuerpo de `confirm` para evitar filtraciones por `Referer`, historiales, logs de proxy y analítica. El enlace del correo apunta a una pantalla del frontend que recoge el token y lo envía por `POST`; el backend no expone un `GET` que consuma el token.

### 2.2 Token

- 32 bytes generados con CSPRNG, codificados en base64url (256 bits de entropía).
- Se persiste **solo** `SHA-256(token)`. No se usa Argon2id para el token porque no es una contraseña de baja entropía: un hash rápido es suficiente y evita coste por petición.
- Vigencia de **30 minutos**, medida con `TimeProvider` (ADR 0018/0026).
- **Un solo uso**, garantizado por una actualización atómica condicional (`WHERE ConsumedAtUtc IS NULL AND ExpiresAtUtc > @now`); si afecta 0 filas, el token es inválido.
- **Un solo token activo por usuario**: una nueva solicitud invalida los anteriores.
- El token en claro solo existe en memoria durante la petición que lo genera y en el correo enviado. No se registra en logs, auditoría ni trazas.

### 2.3 Anti-enumeración

`POST /password-reset/request` cumple simultáneamente:

1. Devuelve siempre `202 Accepted`, cuerpo vacío y las mismas cabeceras, exista o no la cuenta, esté activa, inactiva, bloqueada o sea `SuperAdmin`.
2. Inserta **exactamente una** fila en `PasswordResetRequests` por solicitud, con `UserId` y `TokenHash` nullable. La fila de un correo inexistente tiene ambos en `NULL`. El correo recibido se guarda cifrado (`EmailProtected`) para que el worker pueda entregar; el hash (`EmailHash`) se usa para throttling. Así el camino de escritura es el mismo para todas las ramas.
3. **No consulta `Users` en la ruta HTTP.** La búsqueda, la decisión de emitir token y el envío del correo ocurren en un worker que consume las filas pendientes. Esto elimina la diferencia de tiempo entre «existe» y «no existe» en la respuesta.
4. No devuelve ningún texto que distinga estados. Un correo vacío o con formato inválido devuelve `400` de validación; no revela existencia porque no consulta cuentas.
5. No registra el correo en claro ni el token. Para correlación y throttling se usa `SHA-256(correo normalizado)`; el correo solo existe cifrado con Data Protection en la fila que necesita entrega y se purga según §2.6.

El residuo de tiempo aceptado es el de una única inserción indexada, que no depende de la existencia de la cuenta. La medición de ese residuo es un criterio de aceptación (§6.2.1), no una afirmación de este ADR.

### 2.4 Rate limit propio

- `PasswordResetPolicy`: **5 solicitudes / 15 minutos por IP**, aplicada por `UseRateLimiter` sobre el endpoint. Es la única rama que puede devolver `429`, y lo hace sin depender de la identidad.
- **Throttle persistido por identidad:** máximo **3 emisiones de token por hora** para el mismo `EmailHash`. Al superarlo se sigue devolviendo `202` pero no se emite token ni se envía correo. El throttle se evalúa en el worker, no en la ruta HTTP, para no consultar estado por identidad en la respuesta.
- El worker emite token solo si el usuario existe y está activo. El estado del tenant **no** se evalúa en la recuperación: si está suspendido, el login seguirá denegando el acceso según ADR 0028, pero el usuario puede dejar su credencial en orden.
- Purga de `PasswordResetRequests`: las filas sin token (`TokenHash IS NULL`) a las **24 horas**; el resto a los **30 días**, alineado con la retención de refresh tokens de ADR 0033. La retención es una decisión de este ADR, no un dato externo.

### 2.5 Cambio efectivo, invalidación de sesiones y desbloqueo

En `confirm` y en `change`, dentro de una única transacción:

1. Se valida el token (o, en `change`, la contraseña actual y el segundo factor si está enrolado) y la política de contraseña vigente.
2. Se rechaza que la nueva contraseña sea igual a la actual (`Auth.PasswordReused`); no se implementa historial de contraseñas.
3. Se actualiza el hash con `User.UpdatePassword` (Argon2id).
4. Se llama a `IUserSessionRevoker.RevokeAllAsync(userId, "PasswordReset")` o `"PasswordChange"`, según corresponda.
5. Se marca el token consumido y se invalidan los demás tokens pendientes del usuario.
6. Se reinicia el bloqueo: `FailedLoginAttempts = 0` y `LockoutEndUtc = null`, mediante un método de dominio explícito (`User.ResetLoginLockout`). Así la recuperación también desbloquea la cuenta, que es el segundo requisito de §8.4.
7. Se escribe una entrada de auditoría sin secretos (`AuditAction.Update`, tabla `Users`, `UserId`, motivo y origen), usando `PlatformScope.TenantId` para identidades de plataforma.

**Residuo aceptado:** el access token ya emitido sigue siendo válido hasta su expiración. Con el valor por defecto son 60 minutos; el rango configurable es 5–120. Invalidarlo de inmediato exigiría validar un `SecurityStamp` contra la base o caché en cada petición, un punto de control que hoy no existe. Se acepta el residuo acotado y se registra como riesgo (§6.3); reducirlo es una decisión posterior, no parte de F1.I.3.

### 2.6 Modelo de datos

Nueva entidad `PasswordResetRequest`:

| Columna | Tipo | Regla |
|---|---|---|
| `Id` | `Guid` | UUID v7. |
| `UserId` | `Guid?` | `NULL` si el correo no corresponde a una cuenta. |
| `EmailHash` | `string(64)` | SHA-256 del correo normalizado; nunca el correo en claro. |
| `EmailProtected` | `string` | Correo cifrado con Data Protection (propósito `PasswordReset.Email`); necesario para que el worker entregue. Se purga con la fila. |
| `TokenHash` | `string(64)?` | SHA-256 del token; `NULL` si no se emitió. |
| `ExpiresAtUtc` | `DateTime?` | `CreatedAtUtc + 30 min`; `NULL` sin token. |
| `ConsumedAtUtc` | `DateTime?` | Marca de un solo uso. |
| `CreatedAtUtc` | `DateTime` | UTC con `Kind=Utc`. |
| `DeliveryState` | `enum` | `Pending`, `Sent`, `Failed`, `Suppressed`. |
| `RequestedFromIpHash` | `string(64)?` | Hash de la IP, solo para auditoría y throttling. |

`PasswordResetRequest` **no** implementa `ITenantOwnedEntity`: se consulta por `TokenHash` y por `EmailHash` en peticiones anónimas, donde no existe contexto de tenant, y debe cubrir a `SuperAdmin` (`TenantId == null`). Es el mismo razonamiento que ADR 0030 aplica a `RefreshTokens`. El acceso queda gobernado por el hash del token y por el throttling, sin RLS.

La invariante «un solo token activo por usuario» se refuerza con un índice único filtrado sobre `UserId` para las filas con `TokenHash IS NOT NULL AND ConsumedAtUtc IS NULL`, y el worker invalida el token anterior dentro de la misma transacción que emite el nuevo.

### 2.7 Impacto en el contrato

Los tres endpoints son nuevos y cambian el snapshot OpenAPI v1. El snapshot se regenera y se revisa en la fase de implementación (ADR 0024); **no** se modifica en esta tarea documental. Los códigos de error nuevos (`Auth.InvalidResetToken`, `Auth.WeakPassword`, `Auth.PasswordReused`) siguen el contrato de errores existente.

---

## 3. Canal de correo

### 3.1 Requisitos de evaluación

1. Coste **cero perpetuo** y sin cláusulas comerciales (ADR 0014).
2. Envío transaccional por API o SMTP relay.
3. Dominio remitente verificable con SPF, DKIM y DMARC.
4. Cuota suficiente para recuperación, verificación y alertas de una etapa inicial.
5. Preferencia por proveedores sin tarjeta de crédito.
6. Contenido mínimo: correo del destinatario, token y metadatos de la marca; sin otra PII.

### 3.2 Evidencia de proveedores

Todos los datos de esta tabla fueron consultados el **2026-12-03**; la referencia remite a la tabla de evidencia de §8.

| Proveedor | Plan gratuito | Límites verificados | Condiciones y estado | Veredicto |
|---|---|---|---|---|
| **Resend** | Free | 3.000 correos/mes, 100/día, 3 dominios, retención 30 días, SMTP relay incluido [E1] | Plan gratuito publicado; requisito de tarjeta **NO VERIFICADO** [NV-1] | **Primario** |
| **SMTP2GO** | Free | 1.000 correos/mes, sin tarjeta, utilizable indefinidamente; pago desde 10 USD/mes por 10.000 [E2] | Rechaza altas con correo de dominio público (Gmail/Yahoo); DKIM/SPF automáticos; tope diario no publicado [NV-2] | **Respaldo** |
| **MailerSend** | Free | 500 correos/mes, 100 peticiones API/día, 1 dominio, 1 plantilla, 1 usuario [E3] | Exige tarjeta incluso en el plan Free [E3] | Descartado por cuota y tarjeta |
| **Postmark** | Free | 100 correos/mes, sin excesos; pensado para pruebas [E4] | Insuficiente para producción | Descartado |
| **Mailgun** | Free | 100 correos/día, 0 USD/mes [E5] | Condiciones del plan Free (tarjeta, dominio sandbox, destinatarios autorizados) **NO VERIFICADAS** [NV-3] | Reserva |
| **Amazon SES** | Free Tier | Hasta 200 USD en créditos; plan gratuito 6 meses; créditos dentro de 12 meses [E6] | No es gratuito perpetuo | Descartado por ADR 0014 |
| **Brevo** | Free | «Free forever, no credit card needed»; límites numéricos no renderizados [E7] | Límites del plan Free **NO VERIFICADOS** [NV-4] | Reserva |
| **SendGrid / Twilio** | Trial | Solo se verificó «free trial, no credit card»; límites del plan gratuito **NO VERIFICADOS** [E8] [NV-5] | Sin datos suficientes | Descartado |
| **Gmail SMTP** | — | Límites exactos no renderizados en la página oficial [E9] [NV-6] | Uso transaccional desde una aplicación **NO VERIFICADO** | Descartado |

**Requisito de dominio:** los planes gratuitos publican dominios remitentes como parte de la cuota (Resend 3, MailerSend 1) y SMTP2GO ofrece DKIM/SPF automáticos [E1][E2][E3]. El detalle exacto de la verificación previa al primer envío no se verificó proveedor por proveedor; se comprueba en el alta de F1.J.1 y forma parte del criterio de cierre de esa fase.

### 3.3 SMTP propio y relay gratuito

Un servidor SMTP propio tiene coste de licencia cero, pero exige IP pública con salida al puerto 25, registro PTR, SPF/DKIM/DMARC, calentamiento de reputación y gestión de abusos. La disponibilidad de salida al puerto 25 y de delegación PTR depende del proveedor de hosting y **NO ESTÁ VERIFICADA** [NV-7]. Por coste operativo y por falta de evidencia, se descarta para la primera fase.

Un «relay gratuito» es exactamente lo que ofrecen Resend, SMTP2GO, Mailgun, Brevo y MailerSend; no se evalúa como categoría separada. La decisión se toma entre relays con cuota verificada.

### 3.4 Flujo asistido por administrador, sin correo

Para usuarios sin correo utilizable, con correo corporativo que rebota o con el proveedor caído:

1. Un `SuperAdmin` (identidades de plataforma) o un `TenantAdmin` (usuarios del tenant) inicia una recuperación asistida desde el panel.
2. El administrador se re-autentica (contraseña y, si ya está enrolado, segundo factor).
3. El sistema genera un **código de recuperación de un solo uso**, de 80 bits (16 caracteres base32), válido **15 minutos**, y lo muestra **una sola vez** para entrega fuera de banda (presencial o teléfono).
4. El usuario lo canjea en la misma pantalla de `confirm`.
5. Se audita la emisión y el canje con el administrador emisor, el usuario afectado y el motivo.

Condiciones: el emisor no puede recuperar la contraseña del usuario (solo habilitar el cambio); no se permite emitir códigos para uno mismo; el código se almacena solo como hash. El emisor debe poder autenticarse; si el estado del tenant impide el acceso (ADR 0028), solo un `SuperAdmin` puede iniciar el flujo asistido. Sin este flujo, el correo sería un punto único de fallo para recuperar cuentas.

### 3.5 Decisión y condición de conmutación

**Resend es el proveedor primario** por cuota verificada (3.000/mes, 100/día), SMTP relay incluido y 3 dominios [E1]. **SMTP2GO es el respaldo** por ser el único con «sin tarjeta» verificado y 1.000/mes [E2].

Condición de conmutación: antes de contratar, F1.J.1 verifica si el alta de Resend exige tarjeta. Si la exige y el operador no puede o no quiere usarla, se conmuta a SMTP2GO sin cambiar el código, porque el puerto `IEmailSender` es el mismo. Esta es la aplicación concreta de la regla de desempate de §6.4.

---

## 4. MFA

### 4.1 Alternativas evaluadas

| Alternativa | Coste | Dependencia | Ajuste al dominio |
|---|---|---|---|
| **TOTP (RFC 6238)** | 0 | Ninguna externa; reloj del servidor y del usuario | Alto: funciona sin conectividad del usuario, sin dominio RP propio y sin estado de desafío. |
| **Códigos de recuperación** | 0 | Ninguna | Alto: imprescindible para no bloquear al usuario que pierde el dispositivo. |
| **WebAuthn / passkeys** | 0 en librerías | Requiere RP ID estable, HTTPS y almacenamiento de credenciales | Alto a medio plazo; mayor coste de flujo y de soporte. |
| **SMS / email OTP** | 0–variable | Proveedor externo y coste por mensaje | Descartado: el correo es el canal de recuperación, no un segundo factor independiente. |

TOTP con parámetros por defecto del estándar (HMAC-SHA-1, 6 dígitos, paso de 30 s) maximiza la compatibilidad con Google Authenticator, Authy, 1Password y Microsoft Authenticator. RFC 6238 recomienda aceptar como máximo **un paso** de desfase por latencia de red [E16]. Se acepta una ventana de ±1 paso y se rechaza la reutilización de un paso temporal ya consumido, comparando contra `LastUsedTimeStep`.

### 4.2 Evidencia de librerías .NET

Consultadas el **2026-12-03**; referencias en §8.

| Paquete | Versión estable | Publicación | Licencia verificada | TFMs | Mantenimiento | Veredicto |
|---|---|---|---|---|---|---|
| **Otp.NET** | 1.4.1 | 2025-12-01 [E10] | MIT, `LICENSE.txt` del repositorio [E11] | `net10.0`, `net8.0`, `netstandard2.0` y otros [E10] | Repositorio activo, no archivado; último push 2025-12-01 (≈ 12 meses antes de la consulta) [E11] | **Elegido para TOTP** |
| **Fido2** (`fido2-net-lib`) | 4.3.3 | 2026-11-11 [E12] | MIT (metadatos NuGet y GitHub) [E12] | `net10.0`, `net8.0` [E12] | Repositorio activo, último push 2026-11-11 [E12] | Candidato para WebAuthn |
| **WebAuthn.Net** | 3.1.0 | 2026-11-25 [E13] | MIT, `LICENSE` del repositorio [E13] | `net10.0`, `net11.0` [E13] | Repositorio activo, último push 2026-11-25 [E13] | Candidato para WebAuthn |
| **GoogleAuthenticator** | 3.2.0 | 2024-01-12 [E14] | Apache-2.0 [E14] | No verificado en esta consulta | Sin versión estable nueva desde 2024-01-12 (≈ 2 años y 11 meses) | Descartado por estancamiento |
| **OtpSharp** | 1.3.0.4 | 2015-11-16 [E15] | No verificada | No verificado | Abandonado | Descartado |

Los tres candidatos viables cumplen ADR 0013 (MIT o Apache-2.0, sin cláusulas comerciales) y ADR 0014 (coste cero). Otp.NET no publica una versión nueva desde 2025-12-01; para un algoritmo estable como TOTP se considera mantenimiento suficiente, y se revisa en F1.J.3. La elección entre Fido2 y WebAuthn.Net se difiere a F1.J.5, con un spike que compare API, soporte de `.NET 10`, documentación de RP ID y esfuerzo de integración; ambos están vivos y licenciados de forma compatible.

### 4.3 Impacto en el modelo de datos

Nuevas entidades (nombres definitivos se fijan en la migración de F1.J.3):

**`UserMfaCredential`**

| Columna | Regla |
|---|---|
| `Id`, `UserId` | UUID v7; índice por `UserId`. |
| `Method` | `Totp` o `WebAuthn`. |
| `SecretProtected` | Solo TOTP; secreto cifrado con Data Protection, nunca en claro. |
| `CredentialId`, `PublicKey`, `SignCount`, `RpId` | Solo WebAuthn; `CredentialId` único. |
| `CreatedAtUtc`, `ConfirmedAtUtc`, `LastUsedAtUtc`, `RevokedAtUtc` | UTC; `ConfirmedAtUtc` separa enrolamiento de activación. |
| `LastUsedTimeStep` | Solo TOTP; rechazo de replay. |

**`UserMfaRecoveryCode`**

| Columna | Regla |
|---|---|
| `Id`, `UserId` | UUID v7. |
| `CodeHash` | Argon2id vía `IPasswordHasher`; nunca el código en claro. |
| `CreatedAtUtc`, `UsedAtUtc` | UTC; un solo uso. |

Se emiten **10 códigos** de 80 bits (16 caracteres base32) al confirmar el TOTP, se muestran una sola vez y se regeneran solo con el segundo factor vigente o con recuperación asistida. El consumo es atómico (`WHERE UsedAtUtc IS NULL`). La verificación Argon2id recorre como máximo los 10 códigos no usados; con el rate limit del desafío, el coste es acotado.

`TenantId` y RLS: las credenciales pertenecen al usuario, que puede ser de plataforma (`TenantId == null`). Se adopta el patrón de `Users`/`RefreshTokens`: acceso gobernado por `UserId` y por el scope de autenticación; la configuración exacta de RLS se valida en F1.J.3 contra ADR 0008 y ADR 0030, y no se afirma aquí.

### 4.4 Impacto en el flujo de login

El login pasa a dos pasos cuando el usuario tiene un segundo factor confirmado y la política lo exige:

1. `POST /api/v1/auth/login` valida correo y contraseña como hoy (incluido el coste Argon2id anti-enumeración y el bloqueo).
2. Si el usuario no tiene un segundo factor confirmado y la política no lo exige, responde como hoy y escribe la cookie de refresh.
3. Si el usuario tiene un segundo factor confirmado, responde `200` con `{ mfaRequired: true, mfaToken, expiresAtUtc }` y **no** escribe cookie ni emite access/refresh token, aunque el flag de obligatoriedad esté apagado.
4. `POST /api/v1/auth/login/mfa` recibe `{ mfaToken, code }`, valida TOTP o código de recuperación y, solo entonces, emite `LoginResponse` y escribe la cookie.

`mfaToken` es un token opaco de 256 bits, almacenado como SHA-256, válido **5 minutos**, de un solo uso y con propósito limitado; no es un JWT para poder revocarlo e invalidarlo. El endpoint `/api/v1/auth/login/mfa` tiene su propio rate limit y su propio contador de fallos; un fallo devuelve `401` genérico y no revela si el código era TOTP o de recuperación. Tras **5 fallos** el `mfaToken` se invalida y se exige un nuevo login con contraseña, para que un atacante que ya conoce la contraseña no pueda agotar el espacio de 6 dígitos a lo largo de la ventana de 5 minutos.

La obligatoriedad se controla con `Security:Mfa:RequireForPrivilegedRoles` (por defecto `false` en F1.J.3). Se activa solo después de enrolar a todas las cuentas privilegiadas. Con el flag activo, un usuario privilegiado sin TOTP confirmado recibe `Auth.MfaEnrollmentRequired` y no recibe tokens; el alta se realiza con una sesión ya autenticada o con recuperación asistida.

### 4.5 Impacto en el frontend Angular

`NalunPos-Front` (Angular 22) consume el contrato OpenAPI. Los cambios necesarios son:

- Máquina de estados del login: credenciales → `mfaRequired` → desafío → sesión. La cookie de refresh sigue siendo `HttpOnly`; el interceptor no cambia.
- Pantallas nuevas: solicitud de recuperación, confirmación con token, cambio de contraseña autenticado, enrolamiento TOTP, desafío MFA y códigos de recuperación.
- El enrolamiento muestra el secreto y el URI `otpauth://` generado por el backend. No se usa un servicio externo de QR (privacidad). Renderizar el QR localmente requeriría un paquete npm nuevo y su evaluación bajo ADR 0013/0014; en la primera fase basta con el secreto copiable y el URI.
- Los códigos de recuperación se muestran una sola vez, con confirmación explícita de que el usuario los guardó.
- El frontend aplica política *fail-closed*: si el contrato indica `mfaRequired` y no puede completar el desafío, no intenta rutas alternativas.

### 4.6 Quién está obligado

| Rol | MFA | Justificación |
|---|---|---|
| `SuperAdmin` | **Obligatorio** | Identidad de plataforma, sin tenant, máximo privilegio. |
| `TenantAdmin` | **Obligatorio** | Administra usuarios, roles y configuración del tenant. |
| `Supervisor` | **Obligatorio** | Puede operar sobre caja, inventario y usuarios según permisos. |
| `InventoryManager` | Recomendado, opcional | Riesgo alto sobre inventario, pero no sobre identidades. |
| `Cajero` | Opcional | Terminal compartida y rotación de turnos; el coste de fricción es alto. Se compensa con bloqueo cuenta+IP y alertas. |

La obligatoriedad se evalúa por rol canónico, no por nombre libre de rol personalizado. Un rol personalizado con permisos equivalentes a `TenantAdmin` debe poder marcarse como privilegiado en la configuración de la fase, sin ampliar el catálogo canónico de ADR 0023.

### 4.7 Decisión MFA

**TOTP + códigos de recuperación ahora; WebAuthn/passkeys después.** TOTP no añade un servicio externo, funciona sin conectividad del usuario, tiene librería MIT con soporte `net10.0` y no exige un RP ID estable. WebAuthn se difiere porque añade estado de desafío, almacenamiento de credenciales y dependencia del dominio HTTPS; su valor es alto, pero no es requisito para cerrar §8.4.

---

## 5. Mitigaciones complementarias

### 5.1 Bloqueo por combinación cuenta+IP

Sustituir el contador global por cuenta por una tupla `(UserId, IpHash)`:

- Cada tupla tiene su propio `FailedLoginAttempts` y `LockoutEndUtc`, en una tabla `LoginAttemptBuckets` con índice único `(UserId, IpHash)`.
- Un atacante desde una IP no bloquea al titular desde otra.
- Se conserva un **umbral global de cuenta** mucho más alto (por ejemplo, 50 fallos en 15 minutos entre todas las IP) como respaldo contra botnets. Al superarlo se bloquea la cuenta completa y se emite una alerta de alta severidad.
- La respuesta sigue siendo `401` genérica y el coste Argon2id se paga igual en todas las ramas.
- La tabla de estado por tupla se purga por ventana; no crece indefinidamente.

La calibración exacta (umbrales y ventanas) se fija en F1.J.4 con pruebas de concurrencia contra SQL Server, no en este ADR.

### 5.2 Alertas de intentos

- **Disparador:** activación o renovación de un bloqueo por cuenta+IP, superación del umbral global, y pico de fallos agregado por tenant.
- **Destino:** panel del tenant para `TenantAdmin`/`Supervisor`; para `SuperAdmin`, panel de plataforma. El correo es un canal secundario, nunca el único.
- **Deduplicación:** una alerta por `(UserId, ventana)` y por `(TenantId, ventana)`; no se escribe una alerta por cada fallo.
- **Contenido:** usuario afectado, cantidad de fallos, rango de IPs (hash), ventana temporal y si se activó el umbral global. Sin contraseñas, tokens ni correos en claro.
- **Auditoría:** se reutiliza `AuditLog` con `PlatformScope.TenantId` para identidades de plataforma.

### 5.3 Orden obligatorio

1. **Recuperación de contraseña + desbloqueo** (F1.J.2): es la vía de escape antes de endurecer cualquier bloqueo.
2. **Canal de correo** (F1.J.1): sin entrega verificada, la recuperación no es operativa; el flujo asistido cubre la indisponibilidad.
3. **MFA TOTP** (F1.J.3): protege las identidades privilegiadas.
4. **Bloqueo cuenta+IP y alertas** (F1.J.4): una vez que existe recuperación y las alertas tienen destinatario.
5. **WebAuthn** (F1.J.5): segunda fase de MFA, opcional.
6. **Deuda del hasher** (F1.J.6): independiente, puede ejecutarse en paralelo; debe completarse **antes** de subir los parámetros de Argon2id.

Invertir el orden (por ejemplo, activar cuenta+IP antes de la recuperación) repetiría el riesgo de §8.4 con más superficie de bloqueo.

---

## 6. Recomendación única, fases y criterios

### 6.1 Recomendación

Se adopta **recuperación self-service con token de un solo uso + Resend como correo primario (SMTP2GO como respaldo) + TOTP obligatorio para roles privilegiados + bloqueo cuenta+IP con alertas**, implementado en el orden de §5.3. WebAuthn se pospone a F1.J.5. La deuda del hasher se corrige en F1.J.6 sin cambiar el algoritmo.

### 6.2 Fases

| Fase | Alcance | Depende de | Criterio de cierre |
|---|---|---|---|
| **F1.J.1** | `IEmailSender`, adaptador Resend, respaldo SMTP2GO, plantillas, worker de entrega, configuración validada al arranque. | — | Envío real de prueba con SPF/DKIM/DMARC verificados; fallback probado; sin secretos en logs. |
| **F1.J.2** | Endpoints `request`/`confirm`/`change`, entidad `PasswordResetRequest`, token hasheado de un solo uso, anti-enumeración, rate limit, revocación de sesiones, desbloqueo y flujo asistido sin correo. | F1.J.1 | Criterios de §6.2.1 completos; snapshot OpenAPI actualizado. |
| **F1.J.3** | TOTP, códigos de recuperación, login en dos pasos, enrolamiento, flag de obligatoriedad, pantallas Angular. | F1.J.2 | Criterios de §6.2.2 completos; flag activable sin bloquear cuentas. |
| **F1.J.4** | Bloqueo cuenta+IP, umbral global, alertas deduplicadas y panel. | F1.J.2 | Pruebas de concurrencia y de no-bloqueo cruzado entre IPs. |
| **F1.J.5** | WebAuthn/passkeys con Fido2 o WebAuthn.Net, previa comparación documentada. | F1.J.3 | Registro y autenticación con al menos un autenticador real; recuperación si se pierde. |
| **F1.J.6** | Deuda del hasher: parseo separado de derivación, parámetros PHC, `NeedsRehash`. | — | Criterios de §7.3 completos. |

#### 6.2.1 Criterios de aceptación de recuperación

1. `request` devuelve `202` con cuerpo y cabeceras idénticos para cuenta existente, inexistente, inactiva, bloqueada y `SuperAdmin`.
2. La ruta `request` ejecuta exactamente una inserción y **ninguna** lectura de `Users`; se verifica con una prueba de integración que cuente comandos SQL o con un interceptor de pruebas.
3. El token es de un solo uso: el segundo `confirm` con el mismo token devuelve `400 Auth.InvalidResetToken` y no cambia la contraseña.
4. El token expira a los 30 minutos con `TimeProvider` falso; un token expirado no cambia la contraseña.
5. Una nueva solicitud invalida el token anterior.
6. `confirm` y `change` revocan **todos** los refresh tokens activos; el refresh con el token anterior devuelve `401`.
7. `confirm` reinicia `FailedLoginAttempts` y `LockoutEndUtc`; el login inmediato funciona.
8. El token no aparece en la URL, en logs ni en la auditoría.
9. La sexta solicitud por IP en 15 minutos devuelve `429`; la cuarta emisión por correo en una hora devuelve `202` sin correo.
10. El flujo asistido exige re-autenticación del administrador, no permite auto-emisión y audita emisión y canje.
11. El snapshot OpenAPI se regenera y el chequeo `has-pending-model-changes` queda limpio.

#### 6.2.2 Criterios de aceptación de MFA

1. Con MFA confirmado, `login` devuelve `mfaRequired` y **no** escribe cookie ni emite tokens.
2. `mfaToken` es de un solo uso, expira a los 5 minutos, está limitado al propósito de MFA y se invalida tras 5 fallos.
3. Un usuario con TOTP confirmado recibe el desafío aunque el flag de obligatoriedad esté apagado.
4. TOTP acepta ±1 paso y rechaza la reutilización del mismo paso.
5. Un código de recuperación es de un solo uso y se consume atómicamente.
6. Los 10 códigos se muestran una sola vez y se almacenan con Argon2id.
7. El flag de obligatoriedad, con un usuario privilegiado sin TOTP, devuelve `Auth.MfaEnrollmentRequired` y no emite tokens; con el flag apagado, el login sigue funcionando y se audita la deuda de enrolamiento.
8. Un fallo de MFA no revela si el código era TOTP o de recuperación.
9. La pantalla Angular completa el desafío y, si falla, no cae a un flujo sin MFA.

### 6.3 Riesgos

| Riesgo | Impacto | Mitigación |
|---|---|---|
| Correo en spam o rebotado | Recuperación inoperativa | SPF/DKIM/DMARC, prueba real, flujo asistido y alerta de `DeliveryState=Failed`. |
| Cambio o retirada del plan gratuito | Pérdida del canal | `IEmailSender` abstracto, segundo proveedor y conmutación documentada. |
| Compromiso del correo del usuario | Toma de cuenta | Token corto y de un solo uso, revocación de sesiones, MFA para privilegiados y aviso de cambio. |
| Abuso del reset (email bombing) | Coste y molestia | Rate limit por IP, throttle por identidad, respuesta uniforme y purga. |
| Bloqueo dirigido (ADR 0023 §8.4) | DoS de cuenta | Recuperación/desbloqueo, bloqueo cuenta+IP y umbral global. |
| Pérdida del dispositivo MFA | Bloqueo del usuario | 10 códigos de recuperación y recuperación asistida auditada. |
| Robo del secreto TOTP en reposo | Bypass del segundo factor | Cifrado con Data Protection y key ring fuera de la base. |
| Access token vigente tras el reset | Ventana de sesión comprometida | Residuo acotado a 5–120 min (60 por defecto), documentado; revisión posterior. |
| Cambio de contrato OpenAPI | Ruptura del frontend | Snapshot versionado, despliegue coordinado y pruebas de contrato. |
| Desfase de reloj | Falsos negativos TOTP | ±1 paso, NTP en servidores y telemetría de fallos. |
| Deuda del hasher | Falsos negativos al rotar parámetros | F1.J.6 antes de elevar el coste de Argon2id. |

### 6.4 Regla de desempate

Cuando dos alternativas empaten en **coste cero verificado** y **licencia compatible con ADR 0013**, se elige la que:

1. no introduzca una dependencia de servicio externo en el camino crítico de autenticación;
2. requiera menor superficie de datos nuevos y menor estado de desafío;
3. pueda verificarse con pruebas deterministas, sin red ni tiempo real;
4. pueda implementarse primero sin romper el contrato de login vigente.

Si el empate persiste, decide el orden lexicográfico del identificador de la alternativa, para que la decisión sea reproducible y no dependa de preferencia personal.

Aplicación: TOTP gana a WebAuthn en (1), (2) y (3) para la primera fase; el punto (4) no discrimina porque ambas alternativas amplían el contrato de login. Resend gana a SMTP2GO por cuota verificada; si la condición no verificada de Resend (tarjeta) falla en el alta, se conmuta a SMTP2GO, cuyas condiciones sí están verificadas.

---

## 7. Deuda del hasher

Esta sección documenta la deuda ya registrada en ADR 0023 y **no** la implementa.

### 7.1 Parámetros PHC ignorados

`PasswordHasher.VerifyPassword` detecta el prefijo `$argon2id$`, extrae `salt` y `hash` y llama a `_keyDerivation`, que usa las constantes del proceso (`m=65536`, `t=3`, `p=1`). Los valores `m`, `t` y `p` declarados en el hash PHC **no se leen**. Consecuencias:

- Un hash emitido con otros parámetros no se puede verificar: falso negativo.
- No se puede rotar el coste de forma gradual (subir `m` o `t` y rehashear al iniciar sesión).
- No se pueden aceptar hashes legados con distinto coste.

### 7.2 El `try` envuelve la derivación

El `try` de `VerifyPassword` captura `FormatException`, `BCrypt.Net.SaltParseException` y `ArgumentException` alrededor de **todo** el bloque, incluida la llamada a `_keyDerivation`. Un fallo real de configuración o de parámetros de Argon2id que se manifieste como `ArgumentException` se confunde con un hash malformado y se devuelve `false`, ocultando un error operativo y produciendo un rechazo de credenciales falso.

### 7.3 Corrección propuesta (F1.J.6)

1. **Separar parseo de derivación.** Un método puro `TryParsePhc(hash, out parameters, out salt, out expectedHash)` devuelve `false` solo por formato. La derivación se ejecuta **fuera** del `try` de parseo; sus excepciones se propagan y se registran, no se convierten en «contraseña incorrecta».
2. **Honrar `m`/`t`/`p`.** `Argon2Parameters` se construye desde el PHC y se pasa a la derivación.
3. **Añadir `NeedsRehash`.** Si los parámetros del hash son inferiores a la política vigente, se rehashea tras un login exitoso.
4. **Mantener BCrypt como legado.** El camino BCrypt conserva sus capturas específicas y migra a Argon2id en el siguiente login exitoso.
5. **Pruebas deterministas:** hash con parámetros distintos verifica correctamente; hash malformado devuelve `false` sin lanzar; una derivación que lanza `ArgumentException` propaga y no se enmascara; `NeedsRehash` es verdadero solo cuando corresponde.

Criterio de cierre: los puntos 1 a 4 cubiertos por las pruebas del punto 5, y el comportamiento de login sin cambios observables para hashes emitidos con los parámetros actuales.

---

## 8. Evidencia externa y fecha de consulta

Todos los datos externos se consultaron el **2026-12-03**. «NO VERIFICADO» significa que la página o la API consultada no expuso el dato; no se sustituye por memoria ni por valores de terceros.

| Ref | Dato | Fuente | Estado |
|---|---|---|---|
| E1 | Resend: 3.000/mes, 100/día, 3 dominios, retención 30 días, SMTP relay, plan Free | https://resend.com/pricing | Verificado |
| E2 | SMTP2GO: 1.000/mes, sin tarjeta, indefinido; 10 USD/mes por 10.000; rechaza altas con correo público; DKIM/SPF automáticos | https://www.smtp2go.com/pricing/ | Verificado |
| E3 | MailerSend: 500/mes, 100 API/día, 1 dominio, 1 plantilla, 1 usuario; tarjeta obligatoria en Free | https://www.mailersend.com/pricing | Verificado |
| E4 | Postmark: 100/mes, sin excesos, orientado a pruebas | https://postmarkapp.com/pricing | Verificado |
| E5 | Mailgun: 100/día, 0 USD/mes | https://www.mailgun.com/pricing/ | Verificado |
| E6 | Amazon SES: hasta 200 USD de créditos, plan gratuito 6 meses, créditos dentro de 12 meses | https://aws.amazon.com/ses/pricing/ | Verificado |
| E7 | Brevo: «Free forever, no credit card needed» | https://www.brevo.com/pricing/ | Verificado (límites no) |
| E8 | SendGrid/Twilio: «free trial, no credit card» | https://www.twilio.com/en-us/products/email-api/pricing | Parcial |
| E9 | Gmail: límites de envío existen, cifras no renderizadas | https://support.google.com/mail/answer/22839 | Parcial |
| E10 | Otp.NET 1.4.1, 2025-12-01, TFMs `net10.0`/`net8.0`/`netstandard2.0` | https://api.nuget.org/v3/registration5-semver1/otp.net/index.json | Verificado |
| E11 | Otp.NET: licencia MIT (`LICENSE.txt`), repositorio activo, no archivado | https://github.com/kspearrin/Otp.NET | Verificado |
| E12 | Fido2 4.3.3, 2026-11-11, MIT, `net10.0`/`net8.0`, repositorio activo | https://api.nuget.org/v3/registration5-semver1/fido2/index.json · https://github.com/passwordless-lib/fido2-net-lib | Verificado |
| E13 | WebAuthn.Net 3.1.0, 2026-11-25, MIT, `net10.0`/`net11.0`, repositorio activo | https://api.nuget.org/v3/registration5-semver1/webauthn.net/index.json · https://github.com/dodobrands/WebAuthn.Net | Verificado |
| E14 | GoogleAuthenticator 3.2.0, 2024-01-12, Apache-2.0; sin estable nueva desde entonces | https://api.nuget.org/v3/registration5-semver1/googleauthenticator/index.json | Verificado |
| E15 | OtpSharp 1.3.0.4, 2015-11-16 | https://api.nuget.org/v3/registration5-semver1/otpsharp/index.json | Verificado |
| E16 | RFC 6238: paso de 30 s, SHA-1, ventana recomendada de como máximo un paso | https://www.rfc-editor.org/rfc/rfc6238.txt | Verificado |
| NV-1 | Resend: ¿exige tarjeta en el plan Free? | https://resend.com/pricing | NO VERIFICADO |
| NV-2 | SMTP2GO: tope diario del plan Free | https://www.smtp2go.com/pricing/ | NO VERIFICADO |
| NV-3 | Mailgun: condiciones del plan Free (tarjeta, sandbox, destinatarios autorizados) | https://www.mailgun.com/pricing/ | NO VERIFICADO |
| NV-4 | Brevo: límites numéricos del plan Free | https://www.brevo.com/pricing/ | NO VERIFICADO |
| NV-5 | SendGrid: límites del plan gratuito | https://www.twilio.com/en-us/products/email-api/pricing | NO VERIFICADO |
| NV-6 | Gmail SMTP: condiciones de uso transaccional desde una aplicación | https://support.google.com/mail/answer/22839 | NO VERIFICADO |
| NV-7 | SMTP propio: salida al puerto 25 y delegación PTR del hosting | Sin proveedor concreto | NO VERIFICADO |

---

## 9. Consecuencias

### 9.1 Positivas

- La cuenta deja de depender de intervención manual: recuperación y desbloqueo self-service con token corto, de un solo uso y sin enumeración.
- El bloqueo dirigido de ADR 0023 §8.4 deja de ser una denegación de servicio efectiva: hay vía de escape y el bloqueo pasa a cuenta+IP.
- Las identidades privilegiadas dejan de estar protegidas solo por contraseña, con una librería MIT compatible con `.NET 10` y sin servicio externo.
- El canal de correo queda abstraído y con proveedor de respaldo, sin acoplar el dominio a un SaaS.
- La deuda del hasher queda descrita con una corrección concreta y verificable, sin mezclarla con F1.I.3.

### 9.2 Negativas y trade-offs aceptados

- Nuevas tablas y nuevos endpoints: más superficie de datos y de contrato, con migraciones y snapshot OpenAPI en las fases de implementación.
- El login en dos pasos añade fricción y una pantalla nueva en Angular.
- TOTP exige un dispositivo y un reloj razonablemente sincronizado; los códigos de recuperación y el flujo asistido son la válvula de escape.
- El access token ya emitido sobrevive al reset hasta su expiración (60 min por defecto).
- El plan gratuito de correo impone cuotas y condiciones que pueden cambiar; el respaldo y el flujo asistido reducen el impacto, no lo eliminan.
- La obligatoriedad de MFA se activa con un flag; mientras esté apagado, la deuda de enrolamiento existe y se audita.

### 9.3 Lo que este ADR no decide

- La política de complejidad de contraseñas (hoy mínimo 6, sin complejidad). Elevarla es una decisión de producto separada.
- La revocación inmediata del access token (requiere `SecurityStamp` o validación por petición).
- El proveedor definitivo de passkeys entre Fido2 y WebAuthn.Net; se decide en F1.J.5 con el spike.
- La implementación concreta de RLS para las credenciales MFA; se valida en F1.J.3.
- Cifrado del secreto TOTP con un KMS externo; la primera fase usa Data Protection con key ring persistido fuera de la base.
- Cualquier cambio de código, prueba, paquete, migración o snapshot OpenAPI en esta tarea.
