using System.Net;
using System.Threading.RateLimiting;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

namespace LedgerLens.Api;

internal static class Authentication
{
    public static void AddLedgerLensAuthentication(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddIdentityCore<ApplicationUser>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Password.RequiredLength = 12;
            options.Password.RequiredUniqueChars = 4;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddSignInManager()
            .AddUserStore<RecoveryCodeUserStore>()
            .AddUserManager<AuthenticatorUserManager>();
        services.AddScoped<MultiFactorAuthentication>();
        services.AddKeyedSingleton(MultiFactorAuthentication.ClockKey, TimeProvider.System);

        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.HttpOnly = true;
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
                    if (context.Principal?.HasClaim("amr", "mfa") != true
                        || await manager.ValidateSecurityStampAsync(context.Principal) is not { TwoFactorEnabled: true })
                        context.RejectPrincipal();
                };
            })
            .AddCookie(MultiFactorAuthentication.PendingScheme, options =>
            {
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
                options.SlidingExpiration = false;
            });
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<IWebHostEnvironment, IConfiguration>((options, environment, configuration) =>
                ConfigureCookie(options.Cookie, "LedgerLens.Session", AllowsLocalHttp(environment, configuration)));
        services.AddOptions<CookieAuthenticationOptions>(MultiFactorAuthentication.PendingScheme)
            .Configure<IWebHostEnvironment, IConfiguration>((options, environment, configuration) =>
                ConfigureCookie(options.Cookie, "LedgerLens.Pending", AllowsLocalHttp(environment, configuration)));

        services.AddAuthorization();
        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
        services.AddOptions<AntiforgeryOptions>()
            .Configure<IWebHostEnvironment, IConfiguration>((options, environment, configuration) =>
                ConfigureCookie(options.Cookie, "LedgerLens.Antiforgery", AllowsLocalHttp(environment, configuration)));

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
            options.AddPolicy("mfa", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 30,
                    QueueLimit = 0,
                    Window = TimeSpan.FromMinutes(1)
                }));
        });
    }

    public static bool AllowsLocalHttp(IWebHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() || configuration.GetValue<bool>("LedgerLens:AllowInsecureLoopbackCookies");

    private static void ConfigureCookie(CookieBuilder cookie, string name, bool allowsLocalHttp)
    {
        cookie.Name = allowsLocalHttp ? name : "__Host-" + name;
        cookie.Path = "/";
        cookie.SecurePolicy = allowsLocalHttp ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    }

    public static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    public static void MapSessionEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth").WithTags("Session");
        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
            Results.Ok(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));
        MultiFactorAuthentication.MapEndpoints(auth);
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
        await context.SignOutAsync(MultiFactorAuthentication.PendingScheme);
        return Results.NoContent();
    }

    private static async Task<IResult> CurrentUserAsync(HttpContext context, UserManager<ApplicationUser> users)
    {
        var user = await users.GetUserAsync(context.User);
        return user is null
            ? Results.Unauthorized()
            : Results.Ok(new { user.Id, user.Email });
    }

}
