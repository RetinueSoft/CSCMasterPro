using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Services;

namespace CSCMasterPro.Api.Setup;

/// Carries the service setup between databases (docs/deploy-vps.md), run in place of the web server:
///
///   dotnet CSCMasterPro.Api.dll export-services [file]     JSON to the file (or standard output)
///   dotnet CSCMasterPro.Api.dll import-services [file]     JSON from the file (or standard input)
///
/// The file holds only which services are on, which were checked, and their questions and documents.
public static class ServiceCommands
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static bool IsCommand(string[] args) => args is ["export-services", ..] or ["import-services", ..];

    public static async Task<int> RunAsync(string[] args, ServiceSetupTransferService transfer)
    {
        var path = args.Length > 1 ? args[1] : null;
        if (args[0] == "export-services")
        {
            var text = JsonSerializer.Serialize(await transfer.ExportAsync(CancellationToken.None), Json);
            if (path is null) { Console.WriteLine(text); return 0; }
            await File.WriteAllTextAsync(path, text);
            Console.WriteLine($"Service setup written to {Path.GetFullPath(path)}.");
            return 0;
        }

        ServiceSetupFile? file;
        try
        {
            var text = path is null ? await Console.In.ReadToEndAsync() : await File.ReadAllTextAsync(path);
            file = JsonSerializer.Deserialize<ServiceSetupFile>(text, Json);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Cannot read the service setup file: {e.Message}");
            return 1;
        }
        if (file is null) { Console.Error.WriteLine("The service setup file is empty."); return 1; }

        var result = await transfer.ImportAsFirstAdminAsync(file, CancellationToken.None);
        if (result.Status != ResultStatus.Success)
        {
            Console.Error.WriteLine("Nothing was imported:");
            if (result.FieldErrors is { Count: > 0 } errors)
                foreach (var (field, message) in errors) Console.Error.WriteLine($"  {field}: {message}");
            else Console.Error.WriteLine($"  {result.Error}");
            return 1;
        }
        var r = result.Value!;
        Console.WriteLine($"Imported {r.Services} service(s); switched on: {(r.Active > 0 ? string.Join(", ", r.Codes) : "none")}.");
        return 0;
    }
}
