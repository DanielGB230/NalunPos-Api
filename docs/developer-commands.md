# Guía de Comandos CLI para Desarrollo — Nalun POS Backend

Esta guía contiene la referencia rápida de los comandos oficiales de la CLI de .NET 10 y Entity Framework Core para la administración, compilación, ejecución y seguridad del backend de **Nalun POS**.

> **Nota importante de ubicación**: Todos estos comandos deben ejecutarse desde la raíz del proyecto backend (`D:\NalunPosApp\NalunPos-Api`).

---

## 1. Gestión de Base de Datos (Entity Framework Core)

Los comandos de base de datos utilizan siempre el flag `--project` apuntando a la capa de Infraestructura y `--startup-project` apuntando a la API de arranque.

### Crear una Nueva Migración (Generada automáticamente por EF Core en `src/Pos.Infrastructure/Migrations`)
```bash
dotnet ef migrations add <NombreDeLaMigracion> --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Aplicar Migraciones y Actualizar la Base de Datos
```bash
dotnet ef database update --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Revertir / Eliminar la Última Migración (No Aplicada)
```bash
dotnet ef migrations remove --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Eliminar (Drop) la Base de Datos Completa
```bash
dotnet ef database drop --force --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Recrear la Base de Datos desde Cero (Entorno de Desarrollo)
Dado que el proyecto se encuentra en etapa de desarrollo activo sin datos reales en producción ni datos heredados, la estrategia oficial para restablecer o regenerar el esquema relacional limpio consiste en eliminar la base y reaplicar las migraciones consolidadas:
```bash
# 1. Eliminar la base de datos completa de forma forzada
dotnet ef database drop --force --project src/Pos.Infrastructure --startup-project src/Pos.Api

# 2. Aplicar la migración inicial limpia (InitialCreate) incluyendo RLS y restricciones Check
dotnet ef database update --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Listar las Migraciones Existentes
```bash
dotnet ef migrations list --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Restaurar Herramientas Locales (.NET Tools fijadas en `.config/dotnet-tools.json`)
```bash
dotnet tool restore
```

### Validar que no existan Cambios Pendientes en el Modelo de EF Core
```bash
dotnet ef migrations has-pending-model-changes --project src/Pos.Infrastructure --startup-project src/Pos.Api
```

### Generar Bundle de Migraciones para Producción / CI (ADR 0019)
```bash
# En Windows (genera efbundle.exe)
dotnet ef migrations bundle --project src/Pos.Infrastructure --startup-project src/Pos.Api --output ./efbundle.exe --configuration Release

# En Linux / CI (genera efbundle)
dotnet ef migrations bundle --project src/Pos.Infrastructure --startup-project src/Pos.Api --output ./efbundle --configuration Release
```

### Ejecutar Bundle de Migraciones contra la Base de Datos
```bash
./efbundle --connection "Server=localhost,1433;Database=PosIntegrationTests;User Id=sa;Password=Your_password123!;TrustServerCertificate=True;"
```

### Interacción entre `efbundle` en CI y `MsSqlTestFixture`
En el pipeline de integración continua (CI) y en pruebas locales:
1. **Validación de Artefacto Ejecutable (`efbundle`)**: En CI se construye y ejecuta `./efbundle` contra SQL Server para verificar que el bundle autocontenido de producción compila y aplica limpiamente todas las migraciones relacionales sin requerir el SDK de .NET.
2. **Ciclo de Vida de Pruebas de Integración (`MsSqlTestFixture`)**:
   - Por defecto, `MsSqlTestFixture.InitializeAsync()` invoca `EnsureDeletedAsync()` seguido de `MigrateAsync()` sobre la base de pruebas (que obligatoriamente debe llamarse `*Tests`) para garantizar aislamiento y determinismo absoluto en cada ejecución.
   - **Preservación opcional del esquema migrado por el bundle**: Si se define la variable de entorno `IntegrationTests__SkipEnsureDeleted=true`, el fixture omite `EnsureDeletedAsync()` y ejecuta únicamente `MigrateAsync()` de forma idempotente, preservando la base de datos previamente inicializada por `efbundle`.

---

## 2. Gestión de Seguridad (User Secrets)

Los secretos locales de desarrollo permiten almacenar cadenas de conexión y claves JWT sin exponer datos sensibles en el control de versiones (Git).

### Listar Todos los Secretos Guardados
```bash
dotnet user-secrets list --project src/Pos.Api
```

### Agregar o Modificar un Secreto (ej. Cadena de Conexión)
```bash
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\mssqllocaldb;Database=NalunPosDb;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True;" --project src/Pos.Api
```

### Eliminar un Secreto Específico
```bash
dotnet user-secrets remove "ConnectionStrings:DefaultConnection" --project src/Pos.Api
```

### Inicializar User Secrets (Solo en caso de configurar un entorno nuevo)
```bash
dotnet user-secrets init --project src/Pos.Api
```

---

## 3. Compilación, Pruebas y Ejecución

### Limpiar los Binarios de la Solución
```bash
dotnet clean
```

### Compilación Estricta (TreatWarningsAsErrors=true)
```bash
dotnet build
```

### Ejecutar Todas las Pruebas (Unitarias, Arquitectura e Integración)
```bash
dotnet test
```

### Ejecutar Pruebas de Integración con SQL Server
Las pruebas de integración (`Pos.IntegrationTests`) se conectan directamente a la instancia de SQL Server configurada mediante la variable de entorno exclusiva `IntegrationTests__ConnectionString` o `tests/Pos.IntegrationTests/appsettings.IntegrationTests.json`, sin depender de Docker ni Testcontainers.
> **Regla de seguridad Fail-Closed**: El nombre de la base de datos DEBE terminar obligatoriamente en `Tests` (ej. `PosIntegrationTests`). Si no termina en `Tests`, la ejecución abortará inmediatamente para prevenir el borrado accidental (`EnsureDeletedAsync`) de bases de desarrollo o producción.

```bash
# Configurar la variable exclusiva de pruebas de integración si difiere del valor por defecto
$env:IntegrationTests__ConnectionString="Server=localhost,1433;Database=PosIntegrationTests;User Id=sa;Password=Your_password123!;TrustServerCertificate=True;"
dotnet test tests/Pos.IntegrationTests
```

### Ejecutar la API Forzando el Perfil HTTPS
```bash
dotnet run --project src/Pos.Api --launch-profile "https"
```

### Probar HTTPS Local con Certificado de Desarrollo (Gratuito, sin tocar CI)
El perfil `https` escucha en `https://localhost:7232` y `http://localhost:5073`. El certificado
de desarrollo de .NET es gratuito y sólo afecta al almacén de certificados del usuario.

```powershell
# 1. Comprobar y confiar en el certificado de desarrollo (sólo la primera vez)
dotnet dev-certs https --check
dotnet dev-certs https --trust

# 2. Arrancar la API con el perfil HTTPS
dotnet run --project src/Pos.Api --launch-profile "https"

# 3. Verificar el endpoint de salud (curl.exe incluido en Windows)
curl.exe https://localhost:7232/health/live
```

- Si el certificado aún no es de confianza, `curl.exe -k https://localhost:7232/health/live`
  permite comprobar el endpoint sin validar la cadena.
- `--trust` no modifica el repositorio ni el pipeline: el CI sigue usando HTTP/TestServer y no
  ejecuta `dotnet dev-certs`.
- Para simular un proxy inverso en local, configure
  `ForwardedHeaders__KnownProxies__0=127.0.0.1` y envíe `X-Forwarded-For` /
  `X-Forwarded-Proto`. Sin esa configuración, la API ignora ambas cabeceras (fail-closed).
- `Transport:RequireHttps` es `true` por defecto en `appsettings.json`; Development lo
  desactiva en `appsettings.Development.json` para permitir HTTP local. Si ejecuta la API
  fuera de Development sin proxy conocido, mantenga el flag activo y declare el proxy en
  `ForwardedHeaders__KnownProxies__0` para que `X-Forwarded-Proto: https` evite un bucle de
  redirección: la API vería HTTP y redirigiría a HTTPS detrás de un proxy TLS.

---

## 4. Gobernanza del Contrato OpenAPI y Detección de Deriva (ADR 0024)

El contrato de la API se encuentra versionado de forma determinista en `docs/api/openapi.v1.json` como la fuente de verdad única para el frontend y clientes externos.

### Verificar Contrato contra el Snapshot (Sin Modificarlo)
```bash
dotnet test tests/Pos.IntegrationTests/Pos.IntegrationTests.csproj -c Release --filter FullyQualifiedName~OpenApiContractSnapshotTests
```

### Actualizar el Snapshot OpenAPI (Solo ante Cambios Autorizados de Contrato)
La prueba jamás sobrescribe el snapshot de forma automática durante ejecuciones estándar de `dotnet test`. Para regenerar y actualizar el snapshot determinista tras modificar intencionalmente endpoints, DTOs o metadatos:

```powershell
# En PowerShell (Windows)
$env:UPDATE_OPENAPI_SNAPSHOT="true"
dotnet test tests/Pos.IntegrationTests/Pos.IntegrationTests.csproj -c Release --filter FullyQualifiedName~OpenApiContractSnapshotTests
$env:UPDATE_OPENAPI_SNAPSHOT=""
```

```bash
# En Bash (Linux / CI)
UPDATE_OPENAPI_SNAPSHOT=true dotnet test tests/Pos.IntegrationTests/Pos.IntegrationTests.csproj -c Release --filter FullyQualifiedName~OpenApiContractSnapshotTests
```
