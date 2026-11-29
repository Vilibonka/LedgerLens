using System.Text.Json.Serialization;
using LedgerLens.Api;
using LedgerLens.Infrastructure;
using LedgerLens.Infrastructure.Ingestion;
using Microsoft.Extensions.FileProviders;

var isOperatorCommand = OperatorCommands.IsOperatorCommand(args);
var builder = WebApplication.CreateBuilder(isOperatorCommand ? [] : args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.TimestampFormat = "O";
    options.UseUtcTimestamp = true;
});

builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false)));
builder.Services.AddLedgerLensInfrastructure();
builder.AddLedgerLensAuthentication();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ImportAnalyzer>();
builder.Services.AddHostedService<ExpiredImportCleanup>();

var app = builder.Build();

if (isOperatorCommand)
{
    Environment.ExitCode = await OperatorCommands.RunAsync(app.Services, args);
    return;
}

app.UseExceptionHandler();
if (app.Environment.IsDevelopment())
    app.MapOpenApi();

if (app.Environment.WebRootFileProvider is not NullFileProvider)
    app.UseFileServer();

var allowsLocalHttp = Authentication.AllowsLocalHttp(app.Environment, app.Configuration);
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api/v1"))
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps && !(allowsLocalHttp && Authentication.IsLoopbackHost(context.Request.Host.Host)))
        {
            await Results.Problem(title: "HTTPS is required.", statusCode: 400).ExecuteAsync(context);
            return;
        }
    }
    await next(context);
});
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapHealthEndpoints();
var api = app.MapGroup("/api/v1").AddEndpointFilter(Authentication.ValidateAntiforgeryAsync);
api.MapSessionEndpoints();
var organization = api.MapOrganizations();
organization.MapAdministration();
organization.MapFinancialRecords();
organization.MapImports();
organization.MapReconciliation();
organization.MapInvestigations();
organization.MapFinancialRules();
organization.MapMarketplace();
organization.MapReporting();

app.Run();

public partial class Program;
