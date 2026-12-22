using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Architecture.Tests.Support;
using Xunit;

namespace Pos.Architecture.Tests;

/// <summary>
/// Guardas de autorización (F1.J.0.b): listas blancas cerradas de exenciones, prohibición de
/// anonimato fuera de la lista blanca, FallbackPolicy no removible, catálogo cerrado de permisos
/// de tenant y ausencia de permisos de plataforma en roles de tenant.
/// </summary>
public class AuthorizationGovernanceTests
{
    private static readonly Assembly ApplicationAssembly = typeof(IEventBus).Assembly;

    /// <summary>Únicos casos de uso públicos (sin autenticación) permitidos en toda la aplicación.</summary>
    private static readonly HashSet<string> PublicUseCaseAllowlist = new(StringComparer.Ordinal)
    {
        "Pos.Application.Authentication.Commands.Login.LoginCommand",
        "Pos.Application.Authentication.Commands.RefreshToken.RefreshTokenCommand",
        "Pos.Application.Authentication.Commands.Logout.LogoutCommand"
    };

    /// <summary>Únicos casos de uso autenticados sin permiso explícito permitidos.</summary>
    private static readonly HashSet<string> AuthenticatedOnlyAllowlist = new(StringComparer.Ordinal)
    {
        "Pos.Application.Authentication.Queries.GetCurrentUser.GetCurrentUserQuery",
        "Pos.Application.Notifications.Queries.GetUserNotificationsQuery",
        "Pos.Application.Notifications.Commands.MarkNotificationAsReadCommand",
        "Pos.Application.TenantSettings.Queries.GetTenantSettings.GetTenantSettingsQuery"
    };

    /// <summary>Únicos endpoints anónimos permitidos: autenticación pública y sondas de salud.</summary>
    private static readonly HashSet<string> AnonymousEndpointAllowlist = new(StringComparer.Ordinal)
    {
        "AuthController.Login",
        "AuthController.Refresh",
        "AuthController.Logout",
        "AuthController.Ping",
        "HealthCheckExtensions.MapCustomHealthChecks"
    };

    [Fact]
    public void PublicUseCases_MustBeContainedIn_ClosedAllowlist()
    {
        var offenders = FindExemptions(ApplicationAssembly.GetTypes(), typeof(PublicUseCaseAttribute))
            .Where(type => !PublicUseCaseAllowlist.Contains(type.FullName ?? type.Name))
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Solo los casos de uso de la lista blanca pueden declarar [PublicUseCase]. " +
            "Agregar uno nuevo exige justificarlo y ampliar la lista de forma explícita:\n" +
            string.Join("\n", offenders));
    }

    [Fact]
    public void AuthenticatedOnlyUseCases_MustBeContainedIn_ClosedAllowlist()
    {
        var offenders = FindExemptions(ApplicationAssembly.GetTypes(), typeof(AuthenticatedOnlyAttribute))
            .Where(type => !AuthenticatedOnlyAllowlist.Contains(type.FullName ?? type.Name))
            .Select(type => type.FullName ?? type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            offenders.Count == 0,
            "Solo los casos de uso de la lista blanca pueden declarar [AuthenticatedOnly]. " +
            "Todo lo demás debe declarar [HasPermission] o [PublicUseCase] explícito:\n" +
            string.Join("\n", offenders));
    }

    [Fact]
    public void ExemptionAllowlists_MustNotContainStaleEntries()
    {
        var publicUseCases = FindExemptions(ApplicationAssembly.GetTypes(), typeof(PublicUseCaseAttribute))
            .Select(type => type.FullName ?? type.Name)
            .ToHashSet(StringComparer.Ordinal);
        var authenticatedOnly = FindExemptions(ApplicationAssembly.GetTypes(), typeof(AuthenticatedOnlyAttribute))
            .Select(type => type.FullName ?? type.Name)
            .ToHashSet(StringComparer.Ordinal);

        var stale = PublicUseCaseAllowlist.Except(publicUseCases)
            .Concat(AuthenticatedOnlyAllowlist.Except(authenticatedOnly))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            stale.Count == 0,
            "La lista blanca de exenciones contiene entradas que ya no existen en el código:\n" +
            string.Join("\n", stale));
    }

    [Fact]
    public void AllowAnonymous_MustOnlyAppearIn_ClosedAllowlist()
    {
        var index = SourceTreeIndex.ForDirectory(SolutionDirectory.PosApi);
        index.EnsureNoSyntaxErrors();

        var failures = new List<string>();
        foreach (var file in index.Files)
        {
            foreach (var finding in AnonymousEndpointScanner.Scan(file.Root))
            {
                if (!AnonymousEndpointAllowlist.Contains(finding.Key))
                {
                    var relPath = Path.GetRelativePath(SolutionDirectory.Root, file.FilePath);
                    failures.Add($"- {relPath}:{finding.LineNumber} | {finding.Kind} | {finding.Key}");
                }
            }
        }

        Assert.True(
            failures.Count == 0,
            "Solo los endpoints de la lista blanca pueden ser anónimos ([AllowAnonymous] o .AllowAnonymous()):\n" +
            string.Join("\n", failures));
    }

    [Fact]
    public void AnonymousEndpointScanner_DetectsAttributeAndFluentUsages()
    {
        const string snippet = """
            namespace Sample;

            public class SampleController
            {
                [AllowAnonymous]
                public void Login() { }

                public void Map()
                {
                    endpoints.MapHealthChecks("/health").AllowAnonymous();
                }
            }
            """;

        var tree = CSharpSyntaxTree.ParseText(
            snippet,
            new CSharpParseOptions(LanguageVersion.Latest));
        var findings = AnonymousEndpointScanner.Scan(tree.GetCompilationUnitRoot());

        Assert.Contains(findings, finding => finding.Key == "SampleController.Login" && finding.Kind == "method-attribute");
        Assert.Contains(findings, finding => finding.Key == "SampleController.Map" && finding.Kind == "fluent");
    }

    [Fact]
    public void FallbackPolicy_MustRequireAuthenticatedUser_AndNotBeRemovable()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["JwtSettings:Secret"] = new string('s', 64),
                ["JwtSettings:Issuer"] = "nalunpos-tests",
                ["JwtSettings:Audience"] = "nalunpos-tests"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomAuthentication(configuration);

        using var provider = services.BuildServiceProvider();
        var authorizationOptions = provider.GetRequiredService<IOptions<AuthorizationOptions>>().Value;

        Assert.NotNull(authorizationOptions.FallbackPolicy);
        Assert.Contains(
            authorizationOptions.FallbackPolicy!.Requirements,
            requirement => requirement is DenyAnonymousAuthorizationRequirement);
    }

    [Fact]
    public void TenantPermissionCatalog_MustNotContain_AnyPlatformPermission()
    {
        var platformPermissions = CollectPermissionConstants()
            .Where(permission => permission.StartsWith("Permissions.Platform.", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(platformPermissions);

        var leaked = platformPermissions
            .Where(TenantPermissionCatalog.Contains)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToList();

        Assert.True(
            leaked.Count == 0,
            "El catálogo de permisos de tenant no puede contener permisos de plataforma:\n" +
            string.Join("\n", leaked));
    }

    [Fact]
    public void TenantPermissionCatalog_MustContain_EveryNonPlatformPermission()
    {
        var expected = CollectPermissionConstants()
            .Where(permission => !permission.StartsWith("Permissions.Platform.", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        Assert.NotEmpty(expected);

        var missing = expected.Except(TenantPermissionCatalog.All)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToList();
        var unexpected = TenantPermissionCatalog.All.Except(expected)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, "Permisos de tenant ausentes en el catálogo:\n" + string.Join("\n", missing));
        Assert.True(unexpected.Count == 0, "Permisos desconocidos en el catálogo de tenant:\n" + string.Join("\n", unexpected));
    }

    [Fact]
    public void TenantSystemRoles_MustNotContain_PlatformPermissions()
    {
        var failures = new List<string>();

        foreach (var roleDefinition in DefaultTenantRoleCatalog.All)
        {
            foreach (var permission in roleDefinition.Permissions)
            {
                if (!TenantPermissionCatalog.Contains(permission))
                {
                    failures.Add($"Rol de sistema '{roleDefinition.Name}' contiene el permiso no asignable a tenant '{permission}'.");
                }
            }
        }

        Assert.True(
            failures.Count == 0,
            "Ningún rol de sistema de tenant puede contener permisos fuera del catálogo cerrado de tenant:\n" +
            string.Join("\n", failures));
    }

    private static List<Type> FindExemptions(IEnumerable<Type> types, Type attributeType)
    {
        return types
            .Where(type => type.GetCustomAttributes(attributeType, inherit: true).Length > 0)
            .ToList();
    }

    private static List<string> CollectPermissionConstants()
    {
        var permissions = new List<string>();
        Collect(typeof(Permissions), permissions);
        return permissions;
    }

    private static void Collect(Type type, List<string> accumulator)
    {
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public))
        {
            Collect(nested, accumulator);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string))
            {
                accumulator.Add((string)field.GetRawConstantValue()!);
            }
        }
    }
}
