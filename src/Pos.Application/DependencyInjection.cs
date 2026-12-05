using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pos.Application.Common.Behaviors;
using Pos.Application.Common.Dispatching;
using Pos.Application.Common.Interfaces;

namespace Pos.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        var assembly = typeof(DependencyInjection).Assembly;

        // Proveedor de tiempo estándar del sistema (.NET 8/10)
        services.TryAddSingleton(TimeProvider.System);

        // Dispatcher CQRS propio — reemplaza MediatR (ADR 0014: solo software libre/gratuito)
        services.AddScoped<IDispatcher, Dispatcher>();

        // Ámbito de sistema para workers y tareas en segundo plano
        services.AddScoped<ISystemExecutionScope, Pos.Application.Common.Authorization.SystemExecutionScope>();

        // Política de concesión de permisos (anti-escalada) para roles de tenant
        services.AddScoped<Pos.Application.Common.Authorization.IRolePermissionGrantPolicy, Pos.Application.Common.Authorization.RolePermissionGrantPolicy>();

        // Registrar todos los ICommandHandler<,>, IQueryHandler<,> e IDomainEventHandler<> del assembly via reflexión
        RegisterOpenGenericHandlers(services, assembly, typeof(ICommandHandler<,>));
        RegisterOpenGenericHandlers(services, assembly, typeof(IQueryHandler<,>));
        RegisterOpenGenericHandlers(services, assembly, typeof(IDomainEventHandler<>));
        RegisterOpenGenericHandlers(services, assembly, typeof(IIntegrationEventHandler<>));

        // Aplicar pipeline de Behaviors (ValidationBehavior + LoggingBehavior + AuthorizationBehavior) sobre todos los ICommandHandler<,>
        ApplyCommandHandlerDecorators(services);
        
        // Aplicar pipeline de Behaviors sobre IQueryHandler<,>
        ApplyQueryHandlerDecorators(services);

        // FluentValidation — MIT, permitido por ADR 0014
        services.AddValidatorsFromAssembly(assembly);
        Pos.Application.Common.Validation.FluentValidationCultureConfiguration.ConfigureDefaultCulture();

        return services;
    }

    private static void RegisterOpenGenericHandlers(
        IServiceCollection services,
        Assembly assembly,
        Type openGenericInterface)
    {
        var handlerTypes = assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false })
            .SelectMany(t => t.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == openGenericInterface)
                .Select(i => new { ServiceType = i, ImplementationType = t }));

        foreach (var handler in handlerTypes)
        {
            services.AddScoped(handler.ServiceType, handler.ImplementationType);
        }
    }

    private static void ApplyCommandHandlerDecorators(IServiceCollection services)
    {
        var handlerDescriptors = services
            .Where(s => s.ServiceType.IsGenericType &&
                        s.ServiceType.GetGenericTypeDefinition() == typeof(ICommandHandler<,>))
            .ToList();

        foreach (var descriptor in handlerDescriptors)
        {
            var serviceType = descriptor.ServiceType;
            var commandType = serviceType.GetGenericArguments()[0];
            var responseType = serviceType.GetGenericArguments()[1];

            var validationBehaviorType = typeof(ValidationBehavior<,>).MakeGenericType(commandType, responseType);
            var tenantRequirementBehaviorType = typeof(TenantRequirementBehavior<,>).MakeGenericType(commandType, responseType);
            var authorizationBehaviorType = typeof(AuthorizationBehavior<,>).MakeGenericType(commandType, responseType);
            var loggingBehaviorType = typeof(LoggingBehavior<,>).MakeGenericType(commandType, responseType);

            services.Remove(descriptor);

            services.AddScoped(serviceType, provider =>
            {
                object innerHandler = descriptor.ImplementationType != null
                    ? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType)
                    : descriptor.ImplementationFactory!(provider);

                // Pipeline execution order: Logging -> Authorization -> TenantRequirement -> Validation -> InnerHandler
                object validatedHandler = ActivatorUtilities.CreateInstance(provider, validationBehaviorType, innerHandler);
                object tenantCheckedHandler = ActivatorUtilities.CreateInstance(provider, tenantRequirementBehaviorType, validatedHandler);
                object authorizedHandler = ActivatorUtilities.CreateInstance(provider, authorizationBehaviorType, tenantCheckedHandler);
                object loggedHandler = ActivatorUtilities.CreateInstance(provider, loggingBehaviorType, authorizedHandler);

                return loggedHandler;
            });
        }
    }

    private static void ApplyQueryHandlerDecorators(IServiceCollection services)
    {
        var handlerDescriptors = services
            .Where(s => s.ServiceType.IsGenericType &&
                        s.ServiceType.GetGenericTypeDefinition() == typeof(IQueryHandler<,>))
            .ToList();

        foreach (var descriptor in handlerDescriptors)
        {
            var serviceType = descriptor.ServiceType;
            var queryType = serviceType.GetGenericArguments()[0];
            var responseType = serviceType.GetGenericArguments()[1];

            var validationBehaviorType = typeof(ValidationQueryBehavior<,>).MakeGenericType(queryType, responseType);
            var authorizationBehaviorType = typeof(AuthorizationQueryBehavior<,>).MakeGenericType(queryType, responseType);

            services.Remove(descriptor);

            services.AddScoped(serviceType, provider =>
            {
                object innerHandler = descriptor.ImplementationType != null
                    ? ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType)
                    : descriptor.ImplementationFactory!(provider);

                object validatedHandler = ActivatorUtilities.CreateInstance(provider, validationBehaviorType, innerHandler);
                object authorizedHandler = ActivatorUtilities.CreateInstance(provider, authorizationBehaviorType, validatedHandler);

                return authorizedHandler;
            });
        }
    }
}
