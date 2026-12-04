# ADR 0038: Recuperación de contraseña, canal de correo y MFA

- **Estado:** Aceptado
- **Fecha:** 2026-12-03
- **Actualización:** 2026-12-04 — F1.J.0: D1–D7 confirmadas; la fase F1.J.6 (deuda del hasher) queda absorbida y cerrada dentro de F1.J.0.
- **Contexto:** F1.I.3 (seguridad de autenticación). Resuelve la deuda declarada en ADR 0023 §8.4.
- **Relaciona:** ADR 0008, ADR 0013, ADR 0014, ADR 0023 §8.4, ADR 0024, ADR 0026, ADR 0028, ADR 0029, ADR 0030, ADR 0033, ADR 0034.
- **Naturaleza:** decisión documental. La deuda del hasher se implementó en F1.J.0 (código y pruebas); el resto de esta ADR sigue siendo decisión documental sin cambios de contrato.

## Decisiones del propietario

Las siete decisiones (**D1–D7**) fueron **confirmadas por el propietario el 2026-12-04**. La columna de alternativa se conserva como registro de lo descartado; un cambio futuro exige revisar las fases y criterios dependientes.

| # | Decisión | Decisión confirmada | Alternativa descartada | Fase |
|---|---|---|---|---|
| D1 | Primer canal de recuperación | **Flujo asistido por administrador, 100 % gratuito** | Correo desde el inicio, solo si ya existe un dominio propio | F1.J.1 |
| D2 | Proveedor de correo | Resend como primario y SMTP2GO como respaldo, **condicionado a dominio verificado** | No habilitar correo y quedarse en asistido | F1.J.4 |
| D3 | MFA obligatorio | `SuperAdmin`, `TenantAdmin` y `Supervisor` | Solo `SuperAdmin` y `TenantAdmin` | F1.J.2 |
| D4 | Mínimo de contraseña | **15 caracteres** sin MFA; **8** con MFA confirmado | 8 caracteres para todas las cuentas, exigiendo MFA a todas (NIST lo permite si la contraseña solo forma parte de MFA) | F1.J.1 |
| D5 | Bloqueo complementario | Cuenta+IP con umbral global de 50 fallos/15 min | Mantener solo el bloqueo por cuenta actual | F1.J.3 |
| D6 | Passkeys WebAuthn | Diferir a F1.J.5 | Adelantar a una fase propia después de F1.J.2 | F1.J.5 |
| D7 | Recuperación de `SuperAdmin` | Configuración de arranque (`SuperAdminSettings`); correo deshabilitado | Correo con MFA, si el propietario asume el riesgo | F1.J.1 |

## Resumen de la decisión

1. **Recuperación operativa sin correo:** la primera entrega es el flujo asistido por administrador, con código de un solo uso, vigencia de 15 minutos y auditoría. No depende de un dominio ni de un proveedor externo.
2. **Canal de correo condicionado:** Resend (primario) o SMTP2GO (respaldo) solo se habilitan si existe un dominio propio verificado. Un dominio tiene coste anual y no cumple la política de coste cero de ADR 0014 sin una excepción explícita.
3. **MFA:** TOTP (RFC 6238) con códigos de recuperación, obligatorio para `SuperAdmin`, `TenantAdmin` y `Supervisor`.
4. **Contraseñas:** mínimo de 15 caracteres para autenticación de un solo factor y 8 para cuentas con MFA confirmado, sin reglas de composición.
5. **Mitigaciones complementarias:** bloqueo por combinación cuenta+IP con umbral global y alertas de intentos.
6. **Deuda del hasher** cerrada en F1.J.0: parseo PHC, derivación con los parámetros del hash y rehash transparente al login. La antigua fase F1.J.6 queda absorbida.

---

## 1. Contexto y deuda

### 1.1 Lo que ADR 0023 §8.4 dejó abierto

ADR 0023 §8.4 aceptó que el bloqueo por cuenta permite una indisponibilidad dirigida renovable: `MaxLockoutSeconds` acota **cada** bloqueo, no la indisponibilidad total, porque el contador solo se reinicia con un login exitoso. Un atacante que conoce el correo puede renovar el bloqueo con un intento por ventana. Las mitigaciones actuales son el rate limiting por IP de `/auth/login`, la respuesta `401` genérica, el alcance por cuenta y la auditoría solo al activar/renovar un bloqueo.

El mismo apartado declaró como backlog de F1.I.3:

- MFA y flujo de recuperación/desbloqueo de cuenta.
- Evaluación de un bloqueo por combinación cuenta+IP en lugar de cuenta global.
- Monitoreo y alertas de picos de bloqueo para distinguir fuerza bruta de DoS dirigido.

Este ADR cierra ese backlog con una decisión única y fases de implementación.

### 1.2 Estado verificado del código en la base `91fb2c6`

| Elemento | Hecho verificado | Consecuencia |
|---|---|---|
| `User` | Tiene `FailedLoginAttempts`, `LockoutEndUtc`, `IsLockedOutAt` y `UpdatePassword`; **no** tiene campos de MFA ni de recuperación. | El modelo de datos de MFA y de reset es nuevo. |
| `AuthController` | Expone `login`, `refresh`, `logout`, `me` y `ping`. **No** existe endpoint de cambio ni de recuperación de contraseña. | La superficie HTTP de recuperación es nueva. |
| `RefreshToken` | Solo persiste `TokenHash` (SHA-256), `FamilyId`, motivo y fechas de revocación. | El patrón «token opaco, solo hash» ya está establecido. |
| `IUserSessionRevoker` | `RevokeAllAsync(userId, reason)` revoca en bloque todos los refresh tokens activos del usuario (ADR 0034). | El reset puede invalidar sesiones sin crear un mecanismo nuevo. |
| `LoginCommandHandler` | Valida credenciales, reinicia bloqueo, valida estado de tenant, emite access token y refresh token inicial. | El MFA debe insertarse **después** de validar la contraseña y **antes** de emitir tokens. |
| `LoginLockoutOptions` | 5 fallos, bloqueo base de 60 s, factor 2.0, tope de 900 s. | El bloqueo cuenta+IP se calibra sobre esta política. |
| `AccessTokenLifetimeOptions` | Vigencia por defecto de 60 minutos, rango válido 5–120. | La revocación de refresh tokens no invalida el access token ya emitido (residuo acotado, §2.5). |
| `AuthPolicy` | 10 peticiones/minuto por IP en producción; las pruebas de integración lo sustituyen por 5. | El correo necesita una política propia; el flujo asistido, otra. |
| `CreateUserCommandValidator` | Contraseña con mínimo de 6 caracteres y sin reglas de complejidad. | Se eleva a 15 en F1.J.1 (§2.8). |
| `SuperAdminSettings` | `Email` requerido, `Password` requerido con `MinLength(8)`, `FirstName`/`LastName` con valores por defecto. | El break-glass del `SuperAdmin` usa esta configuración y debe subir a 15. |
| `SuperAdminSeeder` | Busca el `SuperAdmin` por rol; si la contraseña configurada no coincide con el hash, la rehashea con `UpdatePassword`. **No** reinicia bloqueo ni revoca refresh tokens. | El procedimiento real de recuperación existe, pero hoy deja dos residuos (§2.5.1). |
| `AuditLog` | `TenantId` no nullable; la identidad de plataforma se audita con `PlatformScope.TenantId` (`Guid.Empty`). | Las alertas y la auditoría de recuperación deben reutilizar ese patrón. |
| `PasswordHasher` | Argon2id `m=65536`, `t=3`, `p=1`; desde F1.J.0 `Verify` parsea `m`/`t`/`p`/versión del PHC, deriva con ellos y `NeedsRehash` habilita la rotación transparente. La derivación ya no está dentro del `try` de parseo. | Deuda cerrada en F1.J.0 (§7). |

### 1.3 El riesgo concreto y el coste del canal

Sin recuperación operativa, un usuario bloqueado o que olvida su contraseña depende de intervención manual sobre la base de datos. Eso convierte el bloqueo dirigido de ADR 0023 §8.4 en una denegación de servicio efectiva y empuja a operaciones inseguras (restablecer hashes a mano, compartir credenciales, desactivar el bloqueo). Además, las identidades privilegiadas (`SuperAdmin`, `TenantAdmin`, `Supervisor`) siguen protegidas solo por contraseña.

El canal de correo no es gratuito de punta a punta: el plan del proveedor puede ser 0 USD, pero Resend exige un dominio propio verificado para enviar [E17] y el registro de un dominio tiene coste anual [E20]. Ese coste no encaja en la política de coste cero de ADR 0014 sin una excepción explícita. Por eso la primera entrega de recuperación es el flujo asistido, que no depende de correo ni de dominio.

---

## 2. Recuperación de contraseña

### 2.1 Superficie HTTP y fases

| Método y ruta | Autenticación | Propósito | Fase |
|---|---|---|---|
| `POST /api/v1/auth/password-reset/confirm` | Anónima, token en el cuerpo | Canjear el código y fijar la nueva contraseña. | **F1.J.1** |
| `POST /api/v1/auth/password/change` | Access token vigente | Cambio voluntario con contraseña actual y, si aplica, segundo factor. | **F1.J.1** |
| `POST /api/v1/auth/password-reset/request` | Anónima | Solicitar el envío de un enlace/código por correo. | **F1.J.4**, condicionado a dominio |

El token **nunca** viaja en la URL. Se envía en el cuerpo de `confirm` para evitar filtraciones por `Referer`, historiales, logs de proxy y analítica. El enlace del correo apunta a una pantalla del frontend que recoge el token y lo envía por `POST`; el backend no expone un `GET` que consuma el token.

En F1.J.1 no se publica `request`: el código lo emite un administrador desde el panel. La ruta `request` solo existe cuando se habilita el canal de correo en F1.J.4.

### 2.2 Tokens

Hay dos tokens con el mismo mecanismo y distinta vigencia:

| Token | Emisor | Vigencia | Uso |
|---|---|---|---|
| Recuperación por correo | `request` (F1.J.4) | **30 minutos** | Enlace enviado al correo del usuario. |
| Recuperación asistida | Panel de administración (F1.J.1) | **15 minutos** | Código entregado fuera de banda. |
| Cambio autenticado | `change` (F1.J.1) | No aplica | Contraseña actual + segundo factor si está enrolado. |

Reglas comunes:

- 32 bytes generados con CSPRNG, codificados en base64url (256 bits de entropía).
- Se persiste **solo** `SHA-256(token)`. No se usa Argon2id para el token porque no es una contraseña de baja entropía: un hash rápido es suficiente y evita coste por petición.
- Vigencia medida con `TimeProvider` (ADR 0018/0026).
- **Un solo uso**, garantizado por una actualización atómica condicional (`WHERE ConsumedAtUtc IS NULL AND ExpiresAtUtc > @now`); si afecta 0 filas, el token es inválido.
- **Un solo token activo por usuario**: una nueva emisión invalida la anterior.
- El token en claro solo existe en memoria durante la petición que lo genera y en el canal de entrega. No se registra en logs, auditoría ni trazas.

### 2.3 Anti-enumeración y cuentas elegibles

La anti-enumeración aplica a `request` (F1.J.4). El flujo asistido es autenticado y no revela existencia de cuentas a un anónimo.

`POST /password-reset/request` cumple simultáneamente:

1. Devuelve siempre `202 Accepted`, cuerpo vacío y las mismas cabeceras, exista o no la cuenta, esté activa, inactiva, bloqueada o sea `SuperAdmin`.
2. Inserta **exactamente una** fila en `PasswordResetRequests` por solicitud, con `UserId` y `TokenHash` nullable. La fila de un correo inexistente tiene ambos en `NULL`. El correo recibido se guarda cifrado (`EmailProtected`) para que el worker pueda entregar; el hash (`EmailHash`) se usa para throttling. Así el camino de escritura es el mismo para todas las ramas.
3. **No consulta `Users` en la ruta HTTP.** La búsqueda, la decisión de emitir token y el envío del correo ocurren en un worker que consume las filas pendientes. Esto elimina la diferencia de tiempo entre «existe» y «no existe» en la respuesta.
4. No devuelve ningún texto que distinga estados. Un correo vacío o con formato inválido devuelve `400` de validación; no revela existencia porque no consulta cuentas.
5. No registra el correo en claro ni el token. Para correlación y throttling se usa `SHA-256(correo normalizado)`; el correo solo existe cifrado con Data Protection en la fila que necesita entrega y se purga según §2.6.

**Cuentas elegibles para correo (F1.J.4):**

| Cuenta | Sin MFA enrolado | Con MFA confirmado |
|---|---|---|
| `SuperAdmin` | **Excluido**. Break-glass por configuración de arranque (§2.5.1). | **Excluido del correo**. Sigue por configuración de arranque. |
| `TenantAdmin` | **Excluido del correo**. Solo flujo asistido por `SuperAdmin`. | Correo permitido **solo con segundo factor confirmado**; si no, asistido. |
| `Supervisor`, `InventoryManager`, `Cajero` | Sin correo (no existe el canal). Asistido. | Correo permitido; el segundo factor se exige si está enrolado. |

La exclusión se implementa como una comprobación de rol en el worker, no en la respuesta HTTP: el `request` sigue devolviendo `202` para todos, pero un `SuperAdmin` o un `TenantAdmin` sin MFA no recibe correo. Un `SuperAdmin` nunca lo recibe.

### 2.4 Rate limit y throttling

- `PasswordResetPolicy`: **5 solicitudes / 15 minutos por IP** sobre `request` (F1.J.4). Es la única rama que puede devolver `429`, y lo hace sin depender de la identidad.
- **Throttle persistido por identidad:** máximo **3 emisiones de token por hora** para el mismo `EmailHash`. Al superarlo se sigue devolviendo `202` pero no se emite token ni se envía correo. El throttle se evalúa en el worker, no en la ruta HTTP.
- **Flujo asistido:** máximo **5 emisiones por administrador y hora** y **10 por tenant y hora**, además de la re-autenticación. Al superarlo se rechaza con un error explícito al administrador (no hay anónimo al que ocultar información).
- El worker emite token solo si el usuario existe, está activo y su rol es elegible (§2.3). El estado del tenant **no** se evalúa en la recuperación: si está suspendido, el login seguirá denegando el acceso según ADR 0028, pero el usuario puede dejar su credencial en orden.
- Purga de `PasswordResetRequests`: las filas sin token (`TokenHash IS NULL`) a las **24 horas**; el resto a los **30 días**, alineado con la retención de refresh tokens de ADR 0033.

### 2.5 Cambio efectivo, invalidación de sesiones y desbloqueo

En `confirm` y en `change`, dentro de una única transacción:

1. Se valida el token (o, en `change`, la contraseña actual y el segundo factor si está enrolado) y la política de contraseña vigente (§2.8).
2. Se rechaza que la nueva contraseña sea igual a la actual (`Auth.PasswordReused`); no se implementa historial de contraseñas.
3. Se actualiza el hash con `User.UpdatePassword` (Argon2id).
4. Se llama a `IUserSessionRevoker.RevokeAllAsync(userId, "PasswordReset")` o `"PasswordChange"`, según corresponda.
5. Se marca el token consumido y se invalidan los demás tokens pendientes del usuario.
6. Se reinicia el bloqueo: `FailedLoginAttempts = 0` y `LockoutEndUtc = null`, mediante un método de dominio explícito (`User.ResetLoginLockout`, que se añade en F1.J.1). Así la recuperación también desbloquea la cuenta, que es el segundo requisito de §8.4.
7. Se escribe una entrada de auditoría sin secretos (`AuditAction.Update`, tabla `Users`, `UserId`, motivo y origen), usando `PlatformScope.TenantId` para identidades de plataforma.

**Residuo aceptado:** el access token ya emitido sigue siendo válido hasta su expiración. Con el valor por defecto son 60 minutos; el rango configurable es 5–120. Invalidarlo de inmediato exigiría validar un `SecurityStamp` contra la base o caché en cada petición, un punto de control que hoy no existe. Se acepta el residuo acotado y se registra como riesgo (§6.3); reducirlo es una decisión posterior.

#### 2.5.1 Recuperación real del `SuperAdmin` por configuración de arranque

El `SuperAdmin` no usa correo ni códigos asistidos: se recupera por la configuración de arranque. El procedimiento verificado en el código es:

1. Establecer `SuperAdminSettings:Password` con una contraseña nueva de al menos 15 caracteres (hoy el validador exige 8; se eleva en F1.J.1). El valor debe venir de user-secrets en Development o de un almacén de secretos/variables de entorno en Production; nunca de `appsettings.json` versionado.
2. Reiniciar la API. `DatabaseInitializer.InitializeDatabaseAsync` ejecuta `SuperAdminSeeder.SeedAsync` en el arranque.
3. El seeder localiza al usuario por `RoleId == Role.SuperAdminRoleId`. Si la contraseña configurada no coincide con el hash almacenado, la rehashea y llama a `User.UpdatePassword`; si coincide, no hace nada. El `Email` configurado no se usa para localizar la cuenta cuando ya existe: se localiza por rol.
4. Iniciar sesión con la nueva contraseña. Si el `SuperAdmin` ya tiene MFA enrolado, completar el desafío.

**Residuos actuales, que F1.J.1 debe cerrar:**

- El seeder **no** reinicia `FailedLoginAttempts` ni `LockoutEndUtc`. Si la cuenta está bloqueada, el nuevo password no evita el bloqueo; hay que esperar a `MaxLockoutSeconds` (900 s por defecto) o limpiar el estado con una operación autorizada. Un atacante que renueva el bloqueo puede prolongar la espera.
- El seeder **no** revoca los refresh tokens existentes. Un access token sigue vigente hasta 60 minutos y un refresh token puede seguir rotando. F1.J.1 añade `User.ResetLoginLockout` y `IUserSessionRevoker.RevokeAllAsync(userId, "SuperAdminStartupRecovery")` al seeder.
- El password del `SuperAdmin` debe permanecer en la configuración porque el seeder lo compara en cada arranque y `ValidateOnStart` lo exige. Esto es un riesgo operativo: el secreto debe estar restringido al proceso y rotarse por el mismo procedimiento.

### 2.6 Modelo de datos

Nueva entidad `PasswordResetRequest`:

| Columna | Tipo | Regla |
|---|---|---|
| `Id` | `Guid` | UUID v7. |
| `UserId` | `Guid?` | `NULL` si el correo no corresponde a una cuenta. |
| `EmailHash` | `string(64)` | SHA-256 del correo normalizado; nunca el correo en claro. |
| `EmailProtected` | `string?` | Correo cifrado con Data Protection (propósito `PasswordReset.Email`); `NULL` en el flujo asistido, que no necesita correo. |
| `TokenHash` | `string(64)?` | SHA-256 del token; `NULL` si no se emitió. |
| `ExpiresAtUtc` | `DateTime?` | `CreatedAtUtc + 30 min` (correo) o `+ 15 min` (asistido); `NULL` sin token. |
| `ConsumedAtUtc` | `DateTime?` | Marca de un solo uso. |
| `CreatedAtUtc` | `DateTime` | UTC con `Kind=Utc`. |
| `DeliveryState` | `enum` | `Pending`, `Sent`, `Failed`, `Suppressed`, `Assisted`. |
| `RequestedFromIpHash` | `string(64)?` | Hash de la IP, solo para auditoría y throttling. |
| `IssuedByUserId` | `Guid?` | Administrador que emitió el código asistido; `NULL` en el flujo por correo. |

`PasswordResetRequest` **no** implementa `ITenantOwnedEntity`: se consulta por `TokenHash` y por `EmailHash` en peticiones anónimas, donde no existe contexto de tenant, y debe cubrir a `SuperAdmin` (`TenantId == null`). Es el mismo razonamiento que ADR 0030 aplica a `RefreshTokens`. El acceso queda gobernado por el hash del token y por el throttling, sin RLS.

La invariante «un solo token activo por usuario» se refuerza con un índice único filtrado sobre `UserId` para las filas con `TokenHash IS NOT NULL AND ConsumedAtUtc IS NULL`, y la emisión invalida el token anterior dentro de la misma transacción que crea el nuevo.

### 2.7 Impacto en el contrato

`confirm` y `change` son nuevos y cambian el snapshot OpenAPI v1 en F1.J.1. `request` se añade en F1.J.4. El snapshot se regenera y se revisa en cada fase (ADR 0024); **no** se modifica en esta tarea documental. Los códigos de error nuevos (`Auth.InvalidResetToken`, `Auth.WeakPassword`, `Auth.PasswordReused`, `Auth.AssistedRecoveryNotAllowed`) siguen el contrato de errores existente.

### 2.8 Política de contraseña

**Decisión:** mínimo de **15 caracteres** para contraseñas usadas como autenticación de un solo factor y mínimo de **8 caracteres** para contraseñas usadas únicamente como parte de MFA. Longitud máxima permitida de al menos **64 caracteres**, sin reglas de composición y sin cambio periódico obligatorio.

Fundamento: NIST SP 800-63B (documento consultado el 2026-12-03; página fechada 2025-08-26) exige 15 caracteres para contraseñas de un solo factor, permite 8 cuando la contraseña solo forma parte de MFA, recomienda permitir al menos 64, prohíbe las reglas de composición y prohíbe el cambio periódico [E19]. Es la fuente vigente y es más estricta que el mínimo actual de 6.

| Superficie | Estado actual | Cambio requerido en F1.J.1 |
|---|---|---|
| `CreateUserCommandValidator` | `MinimumLength(6)`, sin complejidad | `MinimumLength(15)`; sin reglas de composición. |
| `SuperAdminSettings.Password` | `MinLength(8)` | `MinLength(15)`. |
| Front `tenant-create-form.component.ts` | `minLength(8)` + patrón de mayúscula/dígito/símbolo | `minLength(15)` y eliminar el patrón (NIST prohíbe composición). |
| Front `base-login.component.ts` | `minLength(6)` en el formulario de login | Quitar la restricción de longitud del login: las cuentas legadas con menos de 15 deben poder autenticarse. |
| Nuevas pantallas de reset/change | No existen | Aplican 15, o 8 si la cuenta tiene MFA confirmado. |

**Cuentas existentes:** no se fuerza un cambio masivo. Una cuenta con contraseña anterior sigue autenticándose; la nueva política se aplica en el siguiente cambio o reset. Esto es coherente con la prohibición de cambio periódico de NIST y evita una ola de bloqueos.

**Fuera de alcance:** la comprobación contra listas de contraseñas comprometidas que NIST también exige no se implementa en F1.J.1; se registra como deuda separada y se reevalúa antes de declarar cumplimiento pleno de SP 800-63B.

---

## 3. Canal de correo y dominio

### 3.1 Requisitos de evaluación

1. Coste **cero perpetuo** y sin cláusulas comerciales (ADR 0014).
2. Envío transaccional por API o SMTP relay.
3. Dominio remitente propio, verificado, con SPF, DKIM y DMARC.
4. Cuota suficiente para recuperación, verificación y alertas de una etapa inicial.
5. Preferencia por proveedores sin tarjeta de crédito.
6. Contenido mínimo: correo del destinatario, token y metadatos de la marca; sin otra PII.

### 3.2 Dominio propio y coste real

| Hecho verificado | Fuente y fecha |
|---|---|
| Resend envía con un dominio que el operador posee (no compartido ni público). **Se debe añadir y verificar al menos un dominio para enviar con Resend.** | Documentación oficial de Resend, consultada el 2026-12-03 [E17] |
| SMTP2GO Free: 1.000 correos/mes, **200/día**, **25/hora**; el tope horario se elimina al verificar el dominio remitente. El alta rechaza correos de dominio público (Gmail/Yahoo). | FAQ y página de precios de SMTP2GO, consultadas el 2026-12-03 [E2][E18] |
| Un dominio `.com` estándar cuesta **11,81 USD** el primer año y **11,81 USD** de renovación. | API pública de precios de Porkbun, consultada el 2026-12-03 [E20] |

**Conclusión de coste:** el plan gratuito del proveedor es 0 USD, pero el dominio no lo es. Si el operador **ya posee** un dominio, el coste marginal del canal es 0 y solo hay que verificar DNS; si no lo posee, el canal tiene un coste recurrente de aproximadamente 11,81 USD/año y **no cumple ADR 0014** sin una excepción explícita del propietario.

**Matiz sobre SMTP2GO:** su FAQ no afirma que el dominio verificado sea obligatorio para enviar; afirma que verificarlo elimina el límite de 25 correos/hora [E18]. Por tanto, «SMTP2GO no entrega sin dominio verificado» es **NO VERIFICADO** [NV-8]. En la práctica se exige igualmente un dominio verificado para tener cuota útil y reputación; Resend sí lo exige de forma explícita [E17].

### 3.3 Evidencia de proveedores

Todos los datos de esta tabla fueron consultados el **2026-12-03**; la referencia remite a §8.

| Proveedor | Plan gratuito | Límites verificados | Condiciones y estado | Veredicto |
|---|---|---|---|---|
| **Resend** | Free | 3.000 correos/mes, 100/día, 3 dominios, retención 30 días, SMTP relay incluido [E1] | **Exige dominio propio verificado** [E17]; requisito de tarjeta **NO VERIFICADO** [NV-1] | Primario **solo si hay dominio** |
| **SMTP2GO** | Free | 1.000/mes, **200/día**, **25/hora**; el tope horario se elimina al verificar el dominio; sin tarjeta [E2][E18] | Alta rechaza correo público; DKIM/SPF automáticos; dominio verificado obligatorio **NO VERIFICADO** [NV-8] | Respaldo si hay dominio |
| **MailerSend** | Free | 500/mes, 100 peticiones API/día, 1 dominio, 1 plantilla, 1 usuario [E3] | Exige tarjeta incluso en el plan Free [E3] | Descartado por cuota y tarjeta |
| **Postmark** | Free | 100/mes, sin excesos; pensado para pruebas [E4] | Insuficiente para producción | Descartado |
| **Mailgun** | Free | 100/día, 0 USD/mes [E5] | Condiciones del plan Free (tarjeta, dominio sandbox, destinatarios autorizados) **NO VERIFICADAS** [NV-3] | Reserva |
| **Amazon SES** | Free Tier | Hasta 200 USD en créditos; plan gratuito 6 meses; créditos dentro de 12 meses [E6] | No es gratuito perpetuo | Descartado por ADR 0014 |
| **Brevo** | Free | «Free forever, no credit card needed»; límites numéricos no renderizados [E7] | Límites del plan Free **NO VERIFICADOS** [NV-4] | Reserva |
| **SendGrid / Twilio** | Trial | Solo se verificó «free trial, no credit card»; límites del plan gratuito **NO VERIFICADOS** [E8] [NV-5] | Sin datos suficientes | Descartado |
| **Gmail SMTP** | — | Límites exactos no renderizados en la página oficial [E9] [NV-6] | Uso transaccional desde una aplicación **NO VERIFICADO** | Descartado |

### 3.4 SMTP propio y relay gratuito

Un servidor SMTP propio tiene coste de licencia cero, pero exige IP pública con salida al puerto 25, registro PTR, SPF/DKIM/DMARC, calentamiento de reputación y gestión de abusos. La disponibilidad de salida al puerto 25 y de delegación PTR depende del proveedor de hosting y **NO ESTÁ VERIFICADA** [NV-7]. Por coste operativo y por falta de evidencia, se descarta para la primera fase.

Un «relay gratuito» es lo que ofrecen Resend, SMTP2GO, Mailgun, Brevo y MailerSend; no se evalúa como categoría separada. La decisión se toma entre relays con cuota verificada y, en todos los casos, con dominio propio.

### 3.5 Flujo asistido por administrador, primera entrega

Para usuarios sin correo utilizable, con correo corporativo que rebota, con el proveedor caído o, simplemente, porque el canal de correo aún no está habilitado:

1. Un `SuperAdmin` (identidades de plataforma) o un `TenantAdmin` (usuarios del tenant) inicia una recuperación asistida desde el panel.
2. El administrador se re-autentica (contraseña y, si ya está enrolado, segundo factor).
3. El sistema genera un **código de recuperación de un solo uso**, de 80 bits (16 caracteres base32), válido **15 minutos**, y lo muestra **una sola vez** para entrega fuera de banda (presencial o teléfono).
4. El usuario lo canjea en la misma pantalla de `confirm`.
5. Se audita la emisión y el canje con el administrador emisor, el usuario afectado, el motivo y la IP.

Condiciones:

- El emisor no puede recuperar la contraseña del usuario (solo habilitar el cambio); no se permite emitir códigos para uno mismo.
- El código se almacena solo como hash y se consume atómicamente.
- Un `TenantAdmin` no puede emitir códigos para `SuperAdmin` ni para usuarios de otro tenant.
- Un `TenantAdmin` **no puede emitir un código para sí mismo**: su recuperación, antes de MFA, la ejecuta un `SuperAdmin`; después de MFA, puede usar correo si lo tiene.
- Un `SuperAdmin` no puede emitir un código para sí mismo: su contraseña se restablece por la configuración de arranque (§2.5.1). Si ya tiene MFA confirmado, tras el reinicio debe completar el desafío con TOTP o con un código de recuperación; si perdió ambos y existe otro `SuperAdmin`, este puede emitirle un código asistido; si es el único, la recuperación exige una operación de base de datos autorizada y auditada fuera de estos flujos, registrada como riesgo residual en §6.3.
- Si el estado del tenant impide el acceso (ADR 0028), solo un `SuperAdmin` puede iniciar el flujo asistido.

Este flujo es 100 % gratuito y no requiere dominio, proveedor, tarjeta ni conectividad de correo. Por eso es la primera entrega de F1.J.1.

### 3.6 Decisión condicionada

**El canal de correo no se habilita en F1.J.1.** Se habilita en F1.J.4 solo si se cumple una de estas condiciones:

1. El operador ya posee un dominio propio y puede verificarlo (coste marginal 0).
2. El propietario aprueba una excepción a ADR 0014 para el registro anual del dominio [E20].

Si se cumple, **Resend es el primario** por cuota verificada (3.000/mes, 100/día), SMTP relay incluido y 3 dominios [E1], y **SMTP2GO es el respaldo** (1.000/mes, 200/día, sin tarjeta) [E2][E18]. Si el alta de Resend exige tarjeta y el operador no puede usarla, se conmuta a SMTP2GO sin cambiar el código, porque el puerto `IEmailSender` es el mismo.

Si no se cumple, el sistema se queda en el flujo asistido y **no** se implementa `request`. Esta es la aplicación de la regla de desempate de §6.4.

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

Los tres candidatos viables cumplen ADR 0013 (MIT o Apache-2.0, sin cláusulas comerciales) y ADR 0014 (coste cero). Otp.NET no publica una versión nueva desde 2025-12-01; para un algoritmo estable como TOTP se considera mantenimiento suficiente, y se revisa en F1.J.2. La elección entre Fido2 y WebAuthn.Net se difiere a F1.J.5, con un spike que compare API, soporte de `.NET 10`, documentación de RP ID y esfuerzo de integración; ambos están vivos y licenciados de forma compatible.

### 4.3 Impacto en el modelo de datos

Nuevas entidades (nombres definitivos se fijan en la migración de F1.J.2):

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

`TenantId` y RLS: las credenciales pertenecen al usuario, que puede ser de plataforma (`TenantId == null`). Se adopta el patrón de `Users`/`RefreshTokens`: acceso gobernado por `UserId` y por el scope de autenticación; la configuración exacta de RLS se valida en F1.J.2 contra ADR 0008 y ADR 0030, y no se afirma aquí.

### 4.4 Impacto en el flujo de login

El login pasa a dos pasos cuando el usuario tiene un segundo factor confirmado:

1. `POST /api/v1/auth/login` valida correo y contraseña como hoy (incluido el coste Argon2id anti-enumeración y el bloqueo).
2. Si el usuario no tiene un segundo factor confirmado y la política no lo exige, responde como hoy y escribe la cookie de refresh.
3. Si el usuario tiene un segundo factor confirmado, responde `200` con `{ mfaRequired: true, mfaToken, expiresAtUtc }` y **no** escribe cookie ni emite access/refresh token, aunque el flag de obligatoriedad esté apagado.
4. `POST /api/v1/auth/login/mfa` recibe `{ mfaToken, code }`, valida TOTP o código de recuperación y, solo entonces, emite `LoginResponse` y escribe la cookie.

`mfaToken` es un token opaco de 256 bits, almacenado como SHA-256, válido **5 minutos**, de un solo uso y con propósito limitado; no es un JWT para poder revocarlo e invalidarlo. El endpoint `/api/v1/auth/login/mfa` tiene su propio rate limit y su propio contador de fallos; un fallo devuelve `401` genérico y no revela si el código era TOTP o de recuperación. Tras **5 fallos** el `mfaToken` se invalida y se exige un nuevo login con contraseña, para que un atacante que ya conoce la contraseña no pueda agotar el espacio de 6 dígitos a lo largo de la ventana de 5 minutos.

La obligatoriedad se controla con `Security:Mfa:RequireForPrivilegedRoles` (por defecto `false` en F1.J.2). Se activa solo después de enrolar a todas las cuentas privilegiadas. Con el flag activo, un usuario privilegiado sin TOTP confirmado recibe `Auth.MfaEnrollmentRequired` y no recibe tokens; el alta se realiza con una sesión ya autenticada o con recuperación asistida.

**Interacción con la política de contraseña:** un usuario con MFA confirmado puede fijar contraseñas de 8 caracteres; sin MFA, el mínimo es 15 (§2.8). El cambio de política no se aplica retroactivamente a contraseñas existentes.

### 4.5 Impacto en el frontend Angular

`NalunPos-Front` (Angular 22) consume el contrato OpenAPI. Los cambios necesarios son:

- Máquina de estados del login: credenciales → `mfaRequired` → desafío → sesión. La cookie de refresh sigue siendo `HttpOnly`; el interceptor no cambia.
- Pantallas nuevas: confirmación de recuperación con token, cambio de contraseña autenticado, enrolamiento TOTP, desafío MFA y códigos de recuperación. La pantalla de solicitud por correo se añade solo en F1.J.4.
- El enrolamiento muestra el secreto y el URI `otpauth://` generado por el backend. No se usa un servicio externo de QR (privacidad). Renderizar el QR localmente requeriría un paquete npm nuevo y su evaluación bajo ADR 0013/0014; en la primera fase basta con el secreto copiable y el URI.
- Los códigos de recuperación se muestran una sola vez, con confirmación explícita de que el usuario los guardó.
- El frontend aplica política *fail-closed*: si el contrato indica `mfaRequired` y no puede completar el desafío, no intenta rutas alternativas.
- Validación de contraseña: 15 caracteres sin reglas de composición; el login no impone longitud para no bloquear cuentas legadas (§2.8).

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

La calibración exacta (umbrales y ventanas) se fija en F1.J.3 con pruebas de concurrencia contra SQL Server, no en este ADR.

### 5.2 Alertas de intentos

- **Disparador:** activación o renovación de un bloqueo por cuenta+IP, superación del umbral global, y pico de fallos agregado por tenant.
- **Destino:** panel del tenant para `TenantAdmin`/`Supervisor`; para `SuperAdmin`, panel de plataforma. El correo es un canal secundario, nunca el único.
- **Deduplicación:** una alerta por `(UserId, ventana)` y por `(TenantId, ventana)`; no se escribe una alerta por cada fallo.
- **Contenido:** usuario afectado, cantidad de fallos, rango de IPs (hash), ventana temporal y si se activó el umbral global. Sin contraseñas, tokens ni correos en claro.
- **Auditoría:** se reutiliza `AuditLog` con `PlatformScope.TenantId` para identidades de plataforma.

### 5.3 Orden obligatorio

1. **Recuperación operativa y desbloqueo sin correo** (F1.J.1): `confirm`, `change`, flujo asistido, política de contraseña y endurecimiento del seeder del `SuperAdmin`. Es la vía de escape antes de endurecer cualquier bloqueo.
2. **MFA TOTP** (F1.J.2): protege las identidades privilegiadas.
3. **Bloqueo cuenta+IP y alertas** (F1.J.3): una vez que existe recuperación y las alertas tienen destinatario.
4. **Canal de correo** (F1.J.4): solo si existe dominio propio verificado o el propietario aprueba la excepción de coste.
5. **WebAuthn** (F1.J.5): segunda fase de MFA, opcional.
6. **Deuda del hasher** (absorbida por F1.J.0, cerrada el 2026-12-04): parseo PHC, derivación con los parámetros del hash y rehash transparente al login. Ya no bloquea la subida del coste de Argon2id.

Invertir el orden (por ejemplo, activar cuenta+IP antes de la recuperación, o correo antes de MFA) repetiría el riesgo de §8.4 con más superficie de bloqueo o abriría una vía de recuperación sin segundo factor para cuentas privilegiadas.

---

## 6. Recomendación, fases, criterios y riesgos

### 6.1 Recomendación

Se adopta **recuperación con flujo asistido y token de un solo uso + MFA TOTP obligatorio para roles privilegiados + bloqueo cuenta+IP con alertas + canal de correo condicionado a dominio propio**, en el orden de §5.3. WebAuthn se pospone a F1.J.5. La deuda del hasher se corrigió en F1.J.0 sin cambiar el algoritmo.

### 6.2 Fases

| Fase | Alcance | Depende de | Criterio de cierre |
|---|---|---|---|
| **F1.J.1** | `confirm`/`change`, tokens de un solo uso, flujo asistido, desbloqueo, revocación de sesiones, política 15/8, endurecimiento del seeder del `SuperAdmin` (reset de bloqueo y revocación). | — | Criterios §6.2.1 (sin correo) completos; snapshot OpenAPI actualizado. |
| **F1.J.2** | TOTP, códigos de recuperación, login en dos pasos, enrolamiento, flag de obligatoriedad, pantallas Angular. | F1.J.1 | Criterios §6.2.2 completos; flag activable sin bloquear cuentas. |
| **F1.J.3** | Bloqueo cuenta+IP, umbral global, alertas deduplicadas y panel. | F1.J.1 | Pruebas de concurrencia y de no-bloqueo cruzado entre IPs. |
| **F1.J.4** | `request`, `IEmailSender`, adaptador Resend/SMTP2GO, worker, anti-enumeración, throttling. **Condicionada a dominio verificado.** | F1.J.2 + dominio | Criterios §6.2.1 (correo) completos; entrega real con SPF/DKIM/DMARC verificados. |
| **F1.J.5** | WebAuthn/passkeys con Fido2 o WebAuthn.Net, previa comparación documentada. | F1.J.2 | Registro y autenticación con al menos un autenticador real; recuperación si se pierde. |
| **F1.J.6** | **Absorbida por F1.J.0 (cerrada el 2026-12-04).** Deuda del hasher: parseo separado de derivación, parámetros PHC y `NeedsRehash`. | - | Criterios de §7.3 completos y verificados en F1.J.0. |

#### 6.2.1 Criterios de aceptación de recuperación

**F1.J.1, sin correo:**

1. El flujo asistido exige re-autenticación del administrador, no permite auto-emisión, limita la emisión por administrador y tenant, y audita emisión y canje.
2. Un `TenantAdmin` no puede emitir código para sí mismo ni para otro tenant; un `SuperAdmin` no puede emitir código para sí mismo.
3. El código asistido es de un solo uso, expira a los 15 minutos con `TimeProvider` falso y se consume atómicamente.
4. `confirm` y `change` revocan **todos** los refresh tokens activos; el refresh con el token anterior devuelve `401`.
5. `confirm` reinicia `FailedLoginAttempts` y `LockoutEndUtc`; el login inmediato funciona.
6. Una contraseña de 14 caracteres sin MFA se rechaza con `Auth.WeakPassword`; una de 15 se acepta. Con MFA confirmado, 8 se acepta y 7 se rechaza.
7. El cambio de configuración del `SuperAdmin` seguido de reinicio rota la contraseña; tras el endurecimiento, también reinicia el bloqueo y revoca los refresh tokens.
8. El token no aparece en la URL, en logs ni en la auditoría.
9. El snapshot OpenAPI se regenera y el chequeo `has-pending-model-changes` queda limpio.

**F1.J.4, con correo (solo si se habilita):**

10. `request` devuelve `202` con cuerpo y cabeceras idénticos para cuenta existente, inexistente, inactiva, bloqueada y `SuperAdmin`.
11. La ruta `request` ejecuta exactamente una inserción y **ninguna** lectura de `Users`; se verifica con una prueba de integración que cuente comandos SQL o con un interceptor de pruebas.
12. El token de correo es de un solo uso, expira a los 30 minutos y una nueva solicitud invalida el anterior.
13. La sexta solicitud por IP en 15 minutos devuelve `429`; la cuarta emisión por correo en una hora devuelve `202` sin correo.
14. Un `SuperAdmin` no recibe correo nunca; un `TenantAdmin` sin MFA tampoco; un `TenantAdmin` con MFA sí.
15. El dominio está verificado y el envío de prueba pasa SPF, DKIM y DMARC.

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
| Coste del dominio | El canal de correo no cumple ADR 0014 | Flujo asistido primero; correo solo con dominio existente o excepción del propietario. |
| Correo en spam o rebotado | Recuperación inoperativa | SPF/DKIM/DMARC, prueba real, flujo asistido y alerta de `DeliveryState=Failed`. |
| Cambio o retirada del plan gratuito | Pérdida del canal | `IEmailSender` abstracto, segundo proveedor y flujo asistido permanente. |
| Compromiso del correo del usuario | Toma de cuenta | Token corto y de un solo uso, revocación de sesiones, MFA para privilegiados y aviso de cambio. |
| Abuso del reset (email bombing) | Coste y molestia | Rate limit por IP, throttle por identidad, respuesta uniforme y purga. |
| Bloqueo dirigido (ADR 0023 §8.4) | DoS de cuenta | Recuperación/desbloqueo, bloqueo cuenta+IP y umbral global. |
| Pérdida del dispositivo MFA | Bloqueo del usuario | 10 códigos de recuperación y recuperación asistida auditada; para el único `SuperAdmin` sin códigos, operación de base de datos autorizada y auditada. |
| Secreto del `SuperAdmin` en configuración | Exposición del máximo privilegio | Almacén de secretos, acceso restringido, rotación por el mismo procedimiento y MFA. |
| El seeder no revoca sesiones | Sesión comprometida sobrevive al reset | F1.J.1 añade revocación y reset de bloqueo al seeder. |
| Robo del secreto TOTP en reposo | Bypass del segundo factor | Cifrado con Data Protection y key ring fuera de la base. |
| Access token vigente tras el reset | Ventana de sesión comprometida | Residuo acotado a 5–120 min (60 por defecto), documentado; revisión posterior. |
| Cambio de contrato OpenAPI | Ruptura del frontend | Snapshot versionado, despliegue coordinado y pruebas de contrato. |
| Desfase de reloj | Falsos negativos TOTP | ±1 paso, NTP en servidores y telemetría de fallos. |
| Deuda del hasher | Falsos negativos al rotar parámetros | **Cerrada en F1.J.0**; el coste de Argon2id ya puede elevarse con rehash transparente. |

### 6.4 Regla de desempate por dato medible

Cada decisión abierta se desempata con un dato concreto, medido en la fase indicada:

| Decisión abierta | Dato que la desempata | Cuándo se mide | Umbral propuesto |
|---|---|---|---|
| ¿Correo o solo asistido? | Coste anual del dominio y recuperaciones asistidas por mes | 30 días después de F1.J.1 | Si hay menos de 10 recuperaciones/mes, no se justifica el dominio; si hay más, se evalúa F1.J.4. |
| ¿Resend o SMTP2GO? | Tasa de entrega/rebote de 20 envíos de prueba y requisito de tarjeta | Primera semana de F1.J.4 | Gana el que entregue ≥ 95 % sin tarjeta; si empatan, gana el de mayor cuota verificada. |
| ¿15 o 8 con MFA? | Porcentaje de cuentas con MFA confirmado y tickets por contraseña olvidada | 30 días después de F1.J.2 | Con ≥ 90 % de MFA, se permite 8 para esas cuentas; si hay quejas, se reevalúa. |
| ¿MFA obligatorio para `Supervisor`? | Tasa de enrolamiento completado en 14 días y tickets de soporte | 14 días después de F1.J.2 | Si el enrolamiento es < 80 %, se revisa la obligatoriedad o se amplía el plazo. |
| Umbral global 50/15 min | Falsos positivos (bloqueos de titulares) por 1.000 logins | 30 días después de F1.J.3 | Si supera 1 por 1.000, se sube el umbral; si hay ataques sostenidos, se baja. |
| ¿WebAuthn ahora o después? | Tasa de éxito de passkeys en un piloto de 5 usuarios y coste de soporte | Durante F1.J.5 | Si el piloto no alcanza 80 % de éxito, se mantiene TOTP como principal. |
| Rehash objetivo de Argon2id | Latencia p95 de verificación en el hardware de producción | F1.J.0 (mecanismo listo) / medición en producción | Si p95 > 250 ms, no se sube el coste. |

Si el dato no se puede medir en la fecha prevista, la decisión se pospone y se mantiene la opción conservadora (asistido, 15 caracteres, umbral actual, TOTP).

---

## 7. Deuda del hasher (cerrada en F1.J.0)

La deuda registrada en ADR 0023 quedó **cerrada en F1.J.0**. Se conserva el diagnóstico original como contexto y se documenta la corrección implementada.

### 7.1 Parámetros PHC ignorados

`PasswordHasher.VerifyPassword` detecta el prefijo `$argon2id$`, extrae `salt` y `hash` y llama a `_keyDerivation`, que usa las constantes del proceso (`m=65536`, `t=3`, `p=1`). Los valores `m`, `t` y `p` declarados en el hash PHC **no se leen**. Consecuencias:

- Un hash emitido con otros parámetros no se puede verificar: falso negativo.
- No se puede rotar el coste de forma gradual (subir `m` o `t` y rehashear al iniciar sesión).
- No se pueden aceptar hashes legados con distinto coste.

### 7.2 El `try` envuelve la derivación

El `try` de `VerifyPassword` captura `FormatException`, `BCrypt.Net.SaltParseException` y `ArgumentException` alrededor de **todo** el bloque, incluida la llamada a `_keyDerivation`. Un fallo real de configuración o de parámetros de Argon2id que se manifieste como `ArgumentException` se confunde con un hash malformado y se devuelve `false`, ocultando un error operativo y produciendo un rechazo de credenciales falso.

### 7.3 Corrección implementada en F1.J.0

1. **Parseo separado de la derivación.** `TryParsePhc` valida el formato PHC (6 segmentos, `argon2id`, `v=19`, `m`/`t`/`p` en orden, base64 válido, salt de 16 bytes y hash de 32 bytes) y devuelve `false` solo por formato. La derivación se ejecuta **fuera** del `try` de parseo; sus excepciones se propagan.
2. **Honrar `m`/`t`/`p`.** `Argon2Parameters` se construye desde el PHC y se pasa a la derivación. La versión se valida como `v=19` porque Konscious no expone otra.
3. **`NeedsRehash`.** Devuelve `true` para hashes nulos/vacíos, BCrypt legado, PHC inválido o coste inferior a `m=65536`, `t=3`, `p=1`. Un paralelismo superior no exige rehash.
4. **Mantener BCrypt como legado.** El camino BCrypt conserva sus capturas específicas (`SaltParseException`/`ArgumentException`) y migra a Argon2id en el siguiente login exitoso.
5. **Rehash en login.** Tras verificar la contraseña una sola vez y validar el estado del tenant, `LoginCommandHandler` actualiza el hash con `User.UpdatePassword`; `RefreshTokenStore.IssueAsync` persiste usuario y refresh token en el mismo `SaveChanges`.
6. **Pruebas deterministas.** `PasswordHasherTests` cubre parámetros distintos, límites, malformados y propagación; `LoginCommandHandlerTests` cubre el rehash y «Verify exactamente una vez»; la integración contra SQL Server verifica que un hash BCrypt legado se reemplaza por Argon2id junto al refresh token.

Criterio de cierre: **cumplido en F1.J.0** con la suite en verde (42 pruebas del hasher, 4 del handler y la integración de rehash).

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
| E17 | Resend: se debe añadir y verificar al menos un dominio propio para enviar | https://resend.com/docs/dashboard/domains/introduction | Verificado |
| E18 | SMTP2GO Free: 1.000/mes, 200/día, 25/hora; el tope horario se elimina al verificar el dominio remitente | https://www.smtp2go.com/faq/ | Verificado |
| E19 | NIST SP 800-63B: 15 caracteres para un solo factor, 8 con MFA, máximo ≥ 64, sin composición ni cambio periódico | https://pages.nist.gov/800-63-4/sp800-63b.html (página fechada 2025-08-26) | Verificado |
| E20 | Dominio `.com` estándar: 11,81 USD de registro, 11,81 USD de renovación y 11,81 USD de transferencia | https://api.porkbun.com/api/json/v3/pricing/get | Verificado |
| NV-1 | Resend: ¿exige tarjeta en el plan Free? | https://resend.com/pricing | NO VERIFICADO |
| NV-3 | Mailgun: condiciones del plan Free (tarjeta, sandbox, destinatarios autorizados) | https://www.mailgun.com/pricing/ | NO VERIFICADO |
| NV-4 | Brevo: límites numéricos del plan Free | https://www.brevo.com/pricing/ | NO VERIFICADO |
| NV-5 | SendGrid: límites del plan gratuito | https://www.twilio.com/en-us/products/email-api/pricing | NO VERIFICADO |
| NV-6 | Gmail SMTP: condiciones de uso transaccional desde una aplicación | https://support.google.com/mail/answer/22839 | NO VERIFICADO |
| NV-7 | SMTP propio: salida al puerto 25 y delegación PTR del hosting | Sin proveedor concreto | NO VERIFICADO |
| NV-8 | SMTP2GO: ¿exige dominio verificado para entregar a destinatarios arbitrarios? | https://www.smtp2go.com/faq/ | NO VERIFICADO |

---

## 9. Consecuencias

### 9.1 Positivas

- La cuenta deja de depender de intervención manual desde F1.J.1: recuperación y desbloqueo con token corto, de un solo uso y flujo asistido auditado.
- El bloqueo dirigido de ADR 0023 §8.4 deja de ser una denegación de servicio efectiva: hay vía de escape y el bloqueo pasa a cuenta+IP.
- El canal de correo no se convierte en una dependencia de pago oculta: se habilita solo con dominio propio o excepción explícita, y el flujo asistido sigue disponible.
- Las identidades privilegiadas dejan de estar protegidas solo por contraseña, con una librería MIT compatible con `.NET 10` y sin servicio externo.
- La política de contraseña se alinea con NIST SP 800-63B y elimina reglas de composición que la propia NIST desaconseja.
- La deuda del hasher queda cerrada en F1.J.0 con parseo PHC, derivación con los parámetros del hash, `NeedsRehash` y rehash transparente al login, cubierta por pruebas deterministas.

### 9.2 Negativas y trade-offs aceptados

- El flujo asistido exige intervención humana y no es self-service; es el precio de no depender de un dominio ni de un proveedor.
- Nuevas tablas y nuevos endpoints: más superficie de datos y de contrato, con migraciones y snapshot OpenAPI en las fases de implementación.
- El login en dos pasos añade fricción y una pantalla nueva en Angular.
- TOTP exige un dispositivo y un reloj razonablemente sincronizado; los códigos de recuperación y el flujo asistido son la válvula de escape.
- El access token ya emitido sobrevive al reset hasta su expiración (60 min por defecto).
- El password del `SuperAdmin` permanece en configuración por el diseño actual del seeder, con el riesgo operativo que eso implica.
- La obligatoriedad de MFA se activa con un flag; mientras esté apagado, la deuda de enrolamiento existe y se audita.
- La comprobación de contraseñas comprometidas de NIST queda pendiente y se registra como deuda separada.

### 9.3 Lo que este ADR no decide

- El precio concreto del registrador si el operador no posee dominio; se usa 11,81 USD/año como referencia, no como compromiso de compra.
- La revocación inmediata del access token (requiere `SecurityStamp` o validación por petición).
- El proveedor definitivo de passkeys entre Fido2 y WebAuthn.Net; se decide en F1.J.5 con el spike.
- La implementación concreta de RLS para las credenciales MFA; se valida en F1.J.2.
- Cifrado del secreto TOTP con un KMS externo; la primera fase usa Data Protection con key ring persistido fuera de la base.
- La comprobación contra listas de contraseñas comprometidas.
- Cualquier cambio de código, prueba, paquete, migración o snapshot OpenAPI en esta tarea.
