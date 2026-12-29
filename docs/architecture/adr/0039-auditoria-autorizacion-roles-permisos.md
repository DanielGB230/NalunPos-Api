# ADR 0039: Auditoría de autorización de roles y permisos (matriz reproducible y cierre de escalada)

- **Estado:** Aceptado
- **Fecha:** 2026-12-05
- **Contexto:** F1.J.0.b — auditoría de autorización sobre la base `a33bd03`, con cierre de hallazgos en rojo primero.
- **Relaciona:** ADR 0008 (aislamiento multi-tenant), ADR 0015 (revocación de roles y caché), ADR 0017 (requerimiento centralizado de tenant), ADR 0023 (contrato canónico de roles), ADR 0025 (separación de permisos de plataforma), ADR 0027 (ciclo de vida del tenant), ADR 0028 (control de acceso por estado de tenant), ADR 0029 (vigencia del access token), ADR 0034 (revocación de sesiones).
- **Naturaleza:** decisión documental + implementación de código y pruebas. No cambia el contrato OpenAPI.

## Decisión

Toda la superficie HTTP se audita contra una **matriz reproducible** endpoint × protección × permiso × ámbito, generada desde el código real (nunca mantenida a mano). Los hallazgos de escalada de privilegios, aislamiento y revocación se corrigen en el mismo bloque, y se añaden guardas de arquitectura que impiden su reaparición. La matriz completa se publica en el §5 de esta ADR y una prueba falla si el código y la matriz publicada divergen.

### 1. Método reproducible

La matriz se obtiene de dos fuentes y se cruza por nombre de caso de uso:

1. **Controladores y rutas:** análisis sintáctico con Roslyn sobre `src/Pos.Api` (`AuthorizationMatrixGenerator`). Se extraen el verbo HTTP, la plantilla de ruta y los atributos `[AllowAnonymous]`/`.AllowAnonymous()`. Desde F1.J.0.b.3, cada acción declara sus casos de uso con `[UseCase<T>]`; la matriz lee ese metadato y `ControllerUseCaseScanner` comprueba que coincida exactamente con los comandos/consultas construidos y despachados por el cuerpo.
2. **Protección, permiso y ámbito:** reflexión sobre los tipos de comando/consulta de `Pos.Application` (`[HasPermission]`, `[AuthenticatedOnly]`, `[PublicUseCase]`, `[RequiresTenant]`, `[AllowsNoTenant]`). Las respuestas 401/403 de los flujos públicos se declaran en `PublicUseCaseAttribute`, sin listas de nombres en el transformador OpenAPI.

La regeneración se ejecuta con `scripts/generate-authorization-matrix.ps1`, que corre la prueba `AuthorizationMatrixTests.Matrix_RegenerationScript_CanWriteOutput` y escribe el documento entre los marcadores `BEGIN/END AUTHORIZATION MATRIX`. La prueba `AuthorizationMatrixTests.Matrix_MustMatch_Adr0039Snapshot` falla si la matriz publicada no coincide con el código; `Matrix_MustNotContain_UseCasesWithoutProtection` falla si aparece un endpoint sin protección. Por tanto, la matriz no puede quedar desactualizada en silencio.

### 2. Hallazgos y correcciones

| ID | Hallazgo | Evidencia (antes) | Corrección | Prueba |
|---|---|---|---|---|
| H1 | `CreateRole` aceptaba cualquier cadena de permiso: permisos de plataforma (`Permissions.Platform.*`) y permisos que el actor no posee. | `src/Pos.Application/Roles/Commands/CreateRoleCommand.cs` no validaba la lista. | Catálogo cerrado `TenantPermissionCatalog` (todos los permisos no-`Platform`, por reflexión) + `IRolePermissionGrantPolicy` fail-closed. Fuera de catálogo → `Role.PermissionNotAllowed` (400); permiso no poseído → `Role.PermissionEscalation` (403). | `RolePermissionGrantPolicyTests`, `CreateRoleCommandHandlerTests`, HTTP `CreateRole_WithPlatformPermission_ReturnsBadRequestAndDoesNotPersist`, `CreateRole_WithPermissionActorDoesNotOwn_ReturnsForbidden` |
| H2 | Los roles de sistema (`SuperAdmin` y los cuatro roles canónicos del tenant) eran editables y podían degradarse. | `Role.UpdatePermissions/SyncPermissions/AddPermission/RemovePermission` no distinguían rol de sistema. | `Role.IsSystemRole` + `EnsureNotSystemRole`; nueva vía `SyncSystemPermissions` exclusiva de seeders. `DefaultRoleSeeder` y `SuperAdminSeeder` migrados. | `RoleTests`, `DefaultRoleSeederParityTests` |
| H3 | `CreateUser` aceptaba `TenantId` del cuerpo y cualquier `RoleId` (incluido SuperAdmin o de otro tenant). | `CreateUserCommand` usaba el `TenantId` del payload. | El contrato `CreateUserRequest`/`CreateUserCommand` ya no expone `TenantId`: el tenant proviene exclusivamente del contexto (`RequireTenantId`). Un cuerpo con `tenantId` es rechazado por el JSON estricto (`UnmappedMemberHandling.Disallow`) con 400 ProblemDetails antes de llegar al handler; rol debe existir en el tenant y no ser SuperAdmin (`Role.NotFound`, 404); se aplica la política de concesión sobre los permisos del rol. | `CreateUserCommandHandlerTests`, HTTP `CreateUser_WithSuperAdminRole_ReturnsNotFound`, `CreateUser_WithRoleFromAnotherTenant_ReturnsNotFound`, `CreateUser_WithTenantIdInBody_ReturnsBadRequestProblemDetailsAndDoesNotPersist` |
| H4 | `UpdateUserRole` permitía asignar un rol con permisos no poseídos y degradar al último `TenantAdmin` activo. | `UpdateUserRoleCommand` solo cambiaba el rol. | Política de concesión + `IUserRepository.CountActiveByRoleAsync`; degradar al último `TenantAdmin` → `User.LastTenantAdmin` (409). | `UpdateUserRoleCommandHandlerTests`, HTTP `UpdateUserRole_ToRoleWithUnheldPermission_ReturnsForbidden`, `UpdateUserRole_OfLastActiveTenantAdmin_ReturnsConflict` |
| H5 | `DeactivateUser` permitía desactivar al último `TenantAdmin` activo. | `DeactivateUserCommand` desactivaba sin comprobar administradores. | Conteo de `TenantAdmin` activos; el último → `User.LastTenantAdmin` (409). | `DeactivateUserCommandHandlerTests`, HTTP `DeactivateUser_OfLastActiveTenantAdmin_ReturnsConflict` |
| H6 | `GetCurrentUser` era `[PublicUseCase]`: el access token de un usuario desactivado seguía devolviendo `200` en `/auth/me` hasta su expiración natural. | `GetCurrentUserQuery` marcada como pública. | Pasa a `[AuthenticatedOnly]`; el behavior verifica en cada petición que el usuario exista y esté activo. | HTTP `Me_AfterUserDeactivation_ReturnsUnauthorizedImmediately` |
| H7 | `MarkNotificationAsRead` permitía marcar como leída la notificación de otro usuario (IDOR). | `MarkNotificationAsReadCommand` no comprobaba el destinatario. | Verificación de propiedad con `ICurrentUserService`; ajena → `SystemNotification.Forbidden` (403). | `NotificationsCommandHandlerTests` |
| H8 | No existía guarda que impidiera comandos/consultas sin protección, `[AllowAnonymous]` fuera de lista blanca ni la retirada de la `FallbackPolicy`. | Solo existía la guarda de que el handler declarase *algún* atributo. | `AuthorizationGovernanceTests` + `AnonymousEndpointScanner` + `AuthorizationMatrixTests`: listas blancas cerradas, detección de entradas obsoletas, `FallbackPolicy` con `DenyAnonymousAuthorizationRequirement`, catálogo de tenant completo/sin plataforma y roles de sistema sin permisos de plataforma. | `AuthorizationGovernanceTests`, `AuthorizationMatrixTests` |

### 3. Exenciones justificadas (endpoints sin permiso)

La lista blanca es cerrada y una prueba falla si aparece una exención nueva o una entrada obsoleta.

| Exención | Motivo |
|---|---|
| `LoginCommand`, `RefreshTokenCommand`, `LogoutCommand` (`[PublicUseCase]`) | Autenticación previa a disponer de identidad; el propio flujo valida credenciales, refresh token o revoca la sesión. |
| `GetCurrentUserQuery`, `GetUserNotificationsQuery`, `MarkNotificationAsReadCommand` (`[AuthenticatedOnly]`) | Operan exclusivamente sobre la identidad del portador; no existe permiso de negocio que otorgar. |
| `AuthController.Login/Refresh/Logout/Ping` y `HealthCheckExtensions.MapCustomHealthChecks` (`[AllowAnonymous]`) | Login/refresh/logout deben ser anónimos por definición; `Ping` y las sondas de salud no exponen datos de negocio. |

No queda ningún endpoint de negocio sin protección: la matriz reporta **0 filas `MISSING`**.

### 4. Latencia de revocación

| Evento | Mecanismo | TTL | Efecto en una instancia | Prueba |
|---|---|---|---|---|
| Desactivación de usuario | `AuthorizationBehavior`/`AuthorizationQueryBehavior` cargan el `User` de BD en cada comando/consulta y validan `IsActive`. | Sin caché (lectura por petición). | Inmediato: `401`. | `Me_AfterUserDeactivation_ReturnsUnauthorizedImmediately` |
| Cambio de rol del usuario | El behavior usa el `RoleId` actual del `User` de BD; la clave de caché de permisos incluye el rol. | Sin caché para la clave del rol nuevo. | Inmediato en la siguiente petición. | `RoleChange_TakesEffectImmediatelyForPermissionChecks` |
| Edición de permisos del rol | `CurrentUserPermissions` (HybridCache) cachea por `(tenantId, roleId)`. | 60 s. | **No aplica hoy:** no existe endpoint de edición de permisos (`RolesController` solo expone `GET` y `POST`); `SyncPermissions` no se usa desde Application y solo los seeders sincronizan roles de sistema al arrancar. Si F1.J.1 añade edición, deberá invalidar `TenantCacheKeys.PermissionsForRole`. | No ejecutado (no hay ruta HTTP) |
| Suspensión de tenant | `TenantStatusEnforcementMiddleware` + `TenantStatusReader` (HybridCache) con invalidación local al suspender/activar. | 60 s. | Inmediato en la instancia que suspende. | `TenantSuspension_RejectsTenantTokenImmediately` |
| Expiración del access token | `JwtTokenGenerator` con `AccessTokenLifetimeMinutes`. | 60 min por defecto (rango 5–120). | `401` al expirar; la revocación lógica no depende del TTL porque se revalida por petición. | `ProtectedReadEndpoint_EnforcesTokenAndPermission` (token expirado → `401`) |

**Multi-instancia (F1.J.0.c):** la invalidación de `HybridCache` es local al proceso. Con varias instancias, otra instancia puede servir permisos o estado de tenant obsoletos hasta el TTL de 60 s. El cierre de raíz (invalidación distribuida vía Valkey) corresponde a **F1.J.0.c** y no se declara cerrado aquí.

### 5. Matriz completa (generada desde el código)

<!-- BEGIN AUTHORIZATION MATRIX -->

**Resumen:** 100 filas endpoint×caso de uso; 100 casos de uso distintos; 92 con `[HasPermission]`; 4 `[AuthenticatedOnly]`; 3 `[PublicUseCase]`; 1 `[AllowAnonymous]`; 0 sin protección.

| # | Endpoint | Controlador.Acción | Caso de uso | Protección | Permiso | Ámbito | Anónimo |
|---:|---|---|---|---|---|---|---|
| 1 | GET /api/v{version}/ai-governance/pending | AiGovernanceController.GetPendingActions | GetPendingAgentActionsQuery | HasPermission | Permissions.AiGovernance.View | Tenant | no |
| 2 | POST /api/v{version}/ai-governance/propose | AiGovernanceController.ProposeAction | ProposeAgentActionCommand | HasPermission | Permissions.AiGovernance.ProposeAction | Tenant | no |
| 3 | PATCH /api/v{version}/ai-governance/{id:guid}/review | AiGovernanceController.ReviewAction | ReviewAgentActionCommand | HasPermission | Permissions.AiGovernance.ReviewAction | Tenant | no |
| 4 | POST /api/v{version}/auth/login | AuthController.Login | LoginCommand | PublicUseCase | — | Sin tenant requerido | sí |
| 5 | POST /api/v{version}/auth/logout | AuthController.Logout | LogoutCommand | PublicUseCase | — | Sin tenant requerido | sí |
| 6 | GET /api/v{version}/auth/me | AuthController.Me | GetCurrentUserQuery | AuthenticatedOnly | — | Sin tenant requerido | no |
| 7 | GET /api/v{version}/auth/ping | AuthController.Ping | — | AllowAnonymous | — | — | sí |
| 8 | POST /api/v{version}/auth/refresh | AuthController.Refresh | RefreshTokenCommand | PublicUseCase | — | Sin tenant requerido | sí |
| 9 | PATCH /api/v{version}/branches/{id:guid}/status | BranchesController.ChangeBranchStatus | ActivateBranchCommand | HasPermission | Permissions.Branches.Update | Tenant | no |
| 10 | PATCH /api/v{version}/branches/{id:guid}/status | BranchesController.ChangeBranchStatus | DeactivateBranchCommand | HasPermission | Permissions.Branches.Update | Tenant | no |
| 11 | POST /api/v{version}/branches | BranchesController.CreateBranch | CreateBranchCommand | HasPermission | Permissions.Branches.Create | Tenant | no |
| 12 | GET /api/v{version}/branches/{id:guid} | BranchesController.GetBranchById | GetBranchByIdQuery | HasPermission | Permissions.Branches.View | Tenant | no |
| 13 | GET /api/v{version}/branches | BranchesController.GetBranches | GetBranchesQuery | HasPermission | Permissions.Branches.View | Tenant | no |
| 14 | PATCH /api/v{version}/branches/{id:guid} | BranchesController.UpdateBranch | UpdateBranchCommand | HasPermission | Permissions.Branches.Update | Tenant | no |
| 15 | POST /api/v{version}/cash-registers/sessions/{sessionId:guid}/close | CashRegistersController.CloseSession | CloseCashRegisterSessionCommand | HasPermission | Permissions.CashRegisters.CloseSession | Tenant | no |
| 16 | POST /api/v{version}/cash-registers | CashRegistersController.CreateCashRegister | CreateCashRegisterCommand | HasPermission | Permissions.CashRegisters.Create | Tenant | no |
| 17 | GET /api/v{version}/cash-registers/{registerId:guid}/active-session | CashRegistersController.GetActiveSession | GetActiveSessionQuery | HasPermission | Permissions.CashRegisters.View | Tenant | no |
| 18 | GET /api/v{version}/cash-registers | CashRegistersController.GetCashRegisters | GetCashRegistersQuery | HasPermission | Permissions.CashRegisters.View | Tenant | no |
| 19 | POST /api/v{version}/cash-registers/{registerId:guid}/sessions/open | CashRegistersController.OpenSession | OpenCashRegisterSessionCommand | HasPermission | Permissions.CashRegisters.OpenSession | Tenant | no |
| 20 | PATCH /api/v{version}/categories/{id:guid}/status | CategoriesController.ChangeCategoryStatus | ActivateCategoryCommand | HasPermission | Permissions.Categories.Update | Tenant | no |
| 21 | PATCH /api/v{version}/categories/{id:guid}/status | CategoriesController.ChangeCategoryStatus | DeactivateCategoryCommand | HasPermission | Permissions.Categories.Update | Tenant | no |
| 22 | POST /api/v{version}/categories | CategoriesController.CreateCategory | CreateCategoryCommand | HasPermission | Permissions.Categories.Create | Tenant | no |
| 23 | GET /api/v{version}/categories | CategoriesController.GetCategories | GetCategoriesQuery | HasPermission | Permissions.Categories.View | Tenant | no |
| 24 | GET /api/v{version}/categories/summary | CategoriesController.GetCategoriesSummary | GetCategoriesSummaryQuery | HasPermission | Permissions.Categories.View | Tenant | no |
| 25 | GET /api/v{version}/categories/{id:guid} | CategoriesController.GetCategoryById | GetCategoryByIdQuery | HasPermission | Permissions.Categories.View | Tenant | no |
| 26 | PATCH /api/v{version}/categories/{id:guid} | CategoriesController.UpdateCategory | UpdateCategoryCommand | HasPermission | Permissions.Categories.Update | Tenant | no |
| 27 | PATCH /api/v{version}/customers/{id:guid}/status | CustomersController.ChangeCustomerStatus | ActivateCustomerCommand | HasPermission | Permissions.Customers.Update | Tenant | no |
| 28 | PATCH /api/v{version}/customers/{id:guid}/status | CustomersController.ChangeCustomerStatus | DeactivateCustomerCommand | HasPermission | Permissions.Customers.Update | Tenant | no |
| 29 | POST /api/v{version}/customers | CustomersController.CreateCustomer | CreateCustomerCommand | HasPermission | Permissions.Customers.Create | Tenant | no |
| 30 | GET /api/v{version}/customers/{id:guid} | CustomersController.GetCustomerById | GetCustomerByIdQuery | HasPermission | Permissions.Customers.View | Tenant | no |
| 31 | GET /api/v{version}/customers | CustomersController.GetCustomers | GetCustomersQuery | HasPermission | Permissions.Customers.View | Tenant | no |
| 32 | PATCH /api/v{version}/customers/{id:guid} | CustomersController.UpdateCustomer | UpdateCustomerCommand | HasPermission | Permissions.Customers.Update | Tenant | no |
| 33 | GET /api/v{version}/demand-forecast/{productId:guid} | DemandForecastController.GetDemandForecast | GetDemandForecastQuery | HasPermission | Permissions.AiGovernance.View | Tenant | no |
| 34 | GET /api/v{version}/inventory/products/{productId:guid}/movements | InventoryController.GetInventoryHistory | GetInventoryHistoryQuery | HasPermission | Permissions.Inventory.View | Tenant | no |
| 35 | GET /api/v{version}/inventory/movements | InventoryController.GetMovements | GetInventoryMovementsQuery | HasPermission | Permissions.Inventory.View | Tenant | no |
| 36 | GET /api/v{version}/inventory/products/{productId:guid}/stock | InventoryController.GetProductStock | GetProductStockQuery | HasPermission | Permissions.Inventory.View | Tenant | no |
| 37 | GET /api/v{version}/inventory/stock | InventoryController.GetStock | GetInventoryStockQuery | HasPermission | Permissions.Inventory.View | Tenant | no |
| 38 | POST /api/v{version}/inventory/movements | InventoryController.RecordMovement | RecordInventoryMovementCommand | HasPermission | Permissions.Inventory.AdjustStock | Tenant | no |
| 39 | PATCH /api/v{version}/inventory/stock/{stockLevelId:guid}/min-threshold | InventoryController.UpdateMinThreshold | UpdateStockMinThresholdCommand | HasPermission | Permissions.Inventory.AdjustStock | Tenant | no |
| 40 | GET /api/v{version}/invoices/{id:guid} | InvoicesController.GetInvoiceById | GetInvoiceByIdQuery | HasPermission | Permissions.Invoices.View | Tenant | no |
| 41 | POST /api/v{version}/invoices | InvoicesController.IssueInvoice | IssueInvoiceCommand | HasPermission | Permissions.Invoices.Issue | Tenant | no |
| 42 | POST /api/v{version}/invoices/{id:guid}/reconcile | InvoicesController.Reconcile | ReconcileInvoiceCommand | HasPermission | Permissions.Invoices.Issue | Tenant | no |
| 43 | POST /api/v{version}/notifications | NotificationsController.CreateNotification | CreateSystemNotificationCommand | HasPermission | Permissions.Notifications.Create | Tenant | no |
| 44 | GET /api/v{version}/notifications/user/{userId:guid} | NotificationsController.GetUserNotifications | GetUserNotificationsQuery | AuthenticatedOnly | — | — | no |
| 45 | POST /api/v{version}/notifications/{id:guid}/read | NotificationsController.MarkAsRead | MarkNotificationAsReadCommand | AuthenticatedOnly | — | Tenant | no |
| 46 | GET /api/v{version}/platform/outbox/dead-letter | OutboxDeadLetterController.GetDeadLetterMessages | GetDeadLetterMessagesQuery | HasPermission | Permissions.Platform.DeadLetter.View | Sin tenant requerido | no |
| 47 | POST /api/v{version}/platform/outbox/dead-letter/reprocess | OutboxDeadLetterController.ReprocessDeadLetterMessages | ReprocessDeadLetterMessagesCommand | HasPermission | Permissions.Platform.DeadLetter.Reprocess | Sin tenant requerido | no |
| 48 | GET /api/v{version}/payments/sale/{saleId:guid} | PaymentsController.GetPaymentsBySaleId | GetPaymentsBySaleIdQuery | HasPermission | Permissions.Payments.View | Tenant | no |
| 49 | POST /api/v{version}/payments | PaymentsController.ProcessPayment | ProcessPaymentCommand | HasPermission | Permissions.Payments.Process | Tenant | no |
| 50 | GET /api/v{version}/pos-devices/{id:guid} | PosDevicesController.GetPosDeviceById | GetPosDeviceByIdQuery | HasPermission | Permissions.PosDevices.View | Tenant | no |
| 51 | GET /api/v{version}/pos-devices/branch/{branchId:guid} | PosDevicesController.GetPosDevicesByBranch | GetPosDevicesByBranchQuery | HasPermission | Permissions.PosDevices.View | Tenant | no |
| 52 | POST /api/v{version}/pos-devices/{id:guid}/ping | PosDevicesController.PingPosDevice | PingPosDeviceCommand | HasPermission | Permissions.PosDevices.Ping | Tenant | no |
| 53 | POST /api/v{version}/pos-devices | PosDevicesController.RegisterPosDevice | RegisterPosDeviceCommand | HasPermission | Permissions.PosDevices.Register | Tenant | no |
| 54 | PATCH /api/v{version}/products/{id:guid}/status | ProductsController.ChangeProductStatus | ActivateProductCommand | HasPermission | Permissions.Products.Update | Tenant | no |
| 55 | PATCH /api/v{version}/products/{id:guid}/status | ProductsController.ChangeProductStatus | DeactivateProductCommand | HasPermission | Permissions.Products.Update | Tenant | no |
| 56 | POST /api/v{version}/products | ProductsController.CreateProduct | CreateProductCommand | HasPermission | Permissions.Products.Create | Tenant | no |
| 57 | GET /api/v{version}/products/{id:guid} | ProductsController.GetProductById | GetProductByIdQuery | HasPermission | Permissions.Products.View | Tenant | no |
| 58 | GET /api/v{version}/products | ProductsController.GetProducts | GetProductsQuery | HasPermission | Permissions.Products.View | Tenant | no |
| 59 | GET /api/v{version}/products/summary | ProductsController.GetProductsSummary | GetProductsSummaryQuery | HasPermission | Permissions.Products.View | Tenant | no |
| 60 | PATCH /api/v{version}/products/{id:guid} | ProductsController.UpdateProduct | UpdateProductCommand | HasPermission | Permissions.Products.Update | Tenant | no |
| 61 | PATCH /api/v{version}/products/{id:guid}/price | ProductsController.UpdateProductPrice | UpdateProductPriceCommand | HasPermission | Permissions.Products.Update | Tenant | no |
| 62 | POST /api/v{version}/purchase-orders | PurchaseOrdersController.CreatePurchaseOrder | CreatePurchaseOrderCommand | HasPermission | Permissions.PurchaseOrders.Create | Tenant | no |
| 63 | GET /api/v{version}/purchase-orders | PurchaseOrdersController.GetPurchaseOrders | GetPurchaseOrdersQuery | HasPermission | Permissions.PurchaseOrders.View | Tenant | no |
| 64 | GET /api/v{version}/purchase-orders/summary | PurchaseOrdersController.GetPurchaseOrdersSummary | GetPurchaseOrdersSummaryQuery | HasPermission | Permissions.PurchaseOrders.View | Tenant | no |
| 65 | PATCH /api/v{version}/purchase-orders/{id:guid}/receive | PurchaseOrdersController.ReceivePurchaseOrder | ReceivePurchaseOrderCommand | HasPermission | Permissions.PurchaseOrders.Receive | Tenant | no |
| 66 | PATCH /api/v{version}/purchase-orders/{id:guid}/send | PurchaseOrdersController.SendPurchaseOrder | SendPurchaseOrderCommand | HasPermission | Permissions.PurchaseOrders.Send | Tenant | no |
| 67 | POST /api/v{version}/roles | RolesController.CreateRole | CreateRoleCommand | HasPermission | Permissions.Roles.Create | Tenant | no |
| 68 | GET /api/v{version}/roles | RolesController.GetRoles | GetRolesQuery | HasPermission | Permissions.Roles.View | Tenant | no |
| 69 | POST /api/v{version}/sales | SalesController.CreateSale | CreateSaleCommand | HasPermission | Permissions.Sales.Create | Tenant | no |
| 70 | GET /api/v{version}/sales/{id:guid} | SalesController.GetSaleById | GetSaleByIdQuery | HasPermission | Permissions.Sales.View | Tenant | no |
| 71 | GET /api/v{version}/sales | SalesController.GetSales | GetSalesQuery | HasPermission | Permissions.Sales.View | Tenant | no |
| 72 | POST /api/v{version}/stock-adjustments | StockAdjustmentsController.CreateAdjustment | CreateStockAdjustmentCommand | HasPermission | Permissions.StockAdjustments.Create | Tenant | no |
| 73 | POST /api/v{version}/stock-transfers | StockTransfersController.CreateTransfer | CreateStockTransferCommand | HasPermission | Permissions.StockTransfers.Create | Tenant | no |
| 74 | GET /api/v{version}/stock-transfers | StockTransfersController.GetStockTransfers | GetStockTransfersQuery | HasPermission | Permissions.StockTransfers.View | Tenant | no |
| 75 | PATCH /api/v{version}/suppliers/{id:guid}/status | SuppliersController.ChangeSupplierStatus | ActivateSupplierCommand | HasPermission | Permissions.Suppliers.Update | Tenant | no |
| 76 | PATCH /api/v{version}/suppliers/{id:guid}/status | SuppliersController.ChangeSupplierStatus | DeactivateSupplierCommand | HasPermission | Permissions.Suppliers.Update | Tenant | no |
| 77 | POST /api/v{version}/suppliers | SuppliersController.CreateSupplier | CreateSupplierCommand | HasPermission | Permissions.Suppliers.Create | Tenant | no |
| 78 | GET /api/v{version}/suppliers/{id:guid} | SuppliersController.GetSupplierById | GetSupplierByIdQuery | HasPermission | Permissions.Suppliers.View | Tenant | no |
| 79 | GET /api/v{version}/suppliers | SuppliersController.GetSuppliers | GetSuppliersQuery | HasPermission | Permissions.Suppliers.View | Tenant | no |
| 80 | GET /api/v{version}/suppliers/summary | SuppliersController.GetSuppliersSummary | GetSuppliersSummaryQuery | HasPermission | Permissions.Suppliers.View | Tenant | no |
| 81 | PATCH /api/v{version}/suppliers/{id:guid} | SuppliersController.UpdateSupplier | UpdateSupplierCommand | HasPermission | Permissions.Suppliers.Update | Tenant | no |
| 82 | GET /api/v{version}/tenant-settings | TenantSettingsController.GetTenantSettings | GetTenantSettingsQuery | AuthenticatedOnly | — | Tenant | no |
| 83 | PATCH /api/v{version}/platform/tenants/{id:guid}/status | TenantsController.ChangeTenantStatus | ActivateTenantCommand | HasPermission | Permissions.Platform.Tenants.Update | Sin tenant requerido | no |
| 84 | PATCH /api/v{version}/platform/tenants/{id:guid}/status | TenantsController.ChangeTenantStatus | SuspendTenantCommand | HasPermission | Permissions.Platform.Tenants.Update | Sin tenant requerido | no |
| 85 | POST /api/v{version}/platform/tenants | TenantsController.CreateTenant | CreateTenantCommand | HasPermission | Permissions.Platform.Tenants.Create | Sin tenant requerido | no |
| 86 | GET /api/v{version}/platform/tenants/{id:guid} | TenantsController.GetTenantById | GetTenantByIdQuery | HasPermission | Permissions.Platform.Tenants.View | Plataforma | no |
| 87 | GET /api/v{version}/platform/tenants | TenantsController.GetTenants | GetTenantsQuery | HasPermission | Permissions.Platform.Tenants.View | Plataforma | no |
| 88 | GET /api/v{version}/platform/tenants/summary | TenantsController.GetTenantsSummary | GetTenantsSummaryQuery | HasPermission | Permissions.Platform.Tenants.View | Plataforma | no |
| 89 | PATCH /api/v{version}/platform/tenants/{id:guid} | TenantsController.UpdateTenant | UpdateTenantCommand | HasPermission | Permissions.Platform.Tenants.Update | Sin tenant requerido | no |
| 90 | PATCH /api/v{version}/users/{id:guid}/status | UsersController.ChangeUserStatus | ActivateUserCommand | HasPermission | Permissions.Users.Update | Tenant | no |
| 91 | PATCH /api/v{version}/users/{id:guid}/status | UsersController.ChangeUserStatus | DeactivateUserCommand | HasPermission | Permissions.Users.Update | Tenant | no |
| 92 | POST /api/v{version}/users | UsersController.CreateUser | CreateUserCommand | HasPermission | Permissions.Users.Create | Tenant | no |
| 93 | GET /api/v{version}/users/{id:guid} | UsersController.GetUserById | GetUserByIdQuery | HasPermission | Permissions.Users.View | Tenant | no |
| 94 | GET /api/v{version}/users | UsersController.GetUsers | GetUsersQuery | HasPermission | Permissions.Users.View | Tenant | no |
| 95 | PATCH /api/v{version}/users/{id:guid} | UsersController.UpdateUser | UpdateUserCommand | HasPermission | Permissions.Users.Update | Tenant | no |
| 96 | PATCH /api/v{version}/users/{id:guid}/role | UsersController.UpdateUserRole | UpdateUserRoleCommand | HasPermission | Permissions.Users.Update | Tenant | no |
| 97 | POST /api/v{version}/warehouses | WarehousesController.CreateWarehouse | CreateWarehouseCommand | HasPermission | Permissions.Warehouses.Create | Tenant | no |
| 98 | GET /api/v{version}/warehouses/{warehouseId:guid}/stock | WarehousesController.GetStockByWarehouse | GetStockLevelsByWarehouseQuery | HasPermission | Permissions.Inventory.View | Tenant | no |
| 99 | GET /api/v{version}/warehouses/{warehouseId:guid}/movements | WarehousesController.GetWarehouseMovements | GetWarehouseMovementsQuery | HasPermission | Permissions.Inventory.View | Tenant | no |
| 100 | GET /api/v{version}/warehouses | WarehousesController.GetWarehouses | GetWarehousesQuery | HasPermission | Permissions.Warehouses.View | Tenant | no |

<!-- END AUTHORIZATION MATRIX -->

### 5.1 Permisos condicionales de caso de uso

La matriz anterior refleja la protección primaria declarada por atributo en cada comando o consulta. Además de esa protección, `CreateProductCommand` (`POST /api/v{version}/products`, protegido por `Permissions.Products.Create`) exige en tiempo de ejecución `Permissions.Inventory.AdjustStock` cuando el cuerpo incluye `initialStock`: el handler devuelve `403` con `code = Product.InitialStockForbidden` y no persiste producto, stock, movimiento ni contador SKU. Sin `initialStock` solo se requiere `Permissions.Products.Create`. Ver ADR 0045.

### 6. Consecuencias

- La autorización de endpoints queda verificada de forma reproducible y con guardas que fallan ante cualquier endpoint sin protección o exención no justificada.
- La escalada de privilegios por creación/edición de roles y por alta/cambio de rol de usuarios queda cerrada en Application y cubierta a nivel HTTP.
- La revocación de access tokens de usuarios desactivados es inmediata en una instancia; la revocación de permisos por edición de rol no tiene hoy superficie HTTP.
- La consistencia multi-instancia de cachés de permisos y estado de tenant queda explícitamente diferida a F1.J.0.c.
