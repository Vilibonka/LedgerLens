using System.ComponentModel.DataAnnotations;
using LedgerLens.Domain;
using LedgerLens.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LedgerLens.Api;

internal static class OperatorCommands
{
    public static bool IsOperatorCommand(string[] args) =>
        args.FirstOrDefault() is "migrate" or "create-user" or "bootstrap-admin";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LedgerLensDbContext>();
        if (args is ["migrate"])
        {
            await db.Database.MigrateAsync();
            var store = (RecoveryCodeUserStore)scope.ServiceProvider.GetRequiredService<IUserStore<ApplicationUser>>();
            await store.ProtectLegacyCodesAsync();
            return 0;
        }

        var bootstrap = args is ["bootstrap-admin", _, _, _];
        if (!bootstrap && args is not ["create-user", _])
            return Fail("Use migrate, create-user <email>, or bootstrap-admin <slug> <name> <email>.");

        var email = args[^1].Trim();
        if (email.Length > 256 || !new EmailAddressAttribute().IsValid(email))
            return Fail("Enter a valid email address.");

        Organization? organization = null;
        if (bootstrap)
        {
            var slug = args[1];
            var name = args[2].Trim();
            if (!OrganizationAdministration.IsKey(slug, 64) || slug.Any(char.IsAsciiLetterUpper)
                || name is not { Length: > 0 and <= 160 } || name.Any(char.IsControl))
                return Fail("Enter a lowercase organization slug and a valid display name.");

            organization = new() { Slug = slug, Name = name };
        }

        Console.Error.Write("Password: ");
        var password = ReadPassword();
        if (password is not { Length: >= 12 and <= 256 })
            return Fail("Enter a password between 12 and 256 characters.");

        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (organization is not null && await db.Organizations.AnyAsync(value => value.Slug == organization.Slug))
            return Fail("The organization already exists.");

        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = email, Email = email };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
            return Fail(string.Join(" ", result.Errors.Select(error => error.Code)));

        if (organization is not null)
        {
            db.Organizations.Add(organization);
            db.Memberships.Add(new() { OrganizationId = organization.Id, UserId = user.Id, Role = OrganizationRole.Administrator });
        }

        db.AuditEvents.Add(new()
        {
            OrganizationId = organization?.Id, ResourceId = user.Id,
            Action = organization is null ? "operator.user_created" : "operator.organization_bootstrapped",
            NewRole = organization is null ? null : OrganizationRole.Administrator,
            CorrelationId = $"operator-{Guid.NewGuid():N}"
        });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        Console.WriteLine($"User ID: {user.Id}");
        if (organization is not null)
            Console.WriteLine($"Organization ID: {organization.Id}");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string? ReadPassword()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine();

        var password = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                return password.ToString();
            }
            if (key.Key == ConsoleKey.Backspace && password.Length > 0)
                password.Length--;
            else if (!char.IsControl(key.KeyChar))
                password.Append(key.KeyChar);
        }
    }
}
