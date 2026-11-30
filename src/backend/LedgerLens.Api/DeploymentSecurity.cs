using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;

namespace LedgerLens.Api;

internal static class DeploymentSecurity
{
    private const string ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; "
        + "img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; "
        + "base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    public static X509Certificate2? ConfigureLedgerLensKeyStorage(this WebApplicationBuilder builder)
    {
        var settings = builder.Configuration.GetSection("LedgerLens:DataProtection");
        var keyDirectory = settings["KeyDirectory"];
        var certificatePath = settings["CertificatePath"];
        var passwordFile = settings["CertificatePasswordFile"];
        if (keyDirectory is null && certificatePath is null && passwordFile is null)
            return null;

        if (string.IsNullOrWhiteSpace(keyDirectory) || string.IsNullOrWhiteSpace(certificatePath))
            throw new InvalidOperationException("Configure both the Data Protection key directory and certificate path.");

        var directory = CreatePrivateKeyDirectory(keyDirectory);
        var password = passwordFile is null ? null : File.ReadAllText(passwordFile).TrimEnd('\r', '\n');
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(certificatePath, password,
            X509KeyStorageFlags.EphemeralKeySet);
        using var privateKey = certificate.GetRSAPrivateKey();
        if (privateKey is null)
        {
            certificate.Dispose();
            throw new InvalidOperationException("The Data Protection certificate must contain an RSA private key.");
        }

        builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(directory)
            .ProtectKeysWithCertificate(certificate);
        return certificate;
    }

    private static DirectoryInfo CreatePrivateKeyDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
            return Directory.CreateDirectory(path);

        const UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var directory = Directory.CreateDirectory(path, privateDirectory);
        if ((File.GetUnixFileMode(directory.FullName) & ~privateDirectory) != 0)
            throw new InvalidOperationException("The Data Protection key directory must be accessible only to its owner.");
        return directory;
    }

    public static void UseLedgerLensHttpSecurity(this WebApplication app)
    {
        var allowsLocalHttp = Authentication.AllowsLocalHttp(app.Environment, app.Configuration);

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/api/v1"))
                context.Response.Headers.CacheControl = "no-store";

            context.Response.OnStarting(static state =>
            {
                var (http, localHttp) = ((HttpContext, bool))state;
                var headers = http.Response.Headers;
                headers.ContentSecurityPolicy = ContentSecurityPolicy;
                headers.XFrameOptions = "DENY";
                headers.XContentTypeOptions = "nosniff";
                headers["Referrer-Policy"] = "no-referrer";
                headers["Permissions-Policy"] = "camera=(), geolocation=(), microphone=()";
                headers["Cross-Origin-Opener-Policy"] = "same-origin";
                if (!localHttp && http.Request.IsHttps && !Authentication.IsLoopbackHost(http.Request.Host.Host))
                    headers.StrictTransportSecurity = "max-age=31536000";
                if (http.Request.Path.StartsWithSegments("/api/v1") && !headers.ContainsKey("Cache-Control"))
                    headers.CacheControl = "no-store";
                return Task.CompletedTask;
            }, (context, allowsLocalHttp));

            var isHealthProbe = request.Path == "/health/live" || request.Path == "/health/ready";
            if (!isHealthProbe && !request.IsHttps && !(allowsLocalHttp && Authentication.IsLoopbackHost(request.Host.Host)))
            {
                await Results.Problem(title: "HTTPS is required.", statusCode: 400).ExecuteAsync(context);
                return;
            }

            await next(context);
        });
    }
}
