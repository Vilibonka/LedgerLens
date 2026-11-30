using System.Globalization;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OtpNet;

namespace LedgerLens.Api;

internal sealed class AuthenticatorUserManager(
    IUserStore<ApplicationUser> store,
    IOptions<IdentityOptions> options,
    IPasswordHasher<ApplicationUser> passwordHasher,
    IEnumerable<IUserValidator<ApplicationUser>> userValidators,
    IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
    ILookupNormalizer normalizer,
    IdentityErrorDescriber errors,
    IServiceProvider services,
    ILogger<UserManager<ApplicationUser>> logger)
    : UserManager<ApplicationUser>(store, options, passwordHasher, userValidators, passwordValidators,
        normalizer, errors, services, logger)
{
    private const string LoginProvider = "LedgerLens";
    private const string AuthenticatorStep = "LastAuthenticatorStep";

    // The caller holds the PostgreSQL account lock through the authentication transaction.
    public async Task<bool> RedeemAuthenticatorAsync(ApplicationUser user, string? code, DateTime utcNow,
        CancellationToken ct, string? proposedKey = null)
    {
        if (code is not { Length: 6 } || !code.All(char.IsAsciiDigit))
            return false;
        var key = proposedKey ?? await GetAuthenticatorKeyAsync(user);
        if (key is null || !new Totp(Base32Encoding.ToBytes(key)).VerifyTotp(utcNow, code, out var step))
            return false;

        var tokens = (IUserAuthenticationTokenStore<ApplicationUser>)Store;
        var last = await tokens.GetTokenAsync(user, LoginProvider, AuthenticatorStep, ct);
        if (proposedKey is null && last is not null &&
            (!long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var prior) || step <= prior))
            return false;

        await tokens.SetTokenAsync(user, LoginProvider, AuthenticatorStep, step.ToString(CultureInfo.InvariantCulture), ct);
        return true;
    }

    public async Task<IdentityResult> ActivateAuthenticatorAsync(ApplicationUser user, string key, CancellationToken ct)
    {
        await ((IUserAuthenticatorKeyStore<ApplicationUser>)Store).SetAuthenticatorKeyAsync(user, key, ct);
        return await SetTwoFactorEnabledAsync(user, true);
    }
}
