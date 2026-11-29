using LedgerLens.Api;
using LedgerLens.Infrastructure;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Console;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(options =>
{
    options.TimestampFormat = "O";
    options.UseUtcTimestamp = true;
    options.JsonWriterOptions = new() { Indented = false };
});

builder.Services.AddOpenApi();
builder.Services.AddLedgerLensInfrastructure();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

if (app.Environment.WebRootFileProvider is not NullFileProvider)
{
    app.UseFileServer();
}

app.MapHealthEndpoints();
app.Run();

public partial class Program;
