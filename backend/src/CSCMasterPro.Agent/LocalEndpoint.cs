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
                http.Response.Headers["Access-Control-Allow-Methods"] = "GET, OPTIONS";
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
        return app;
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
