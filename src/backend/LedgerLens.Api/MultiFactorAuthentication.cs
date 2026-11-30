using System.Security.Claims;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal sealed class MultiFactorAuthentication(
    AuthenticatorUserManager users,
    SignInManager<ApplicationUser> signIn,
    LedgerLensDbContext db,
    [FromKeyedServices(MultiFactorAuthentication.ClockKey)] TimeProvider clock)
{
    public const string PendingScheme = "LedgerLens.Pending";
    public const string ClockKey = "authenticator";
    private const string TokenProvider = "LedgerLens";
    private const string PendingToken = "PendingAuthentication";
    private const string Stamp = "stamp";
    private const string Nonce = "nonce";
    private const string Key = "key";
    private const string Operation = "operation";
    private const string Verify = "verify";
    private const string Enroll = "enroll";
    private const string Replace = "replace";
    private static readonly ApplicationUser DummyUser = new();
    private static readonly PasswordHasher<ApplicationUser> DummyHasher = new();
    private static readonly string DummyHash = DummyHasher.HashPassword(DummyUser, Guid.NewGuid().ToString());

    public static void MapEndpoints(RouteGroupBuilder auth)
    {
        auth.MapPost("/login", (PasswordRequest request, HttpContext context, MultiFactorAuthentication mfa,
            CancellationToken ct) => mfa.StartLoginAsync(request, context, ct)).RequireRateLimiting("login");
        var group = auth.MapGroup("/mfa").RequireRateLimiting("mfa");
        group.MapGet("/status", (HttpContext context, MultiFactorAuthentication mfa) => mfa.StatusAsync(context));
        group.MapPost("/complete", (FactorRequest request, HttpContext context, MultiFactorAuthentication mfa,
            CancellationToken ct) => mfa.CompleteAsync(request, context, ct));
        group.MapPost("/cancel", (HttpContext context, MultiFactorAuthentication mfa,
            CancellationToken ct) => mfa.CancelAsync(context, ct));
        group.MapPost("/replacement", (ManagementRequest request, HttpContext context, MultiFactorAuthentication mfa,
            CancellationToken ct) => mfa.ManageAsync(request, context, true, ct)).RequireAuthorization();
        group.MapPost("/recovery", (ManagementRequest request, HttpContext context, MultiFactorAuthentication mfa,
            CancellationToken ct) => mfa.ManageAsync(request, context, false, ct)).RequireAuthorization();
    }

    private async Task<IResult> StartLoginAsync(PasswordRequest request, HttpContext context, CancellationToken ct)
    {
        if (context.User.Identity?.IsAuthenticated == true)
            return Results.Conflict();
        await context.SignOutAsync(PendingScheme);
        var email = request.Email?.Trim();
        if (email is not { Length: > 0 and <= 256 } || request.Password is not { Length: > 0 and <= 256 })
            return InvalidPassword();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var normalizedEmail = users.NormalizeEmail(email);
        var id = await db.Users.Where(user => user.NormalizedEmail == normalizedEmail)
            .Select(user => (Guid?)user.Id).SingleOrDefaultAsync(ct);
        var user = id.HasValue ? await LockUserAsync(id.Value, ct) : null;
        var allowed = user is not null && await signIn.CanSignInAsync(user) && !await users.IsLockedOutAsync(user);
        if (!allowed)
            DummyHasher.VerifyHashedPassword(DummyUser, DummyHash, request.Password);
        if (!allowed || !await users.CheckPasswordAsync(user!, request.Password))
        {
            if (allowed && !(await users.AccessFailedAsync(user!)).Succeeded)
                return Results.Conflict();
            var locked = user is not null && await users.IsLockedOutAsync(user);
            Audit(context, null, locked ? "session.locked" : "session.login_failed");
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return InvalidPassword();
        }

        var mode = user!.TwoFactorEnabled ? Verify : Enroll;
        var pending = await CreatePendingAsync(user, mode);
        if (pending is null)
            return Results.Conflict();
        await transaction.CommitAsync(ct);
        return await IssuePendingAsync(context, pending);
    }

    private async Task<IResult> StatusAsync(HttpContext context)
    {
        var pending = await ReadPendingAsync(context);
        if (pending is null)
            return Results.Unauthorized();
        var user = await users.FindByIdAsync(pending.Id.ToString());
        if (!await IsCurrentAsync(user, pending))
            return Results.Unauthorized();
        return Results.Ok(Describe(pending, user!));
    }

    private async Task<IResult> CompleteAsync(FactorRequest request, HttpContext context, CancellationToken ct)
    {
        var pending = await ReadPendingAsync(context);
        if (pending is null)
            return Results.Unauthorized();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var user = await LockUserAsync(pending.Id, ct);
        if (!await IsCurrentAsync(user, pending))
            return Results.Unauthorized();

        var verified = pending.Mode == Verify
            ? await VerifyCurrentFactorAsync(user!, request.Code, request.Recovery, ct)
            : !request.Recovery && await users.RedeemAuthenticatorAsync(user!, request.Code, clock.GetUtcNow().UtcDateTime,
                ct, proposedKey: pending.Key!);
        if (!verified)
        {
            if (!await RecordFailureAsync(user!, context, ct))
                return Results.Conflict();
            await transaction.CommitAsync(ct);
            return InvalidFactor();
        }

        string[]? recoveryCodes = null;
        if (pending.Key is not null)
        {
            if (!(await users.ActivateAuthenticatorAsync(user!, pending.Key, ct)).Succeeded)
                return Results.Conflict();
            recoveryCodes = await GenerateRecoveryCodesAsync(user!);
            if (recoveryCodes is null)
                return Results.Conflict();
            Audit(context, user!.Id, pending.Mode == Replace ? "session.mfa_replaced" : "session.mfa_enrolled");
        }
        if (request.Recovery)
            Audit(context, user!.Id, "session.mfa_recovery_used");
        if (!(await users.RemoveAuthenticationTokenAsync(user!, TokenProvider, PendingToken)).Succeeded
            || !(await users.ResetAccessFailedCountAsync(user!)).Succeeded)
            return Results.Conflict();
        if (pending.Mode != Replace)
            Audit(context, user!.Id, "session.login");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await context.SignOutAsync(PendingScheme);
        await SignInAsync(user!);
        return recoveryCodes is null ? Results.NoContent() : Results.Ok(new { recoveryCodes });
    }

    private async Task<IResult> CancelAsync(HttpContext context, CancellationToken ct)
    {
        if (await ReadPendingAsync(context) is { } pending)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var user = await LockUserAsync(pending.Id, ct);
            if (await IsCurrentAsync(user, pending)
                && !(await users.RemoveAuthenticationTokenAsync(user!, TokenProvider, PendingToken)).Succeeded)
                return Results.Conflict();
            await transaction.CommitAsync(ct);
        }
        await context.SignOutAsync(PendingScheme);
        return Results.NoContent();
    }

    private async Task<IResult> ManageAsync(ManagementRequest request, HttpContext context, bool replacement, CancellationToken ct)
    {
        if (!Guid.TryParse(users.GetUserId(context.User), out var id) ||
            request.Password is not { Length: > 0 and <= 256 })
            return Results.Unauthorized();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var user = await LockUserAsync(id, ct);
        if (user is null || !user.TwoFactorEnabled || await users.IsLockedOutAsync(user)
            || context.User.FindFirstValue(users.Options.ClaimsIdentity.SecurityStampClaimType) != user.SecurityStamp)
            return Results.Unauthorized();
        if (!await users.CheckPasswordAsync(user, request.Password)
            || !await VerifyCurrentFactorAsync(user, request.Code, request.Recovery, ct))
        {
            if (!await RecordFailureAsync(user, context, ct))
                return Results.Conflict();
            await transaction.CommitAsync(ct);
            return InvalidFactor();
        }
        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded)
            return Results.Conflict();
        if (request.Recovery)
            Audit(context, user.Id, "session.mfa_recovery_used");
        if (replacement)
        {
            var pending = await CreatePendingAsync(user, Replace);
            if (pending is null)
                return Results.Conflict();
            Audit(context, user.Id, "session.mfa_replacement_started");
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await IssuePendingAsync(context, pending);
        }

        var recoveryCodes = await GenerateRecoveryCodesAsync(user);
        if (recoveryCodes is null || !(await users.UpdateSecurityStampAsync(user)).Succeeded
            || !(await users.RemoveAuthenticationTokenAsync(user, TokenProvider, PendingToken)).Succeeded)
            return Results.Conflict();
        Audit(context, user.Id, "session.mfa_recovery_regenerated");
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await context.SignOutAsync(PendingScheme);
        await SignInAsync(user);
        return Results.Ok(new { recoveryCodes });
    }

    private async Task<Pending?> CreatePendingAsync(ApplicationUser user, string mode)
    {
        var pending = new Pending(user.Id, user.SecurityStamp!, Guid.NewGuid().ToString("N"), mode,
            mode == Verify ? null : users.GenerateNewAuthenticatorKey());
        return (await users.SetAuthenticationTokenAsync(user, TokenProvider, PendingToken, pending.Nonce)).Succeeded
            ? pending : null;
    }

    private static async Task<IResult> IssuePendingAsync(HttpContext context, Pending pending)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, pending.Id.ToString()),
            new(Stamp, pending.Stamp),
            new(Nonce, pending.Nonce),
            new(Operation, pending.Mode)
        };
        if (pending.Key is not null)
            claims.Add(new(Key, pending.Key));
        await context.SignInAsync(PendingScheme, new ClaimsPrincipal(new ClaimsIdentity(claims, PendingScheme)));
        return Results.Json(new { step = pending.Mode }, statusCode: StatusCodes.Status202Accepted);
    }

    private async Task<Pending?> ReadPendingAsync(HttpContext context)
    {
        var ticket = await context.AuthenticateAsync(PendingScheme);
        var principal = ticket.Principal;
        var mode = principal?.FindFirstValue(Operation);
        if (principal is null || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            || principal.FindFirstValue(Stamp) is not { } stamp
            || principal.FindFirstValue(Nonce) is not { } nonce
            || mode is not (Verify or Enroll or Replace))
            return null;
        var key = principal.FindFirstValue(Key);
        if ((mode == Verify) != (key is null))
            return null;
        var authenticated = context.User.Identity?.IsAuthenticated == true;
        if (mode == Replace
            ? !authenticated || users.GetUserId(context.User) != id.ToString()
            : authenticated)
            return null;
        return new(id, stamp, nonce, mode, key);
    }

    private async Task<bool> IsCurrentAsync(ApplicationUser? user, Pending pending) =>
        user is not null && user.SecurityStamp == pending.Stamp && !await users.IsLockedOutAsync(user)
        && user.TwoFactorEnabled == (pending.Mode != Enroll)
        && await users.GetAuthenticationTokenAsync(user, TokenProvider, PendingToken) == pending.Nonce;

    private static object Describe(Pending pending, ApplicationUser user)
    {
        if (pending.Key is null)
            return new { step = pending.Mode };
        var account = Uri.EscapeDataString(user.Email ?? user.Id.ToString());
        var uri = $"otpauth://totp/LedgerLens:{account}?secret={pending.Key}&issuer=LedgerLens&digits=6&period=30";
        return new { step = pending.Mode, key = pending.Key, uri };
    }

    private async Task<ApplicationUser?> LockUserAsync(Guid id, CancellationToken ct)
    {
        // Cookie validation may have loaded an earlier version of this user into the request scope.
        if (db.Users.Local.SingleOrDefault(user => user.Id == id) is { } tracked)
            db.Entry(tracked).State = EntityState.Detached;
        var rows = await db.Users.FromSqlInterpolated($"""SELECT * FROM "AspNetUsers" WHERE "Id" = {id} FOR UPDATE""")
            .ToListAsync(ct);
        return rows.SingleOrDefault();
    }

    private async Task<bool> VerifyCurrentFactorAsync(ApplicationUser user, string? value, bool recovery, CancellationToken ct)
    {
        if (recovery)
            return value is { Length: > 0 and <= 64 }
                && (await users.RedeemTwoFactorRecoveryCodeAsync(user, value.Trim())).Succeeded;
        return await users.RedeemAuthenticatorAsync(user, value, clock.GetUtcNow().UtcDateTime, ct);
    }

    private async Task<bool> RecordFailureAsync(ApplicationUser user, HttpContext context, CancellationToken ct)
    {
        if (!(await users.AccessFailedAsync(user)).Succeeded)
            return false;
        Audit(context, user.Id, "session.mfa_rejected");
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<string[]?> GenerateRecoveryCodesAsync(ApplicationUser user) =>
        (await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10))?.ToArray();

    private Task SignInAsync(ApplicationUser user) => signIn.SignInWithClaimsAsync(user, false, [new Claim("amr", "mfa")]);

    private void Audit(HttpContext context, Guid? actor, string action) =>
        db.AuditEvents.Add(new() { ActorId = actor, Action = action, CorrelationId = context.TraceIdentifier });

    private static IResult InvalidPassword() => Results.Problem(title: "Invalid email or password.", statusCode: 401);
    private static IResult InvalidFactor() => Results.Problem(title: "Invalid authentication code.", statusCode: 401);

    private sealed record PasswordRequest(string? Email, string? Password);
    private sealed record FactorRequest(string? Code, bool Recovery);
    private sealed record ManagementRequest(string? Password, string? Code, bool Recovery);
    private sealed record Pending(Guid Id, string Stamp, string Nonce, string Mode, string? Key);
}
