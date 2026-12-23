using Plate.Web.Data;
using Plate.Web.Features;
using Plate.Web.Features.Admin;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Cli;

/// <summary>
/// <c>dotnet Plate.Web.dll role grant|revoke dev|trainer --email ...</c> and <c>role list</c>. For Dev, which opens the
/// admin area (SPEC 12), it is the only way: there is deliberately no web page for that role.
/// </summary>
public static class RoleCommand
{
    public const string Name = "role";

    private const string Usage = """
        Usage: role <command>
          grant dev|trainer --email <email>
          revoke dev|trainer --email <email>
          list
        """;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter? output = null)
    {
        var o = output ?? Console.Out;
        var rest = args.Skip(1).ToArray();
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var ct = CancellationToken.None;

        if (rest is ["list", ..])
        {
            foreach (var user in await users.Users.OrderBy(u => u.Email).ToListAsync(ct))
            {
                // Dev first, whatever order the roles were given in.
                var held = await users.GetRolesAsync(user);
                var roles = string.Join(", ", AppRoles.All.Where(held.Contains));
                o.WriteLine(roles.Length > 0 ? $"{user.Email}  {roles}" : user.Email);
            }

            return 0;
        }

        if (rest is not [("grant" or "revoke") and var verb, var name, ..]
            || AppRoles.All.FirstOrDefault(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase)) is not { } role
            || CliArgs.Option(rest, "--email") is not { } email)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        var account = await users.FindByEmailAsync(email);
        if (account is null)
        {
            Console.Error.WriteLine($"No account with the email {email}.");
            return 1;
        }

        try
        {
            await scope.ServiceProvider.GetRequiredService<RoleAdmin>().SetAsync(account, role, verb == "grant", ct);
        }
        catch (ValidationException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        o.WriteLine((verb, role) switch
        {
            ("grant", _) => $"{account.Email} has the {role} role. A signed-in phone picks it up within 5 minutes, or at the next sign-in.",
            (_, AppRoles.Dev) => $"{account.Email} no longer has the {role} role. The admin area is closed to it now.",
            _ => $"{account.Email} no longer has the {role} role. A signed-in phone loses it within 5 minutes.",
        });
        return 0;
    }
}
