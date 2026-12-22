using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pos.Api.Authentication;
using Pos.Api.BackgroundServices;
using Pos.Api.Common;
using Pos.Api.Extensions;
using Pos.Api.Middleware;
using Pos.Api.ModelBinding;
using Pos.Api.Options;
using Pos.Application;
using Pos.Infrastructure;
using Pos.Infrastructure.Persistence.Context;
using Pos.Infrastructure.Persistence.Seed;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// 1. Observabilidad (Logging JSON Estructurado y OpenTelemetry)
builder.Services.AddCustomObservability(builder.Logging);

// 2. Versionado de API
builder.Services.AddCustomApiVersioning();

// 3. Rate Limiting Nativo (.NET 10)
builder.Services.AddCustomRateLimiting(builder.Configuration);

// 3b. ForwardedHeaders: proxies/redes conocidas validadas al arranque (F1.I.2, ADR 0037).
//     Las entradas mal formadas abortan el host; en Production sin proxies/redes se advierte.
builder.Services.AddSingleton<IValidateOptions<ForwardedHeadersSettings>, ForwardedHeadersOptionsValidator>();
builder.Services.AddOptions<ForwardedHeadersSettings>()
    .Bind(builder.Configuration.GetSection(ForwardedHeadersSettings.SectionName))
    .ValidateOnStart();

// 3c. Transporte HTTP: HSTS y redirección HTTPS gobernados por un flag explícito
//     (F1.I.2.b, ADR 0037). El valor seguro por defecto es true. Sin validador propio:
//     no se programa ValidateOnStart.
builder.Services.AddOptions<TransportSettings>()
    .Bind(builder.Configuration.GetSection(TransportSettings.SectionName));

// 4. Inyección de dependencias de capas Clean Architecture (Application + Infrastructure)
builder.Services
    .AddApplicationServices()
    .AddInfrastructureServices(builder.Configuration);

// 5. Registro de configuración para OutboxWorker, InvoiceReconciliation y SuperAdminSettings con ValidateOnStart
builder.Services.AddOptions<OutboxSettings>()
    .Bind(builder.Configuration.GetSection(OutboxSettings.SectionName))
    .ValidateDataAnnotations()
    .Validate(settings => settings.BatchSize * settings.MessageTimeoutSeconds < settings.LeaseDurationSeconds,
        "Invariante violada: BatchSize * MessageTimeoutSeconds debe ser estrictamente menor que LeaseDurationSeconds para prevenir expiración prematura de leases.")
    .ValidateOnStart();

builder.Services.AddOptions<InvoiceReconciliationSettings>()
    .Bind(builder.Configuration.GetSection("InvoiceReconciliation"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<SuperAdminSettings>()
    .Bind(builder.Configuration.GetSection(SuperAdminSettings.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<Pos.Infrastructure.TenantStatusOptions>()
    .Bind(builder.Configuration.GetSection(Pos.Infrastructure.TenantStatusOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<Pos.Infrastructure.AccessTokenLifetimeOptions>()
    .Bind(builder.Configuration.GetSection(Pos.Infrastructure.AccessTokenLifetimeOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// 5b. Registro de opciones de Refresh Token con ValidateOnStart
builder.Services.AddOptions<Pos.Application.Common.Options.RefreshTokenOptions>()
    .Bind(builder.Configuration.GetSection(Pos.Application.Common.Options.RefreshTokenOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<RefreshTokenPurgeSettings>()
    .Bind(builder.Configuration.GetSection(RefreshTokenPurgeSettings.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// 5c. Audiencias de sesión (F1.J.1): Origin → {Platform, Tenant} y cookie por audiencia.
//     El validador es el único mecanismo (fail-fast): orígenes válidos, sin solapes,
//     cookies distintas y orígenes consistentes con CorsSettings:AllowedOrigins.
builder.Services.AddSingleton<IValidateOptions<AuthAudiencesOptions>, AuthAudiencesOptionsValidator>();
builder.Services.AddOptions<AuthAudiencesOptions>()
    .Bind(builder.Configuration.GetSection(AuthAudiencesOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<AuthAudiencesOptions>(
    sp => sp.GetRequiredService<IOptions<AuthAudiencesOptions>>().Value);
builder.Services.AddSingleton<IClientAudienceResolver, ClientAudienceResolver>();

// 5d. Política de bloqueo progresivo por cuenta (F1.I.1). La validación se ejecuta
// con IStartupValidator antes de tocar la base de datos (ADR 0035).
builder.Services.AddOptions<Pos.Application.Common.Options.LoginLockoutOptions>()
    .Bind(builder.Configuration.GetSection(Pos.Application.Common.Options.LoginLockoutOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Exponer los POCOs de opciones como singletons para inyección directa en handlers de Application
builder.Services.AddSingleton<Pos.Application.Common.Options.RefreshTokenOptions>(
    sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Pos.Application.Common.Options.RefreshTokenOptions>>().Value);
builder.Services.AddSingleton<Pos.Application.Common.Options.LoginLockoutOptions>(
    sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Pos.Application.Common.Options.LoginLockoutOptions>>().Value);

// 6. Registro de Background Workers
builder.Services.AddHostedService<OutboxProcessorBackgroundService>();
builder.Services.AddHostedService<InvoiceReconciliationBackgroundService>();
builder.Services.AddHostedService<RefreshTokenPurgeBackgroundService>();

// 7. Autenticación JWT y Autorización Fail-Closed
builder.Services.AddCustomAuthentication(builder.Configuration);

// 8. Configuración de CORS. Un único mecanismo de validación (ADR 0035):
//    - CorsSettings es un POCO simple (sin IValidatableObject ni data annotations).
//    - CorsOriginsOptionsValidator (IValidateOptions<CorsSettings>) es la única validación
//      y construye el mensaje con la clave de configuración y el origen ofensor.
//    - ValidateOnStart() sólo programa la validación; no se registra .Validate(...).
builder.Services.AddSingleton<IValidateOptions<CorsSettings>, CorsOriginsOptionsValidator>();
builder.Services.AddOptions<CorsSettings>()
    .Bind(builder.Configuration.GetSection(CorsSettings.SectionName))
    .ValidateOnStart();

builder.Services.AddCustomCors();

// 9. Configuración de Controladores y ProblemDetails
builder.Services.AddControllers(options =>
    {
        // Contrato de filtros de fecha en query string: instante UTC con offset explícito.
        options.ModelBinderProviders.Insert(0, new UtcInstantModelBinderProvider());
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        // Los errores automáticos de enlace/validación también son ProblemDetails RFC 9457.
        // Sin esto, los controladores con [Produces(application/json)] (Auth, Warehouses)
        // devolvían un ProblemDetails con content-type application/json.
        options.InvalidModelStateResponseFactory = context =>
        {
            var problemDetailsFactory = context.HttpContext.RequestServices
                .GetRequiredService<ProblemDetailsFactory>();
            var validationProblemDetails = problemDetailsFactory.CreateValidationProblemDetails(
                context.HttpContext,
                context.ModelState);

            // IProblemDetailsService serializa el tipo declarado ProblemDetails: los errores de
            // ValidationProblemDetails se trasladan a Extensions para no perderlos.
            var problemDetails = new ProblemDetails
            {
                Type = validationProblemDetails.Type,
                Title = validationProblemDetails.Title,
                Status = StatusCodes.Status400BadRequest,
                Detail = validationProblemDetails.Detail,
                Instance = validationProblemDetails.Instance
            };
            if (validationProblemDetails.Errors.Count > 0)
            {
                problemDetails.Extensions["errors"] = validationProblemDetails.Errors;
            }

            string? tenantFilterCode = TenantListModelStateCodes.Resolve(
                context.ActionDescriptor,
                context.ModelState)
                ?? TenantProvisioningModelStateCodes.Resolve(
                    context.ActionDescriptor,
                    context.ModelState);
            if (tenantFilterCode is not null)
            {
                problemDetails.Extensions["code"] = tenantFilterCode;
            }

            return new ProblemDetailsActionResult(problemDetails);
        };
    })
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());

        // Contrato de entrada estricto (F1.J.0). Único punto de configuración para todos
        // los endpoints [FromBody]:
        //   - Un campo desconocido no se ignora: el body se rechaza (400).
        //   - Un parámetro de constructor no nullable y sin valor por defecto es requerido:
        //     un body `{}` no puede enlazar `false`, `0` o `null` silenciosamente.
        // Los parámetros nullable o con valor por defecto siguen siendo opcionales por diseño.
        options.JsonSerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.JsonSerializerOptions.RespectRequiredConstructorParameters = true;
    });
builder.Services.AddCustomProblemDetails();

// 10. Configuración de OpenAPI y Scalar
builder.Services.AddCustomOpenApi();

// 10b. Escritor de cookie de refresh token (F1.G)
builder.Services.AddScoped<RefreshTokenCookieWriter>();

// 11. Health Checks nativos (.NET 10 / H13)
builder.Services.AddCustomHealthChecks();

var app = builder.Build();

// Fail-fast determinista de la configuración (ADR 0035): IStartupValidator ejecuta las
// validaciones registradas con ValidateOnStart (CORS incluido) ANTES de cualquier acceso
// a la base de datos, para que un error de configuración no se enmascare con un fallo de
// infraestructura. ValidateOnStart mantiene además el fail-fast del host en el arranque.
app.Services.GetRequiredService<IStartupValidator>().Validate();

// Inicialización determinista y fail-fast de Base de Datos y Seeder
await app.InitializeDatabaseAsync();

// Pipeline de middlewares (orden crítico):
// 1. ForwardedHeaders: PRIMERO, para que la IP real esté disponible desde el inicio
app.UseCustomForwardedHeaders();

// 2. CorrelationId y ExceptionHandler nativo (.NET 10 / RFC 9457)
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference("/scalar", options =>
    {
        options.WithTitle("Nalun POS API Documentation")
               .WithTheme(ScalarTheme.Purple);
    }).AllowAnonymous();
}

// Transporte seguro gobernado por Transport:RequireHttps (F1.I.2.b, ADR 0037). No depende
// del nombre del entorno: cualquier entorno con el flag activo emite HSTS y redirige.
// ForwardedHeaders ya se ejecuta arriba, de modo que X-Forwarded-Proto se respeta antes
// de HSTS y de la redirección HTTPS.
app.UseTransportSecurity();

app.UseCors("AllowFrontend");
app.UseAuthentication();
app.UseMiddleware<TenantResolutionMiddleware>();
app.UseMiddleware<TenantStatusEnforcementMiddleware>();
app.UseAuthorization();
app.UseRateLimiter();
app.MapCustomHealthChecks();
app.MapControllers();

app.Run();

public partial class Program;
