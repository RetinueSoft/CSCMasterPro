using CSCMasterPro.Domain.Common;
using CSCMasterPro.Infrastructure.Security;

namespace CSCMasterPro.Api.Setup;

/// Setup commands for a server (docs/deploy-vps.md), run in place of the web server:
///
///   dotnet CSCMasterPro.Api.dll admin-status                 exit 0: a login exists, 3: none yet
///   dotnet CSCMasterPro.Api.dll create-admin [--phone N]     asks for the password (typed twice, not shown)
///   dotnet CSCMasterPro.Api.dll set-password [--phone N]     a login's password set again (forgotten / mistyped)
///
/// The password is read from the terminal (or one line of standard input when piped), so it
/// is never written to the repository, a settings file or the shell history.
public static class AdminCommands
{
    public const int NoLoginYet = 3;

    public static bool IsCommand(string[] args) => args is ["admin-status", ..] or ["create-admin", ..] or ["set-password", ..];

    public static async Task<int> RunAsync(string[] args, FirstStartService firstStart, IConfiguration config)
    {
        var hasUsers = await firstStart.HasUsersAsync(CancellationToken.None);
        if (args[0] == "admin-status")
        {
            Console.WriteLine(hasUsers ? "A login exists." : "No login yet: run create-admin.");
            return hasUsers ? 0 : NoLoginYet;
        }

        if (hasUsers && args[0] == "create-admin")
        {
            Console.WriteLine("This database already has logins; nothing was changed. To set a password again: set-password.");
            return 0;
        }
        if (!hasUsers && args[0] == "set-password")
        {
            Console.WriteLine("No login yet: run create-admin.");
            return NoLoginYet;
        }

        var phoneIndex = Array.IndexOf(args, "--phone");
        var phone = phoneIndex > 0 && phoneIndex + 1 < args.Length
            ? args[phoneIndex + 1]
            : config["SeedAdmin:Phone"] ?? FirstStartService.DefaultAdminPhone;

        string password;
        if (Console.IsInputRedirected)
            password = Console.ReadLine() ?? "";
        else
        {
            password = ReadHidden($"Password for admin {phone} (at least {FirstStartService.MinPasswordLength} characters): ");
            if (ReadHidden("Type it again: ") != password)
            {
                Console.Error.WriteLine("The two passwords differ; nothing was changed.");
                return 1;
            }
        }

        if (args[0] == "set-password")
        {
            var set = await firstStart.SetPasswordAsync(phone, password, CancellationToken.None);
            if (set.Status != ResultStatus.Success)
            {
                Console.Error.WriteLine($"Not changed: {Describe(set)}");
                return 1;
            }
            Console.WriteLine($"Password set for {set.Value!.Phone}. Log in to the web app with it.");
            return 0;
        }

        var result = await firstStart.CreateFirstAdminAsync(phone, password, CancellationToken.None);
        if (result.Status != ResultStatus.Success)
        {
            Console.Error.WriteLine($"Not created: {Describe(result)}");
            return 1;
        }
        Console.WriteLine($"Created the admin login {result.Value!.Phone}. Log in to the web app with it.");
        return 0;
    }

    public static string Describe(OperationResult result) =>
        result.FieldErrors is { Count: > 0 } errors ? string.Join(" ", errors.Values) : result.Error ?? result.Status.ToString();

    private static string ReadHidden(string prompt)
    {
        Console.Write(prompt);
        var text = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (text.Length > 0) text.Length--; }
            else if (!char.IsControl(key.KeyChar)) text.Append(key.KeyChar);
        }
        Console.WriteLine();
        return text.ToString();
    }
}
