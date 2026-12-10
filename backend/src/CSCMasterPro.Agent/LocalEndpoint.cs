using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CSCMasterPro.Agent;

/// "Which agent is on this PC?" The web app in this PC's browser asks the agent on 127.0.0.1 (this PC only, never the
/// network) and then sends the agent id with its calls, so uploads, viewing and the e-Sevai robot go to THIS PC's
/// agent and never another shop PC's. Nothing secret is answered (no key, no folder): GET /whoami -> { agentId, label,
/// version }. Only the server's own web address (and, while developing against a local server, localhost pages) may
/// read the answer.
public sealed class LocalEndpoint : IAsyncDisposable
{
    public const int FirstPort = 47821;
    public const int PortCount = 5;

    private readonly WebApplication _app;
    public int Port { get; }

    private LocalEndpoint(WebApplication app, int port) { _app = app; Port = port; }

    /// Tries 47821..47825 (a second Windows user on the same PC gets the next free port); null when all are taken.
    public static async Task<LocalEndpoint?> StartAsync(AgentSettings settings)
    {
        for (var port = FirstPort; port < FirstPort + PortCount; port++)
        {
            var app = Build(settings, port);
            try
            {
                await app.StartAsync();
                return new LocalEndpoint(app, port);
            }
            catch (IOException) { await app.DisposeAsync(); }   // port in use
            catch (System.Net.Sockets.SocketException) { await app.DisposeAsync(); }
        }
        return null;
    }

    private static WebApplication Build(AgentSettings settings, int port)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            var origin = http.Request.Headers.Origin.ToString();
            if (origin.Length > 0)
            {
                if (!IsAllowedOrigin(origin, settings.ServerUrl))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
                http.Response.Headers["Access-Control-Allow-Origin"] = origin;
                http.Response.Headers["Vary"] = "Origin";
                http.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
                http.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type";
                http.Response.Headers["Access-Control-Allow-Private-Network"] = "true";   // browsers ask before a public page calls 127.0.0.1
            }
            if (HttpMethods.IsOptions(http.Request.Method)) { http.Response.StatusCode = StatusCodes.Status204NoContent; return; }
            await next();
        });
        app.MapGet("/whoami", () => Results.Json(new
        {
            agentId = settings.AgentId,
            label = settings.Label.Length > 0 ? settings.Label : Environment.MachineName,
            version = AgentConnection.Version,
        }));
        // The web app keeps full pictures in the application's folder on this PC (application uploads and
        // split pieces; Print's prepared pictures):
        // POST /save?folder=2026-12-09_PRT_3f2a9c1d&file=card1-front   (body: JPEG, PNG, WebP or PDF) -> { path }
        // POST /delete?folder=...&file=...
        // Only inside the images folder; only the server's own page may call it (see the origin check above).
        app.MapPost("/save", async (HttpContext http) =>
        {
            if (!TryTarget(settings, http, out var dir, out var stem)) return Results.BadRequest(new { error = "Bad folder or file name." });
            using var memory = new MemoryStream();
            await http.Request.Body.CopyToAsync(memory);
            if (memory.Length == 0 || memory.Length > 40 * 1024 * 1024) return Results.BadRequest(new { error = "The picture is empty or too large." });
            var bytes = memory.ToArray();
            var ext = bytes switch
            {
                [0xFF, 0xD8, ..] => ".jpg",
                [0x25, 0x50, 0x44, 0x46, ..] => ".pdf",
                [0x52, 0x49, 0x46, 0x46, ..] => ".webp",
                _ => ".png",
            };
            Directory.CreateDirectory(dir);
            foreach (var old in Kept) File.Delete(Path.Combine(dir, stem + old));   // a picture is one file
            var path = Path.GetFullPath(Path.Combine(dir, stem + ext));
            await File.WriteAllBytesAsync(path, bytes);
            return Results.Json(new { path });
        });
        app.MapPost("/delete", (HttpContext http) =>
        {
            if (!TryTarget(settings, http, out var dir, out var stem)) return Results.BadRequest(new { error = "Bad folder or file name." });
            foreach (var ext in Kept) File.Delete(Path.Combine(dir, stem + ext));
            return Results.Ok();
        });
        // Is there a folder with this name in the images folder, and how many files are in it? GET /exists?folder=name
        app.MapGet("/exists", (HttpContext http) =>
        {
            var name = SafeFolder(http.Request.Query["folder"].ToString());
            var root = Path.GetFullPath(settings.Folder);
            var dir = Path.GetFullPath(Path.Combine(root, name));
            if (name.Length == 0 || !dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "Bad folder name." });
            var exists = Directory.Exists(dir);
            return Results.Json(new { exists, files = exists ? Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length : 0 });
        });

        // Renaming an application's folder: the folder itself is renamed (its pictures stay in it), no new one is made.
        // POST /rename?from=old&to=new[&replace=true] -> { result: "moved" | "missing" } or 409 when the new name is already a folder.
        app.MapPost("/rename", (HttpContext http) =>
        {
            var from = SafeFolder(http.Request.Query["from"].ToString());
            var to = SafeFolder(http.Request.Query["to"].ToString());
            if (from.Length == 0 || to.Length == 0) return Results.BadRequest(new { error = "Bad folder name." });
            var root = Path.GetFullPath(settings.Folder);
            var source = Path.GetFullPath(Path.Combine(root, from));
            var target = Path.GetFullPath(Path.Combine(root, to));
            if (!source.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Bad folder name." });
            if (!Directory.Exists(source)) return Results.Json(new { result = "missing" });
            var sameFolder = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
            if (!sameFolder && Directory.Exists(target))
            {
                // replace=true: the operator chose to replace the folder that is there (asked in the app first).
                if (http.Request.Query["replace"] != "true")
                    return Results.Json(new { error = "A folder with that name already exists on this PC." }, statusCode: StatusCodes.Status409Conflict);
                try { Directory.Delete(target, recursive: true); }
                catch (IOException e) { return Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status409Conflict); }
            }
            try { Directory.Move(source, target); }
            catch (IOException e) { return Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status409Conflict); }   // e.g. open in Explorer
            return Results.Json(new { result = "moved" });
        });
        return app;
    }

    private static readonly string[] Kept = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".pdf"];

    private static string SafeName(string name) => string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// A folder name the operator typed (Print): letters of any language, digits, spaces, - and _ (the same rule as the server's).
    private static string SafeFolder(string name) =>
        string.Concat(name.Trim().Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or ' ' ? c : '_')).Trim();

    /// The application's folder inside the images folder, and the picture's file name (no extension).
    private static bool TryTarget(AgentSettings settings, HttpContext http, out string dir, out string stem)
    {
        var folder = SafeFolder(http.Request.Query["folder"].ToString());
        stem = SafeName(http.Request.Query["file"].ToString());
        dir = Path.Combine(settings.Folder, folder);
        return folder.Length > 0 && stem.Length > 0 && Path.GetFullPath(dir).StartsWith(Path.GetFullPath(settings.Folder), StringComparison.OrdinalIgnoreCase);
    }

    /// The server's own web origin; or any localhost page while the server itself is on localhost (development).
    public static bool IsAllowedOrigin(string origin, string serverUrl)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var o) || !Uri.TryCreate(serverUrl, UriKind.Absolute, out var s)) return false;
        if (o.Scheme == s.Scheme && string.Equals(o.Host, s.Host, StringComparison.OrdinalIgnoreCase) && o.Port == s.Port) return true;
        return s.IsLoopback && o.IsLoopback;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
