using System.Net;
using System.Threading.RateLimiting;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

namespace LedgerLens.Api;

internal static class Authentication
{
    public static void AddLedgerLensAuthentication(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        var securePolicy = AllowsLocalHttp(builder.Environment, builder.Configuration) ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;

        services.AddIdentityCore<ApplicationUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Password.RequiredLength = 12;
            options.Password.RequiredUniqueChars = 4;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddSignInManager().AddEntityFrameworkStores<LedgerLensDbContext>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.Name = "LedgerLens.Session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = securePolicy;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
                options.Events.OnValidatePrincipal = async context =>
                {
                    var manager = context.HttpContext.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>();
                    if (await manager.ValidateSecurityStampAsync(context.Principal) is null)
                        context.RejectPrincipal();
                };
            });

        services.AddAuthorization();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "LedgerLens.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = securePolicy;
        });

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddConcurrencyLimiter("reporting", policy =>
            {
                policy.PermitLimit = 4;
                policy.QueueLimit = 0;
            });
            options.AddConcurrencyLimiter("reconciliation", policy =>
            {
                policy.PermitLimit = 8;
                policy.QueueLimit = 0;
            });
            options.AddPolicy("imports", context => RateLimitPartition.GetConcurrencyLimiter(
                context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
                _ => new ConcurrencyLimiterOptions { PermitLimit = 2, QueueLimit = 0 }));
            options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
        });
    }

    public static bool AllowsLocalHttp(IWebHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() || configuration.GetValue<bool>("LedgerLens:AllowInsecureLoopbackCookies");

    public static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    public static void MapSessionEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Session");
        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
            Results.Ok(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));
        auth.MapPost("/login", LoginAsync).RequireRateLimiting("login");
        auth.MapPost("/logout", LogoutAsync).RequireAuthorization();
        auth.MapGet("/me", CurrentUserAsync).RequireAuthorization();
    }

    public static async ValueTask<object?> ValidateAntiforgeryAsync(
        EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
    {
        var context = invocation.HttpContext;
        if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method)
            || HttpMethods.IsPatch(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method))
        {
            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            if (!context.Request.Headers.ContainsKey("X-CSRF-TOKEN") || !await antiforgery.IsRequestValidAsync(context))
                return Results.Problem(title: "Invalid request verification token.", statusCode: 400);
        }

        return await next(invocation);
    }

    private static readonly ApplicationUser DummyUser = new();
    private static readonly PasswordHasher<ApplicationUser> DummyHasher = new();
    private static readonly string DummyHash = DummyHasher.HashPassword(DummyUser, Guid.NewGuid().ToString());

    private static async Task<IResult> LoginAsync(LoginRequest request, HttpContext context,
        UserManager<ApplicationUser> users, SignInManager<ApplicationUser> signIn, LedgerLensDbContext db, CancellationToken ct)
    {
        if (context.User.Identity?.IsAuthenticated == true)
            return Results.Conflict();

        var email = request.Email?.Trim();
        if (email is not { Length: > 0 and <= 256 } || request.Password is not { Length: > 0 and <= 256 })
            return Results.Problem(title: "Invalid email or password.", statusCode: 401);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var user = await users.FindByEmailAsync(email);
        var result = user is null
            ? SignInResult.Failed
            : await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);

        if (user is null || result.IsLockedOut)
            DummyHasher.VerifyHashedPassword(DummyUser, DummyHash, request.Password);

        db.AuditEvents.Add(new()
        {
            ActorId = result.Succeeded ? user?.Id : null,
            Action = result.Succeeded ? "session.login" : result.IsLockedOut ? "session.locked" : "session.login_failed",
            CorrelationId = context.TraceIdentifier
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        if (!result.Succeeded)
            return Results.Problem(title: "Invalid email or password.", statusCode: 401);

        await signIn.SignInAsync(user!, isPersistent: false);
        return Results.NoContent();
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, UserManager<ApplicationUser> users,
        SignInManager<ApplicationUser> signIn, LedgerLensDbContext db, CancellationToken ct)
    {
        var user = await users.GetUserAsync(context.User);
        if (user is null)
            return Results.Unauthorized();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!(await users.UpdateSecurityStampAsync(user)).Succeeded)
            return Results.Conflict();

        db.AuditEvents.Add(new() { ActorId = user.Id, Action = "session.logout", CorrelationId = context.TraceIdentifier });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await signIn.SignOutAsync();
        return Results.NoContent();
    }

    private static async Task<IResult> CurrentUserAsync(HttpContext context, UserManager<ApplicationUser> users)
    {
        var user = await users.GetUserAsync(context.User);
        return user is null
            ? Results.Unauthorized()
            : Results.Ok(new { user.Id, user.Email });
    }

    private sealed record LoginRequest(string? Email, string? Password);
}
