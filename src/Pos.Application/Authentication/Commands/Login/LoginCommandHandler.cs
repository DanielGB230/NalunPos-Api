using Pos.Application.Authentication;
using Pos.Application.Common.Authentication;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Options;
using Pos.Domain.Common;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Application.Authentication.Commands.Login;

/// <summary>
/// Handler del comando de inicio de sesión.
/// Retorna Result<LoginResponse> en lugar de lanzar excepciones por credenciales inválidas.
/// Emite y persiste el refresh token inicial (hash SHA-256) en una nueva familia.
/// </summary>
public class LoginCommandHandler : ICommandHandler<LoginCommand, Result<LoginResponse>>
{
    private readonly IAuthUserLookup _authUserLookup;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IDummyPasswordHash _dummyPasswordHash;
    private readonly ILoginLockoutStore _loginLockoutStore;
    private readonly ITokenGenerator _tokenGenerator;
    private readonly ITenantStatusReader _tenantStatusReader;
    private readonly IRefreshTokenStore _refreshTokenStore;
    private readonly IRefreshTokenGenerator _refreshTokenGenerator;
    private readonly TimeProvider _timeProvider;
    private readonly RefreshTokenOptions _options;
    private readonly LoginLockoutPolicy _lockoutPolicy;

    public LoginCommandHandler(
        IAuthUserLookup authUserLookup,
        IPasswordHasher passwordHasher,
        IDummyPasswordHash dummyPasswordHash,
        ILoginLockoutStore loginLockoutStore,
        ITokenGenerator tokenGenerator,
        ITenantStatusReader tenantStatusReader,
        IRefreshTokenStore refreshTokenStore,
        IRefreshTokenGenerator refreshTokenGenerator,
        TimeProvider timeProvider,
        RefreshTokenOptions options,
        LoginLockoutOptions loginLockoutOptions)
    {
        _authUserLookup = authUserLookup ?? throw new ArgumentNullException(nameof(authUserLookup));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _dummyPasswordHash = dummyPasswordHash ?? throw new ArgumentNullException(nameof(dummyPasswordHash));
        _loginLockoutStore = loginLockoutStore ?? throw new ArgumentNullException(nameof(loginLockoutStore));
        _tokenGenerator = tokenGenerator ?? throw new ArgumentNullException(nameof(tokenGenerator));
        _tenantStatusReader = tenantStatusReader ?? throw new ArgumentNullException(nameof(tenantStatusReader));
        _refreshTokenStore = refreshTokenStore ?? throw new ArgumentNullException(nameof(refreshTokenStore));
        _refreshTokenGenerator = refreshTokenGenerator ?? throw new ArgumentNullException(nameof(refreshTokenGenerator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentNullException.ThrowIfNull(loginLockoutOptions);
        _lockoutPolicy = loginLockoutOptions.ToPolicy();
    }

    public async Task<Result<LoginResponse>> HandleAsync(LoginCommand command, CancellationToken cancellationToken = default)
    {
        var invalidCredentialsError = DomainError.Unauthorized(
            "Auth.InvalidCredentials",
            "Credenciales de acceso inválidas.");

        if (string.IsNullOrWhiteSpace(command.Email) || string.IsNullOrWhiteSpace(command.Password))
        {
            return invalidCredentialsError;
        }

        var authUser = await _authUserLookup.FindByEmailAsync(command.Email, cancellationToken);
        if (authUser is null || !authUser.User.IsActive)
        {
            // Anti-enumeración por tiempo: se paga siempre el coste de una verificación
            // Argon2id contra un hash ficticio precalculado, aunque el usuario no exista
            // o esté inactivo. El mensaje y el código siguen siendo genéricos.
            _ = _passwordHasher.Verify(command.Password, _dummyPasswordHash.Value);
            return invalidCredentialsError;
        }

        var user = authUser.User;
        var roleName = authUser.Role;
        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;

        if (user.IsLockedOutAt(nowUtc))
        {
            // El bloqueo no revela la existencia de la cuenta: misma verificación
            // de coste equivalente y mismo error genérico que un fallo real.
            _ = _passwordHasher.Verify(command.Password, _dummyPasswordHash.Value);
            return invalidCredentialsError;
        }

        bool isPasswordValid = _passwordHasher.Verify(command.Password, user.PasswordHash);
        if (!isPasswordValid)
        {
            await _loginLockoutStore.RegisterFailedAttemptAsync(
                user.Id,
                user.TenantId,
                _lockoutPolicy,
                cancellationToken);
            return invalidCredentialsError;
        }

        // El login exitoso reinicia de forma atómica el contador y el bloqueo.
        await _loginLockoutStore.ResetAsync(user.Id, cancellationToken);

        // ── Audiencia del cliente (después de validar credenciales) ──
        // SuperAdmin solo puede iniciar sesión en la audiencia Platform; los usuarios
        // de tenant solo en la audiencia Tenant. Se comprueba antes de emitir el
        // refresh token, de modo que un rechazo no crea ninguna sesión.
        if (!ClientAudiencePolicy.Allows(command.Audience, roleName, user.TenantId))
        {
            return Result.Fail<LoginResponse>(AuthAudienceErrors.Mismatch);
        }

        // ── Control de acceso por estado de tenant (después de validar credenciales) ──
        // Solo usuarios de tenant (TenantId != null) están sujetos a esta regla.
        // SuperAdmin (TenantId == null) no se ve afectado.
        if (user.TenantId.HasValue)
        {
            var tenantStatus = await _tenantStatusReader.GetStatusAsync(user.TenantId.Value, cancellationToken);
            var accessError = TenantAccessPolicy.ValidateAccess(tenantStatus);
            if (accessError is not null)
            {
                // No se emite token; se devuelve el error de denegación con su código estable.
                return Result.Fail<LoginResponse>(accessError);
            }
        }

        // ── Rehash transparente si el coste almacenado es inferior al vigente ──
        // Ocurre solo tras un login plenamente autorizado y antes de emitir el refresh token:
        // el usuario está rastreado por el DbContext de la petición e IssueAsync persiste
        // ambos cambios en el mismo SaveChanges (misma transacción implícita).
        if (_passwordHasher.NeedsRehash(user.PasswordHash))
        {
            string rehashedPassword = _passwordHasher.HashPassword(command.Password);
            user.RehashPassword(new PasswordHash(rehashedPassword));
        }

        AccessTokenResult accessToken = _tokenGenerator.GenerateToken(user, roleName);

        // ── Emitir refresh token inicial (rotación: nueva familia) ──
        Guid familyId = Guid.CreateVersion7();
        var refreshMaterial = _refreshTokenGenerator.Generate();
        DateTime issuedExpiresAtUtc = await _refreshTokenStore.IssueAsync(
            user.Id,
            familyId,
            refreshMaterial.TokenHash,
            _options.RefreshTokenLifetime,
            _options.FamilyAbsoluteLifetime,
            cancellationToken);

        var response = new LoginResponse(
            Token: accessToken.Token,
            UserId: user.Id,
            RoleId: user.RoleId,
            Role: roleName,
            Email: user.Email.Value,
            FullName: user.FullName,
            TenantId: user.TenantId,
            ExpiresAtUtc: accessToken.ExpiresAtUtc,
            RefreshToken: refreshMaterial.Token,
            RefreshTokenMaxAgeSeconds: RefreshTokenMaxAge.Compute(issuedExpiresAtUtc, nowUtc));

        return response;
    }
}
