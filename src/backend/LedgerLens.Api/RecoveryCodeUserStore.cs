using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal sealed class RecoveryCodeUserStore(
    LedgerLensDbContext db,
    IdentityErrorDescriber errors,
    IPasswordHasher<ApplicationUser> hasher) : UserOnlyStore<ApplicationUser, LedgerLensDbContext, Guid>(db, errors)
{
    // Identity's native store uses this token so older enrollments can keep their codes.
    internal const string RecoveryProvider = "[AspNetUserStore]";
    internal const string RecoveryToken = "RecoveryCodes";
    private const string HashPrefix = "pbkdf2:";

    public override Task ReplaceCodesAsync(ApplicationUser user, IEnumerable<string> recoveryCodes, CancellationToken ct) =>
        base.ReplaceCodesAsync(user, recoveryCodes.Select(code => Protect(user, code)), ct);

    public override async Task<bool> RedeemCodeAsync(ApplicationUser user, string code, CancellationToken ct)
    {
        var codes = Split(await GetTokenAsync(user, RecoveryProvider, RecoveryToken, ct));
        var index = Array.FindIndex(codes, stored => Matches(user, stored, code));
        if (index < 0)
            return false;

        var remaining = codes.Where((_, position) => position != index).Select(stored => Protect(user, stored));
        await base.ReplaceCodesAsync(user, remaining, ct);
        return true;
    }

    public async Task ProtectLegacyCodesAsync(CancellationToken ct = default)
    {
        var tokens = Context.Set<IdentityUserToken<Guid>>();
        while (true)
        {
            var legacy = await (from token in tokens.AsNoTracking()
                                join user in Context.Users.AsNoTracking() on token.UserId equals user.Id
                                where token.LoginProvider == RecoveryProvider && token.Name == RecoveryToken
                                      && token.Value != null && token.Value != "" && !token.Value.StartsWith(HashPrefix)
                                orderby token.UserId
                                select new { User = user, token.Value })
                .Take(20).ToArrayAsync(ct);
            if (legacy.Length == 0)
                return;

            foreach (var record in legacy)
            {
                var protectedValue = string.Join(';', Split(record.Value).Select(code => Protect(record.User, code)));
                // A concurrent redemption or regeneration owns the newer value.
                await tokens.Where(token => token.UserId == record.User.Id && token.LoginProvider == RecoveryProvider
                                           && token.Name == RecoveryToken && token.Value == record.Value)
                    .ExecuteUpdateAsync(update => update.SetProperty(token => token.Value, protectedValue), ct);
            }
        }
    }

    private string Protect(ApplicationUser user, string code) => code.StartsWith(HashPrefix, StringComparison.Ordinal)
        ? code : HashPrefix + hasher.HashPassword(user, code);

    private bool Matches(ApplicationUser user, string stored, string submitted)
    {
        if (stored.StartsWith(HashPrefix, StringComparison.Ordinal))
            return hasher.VerifyHashedPassword(user, stored[HashPrefix.Length..], submitted) != PasswordVerificationResult.Failed;

        return string.Equals(stored, submitted, StringComparison.Ordinal);
    }

    private static string[] Split(string? codes) => (codes ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
}
