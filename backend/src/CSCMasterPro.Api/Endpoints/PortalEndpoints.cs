using CSCMasterPro.Infrastructure.Robots;

namespace CSCMasterPro.Api.Endpoints;

/// The portal robot. It runs in the Shop Agent on the shop PC (a hidden or visible Edge window there);
/// this server only sends it steps (IPortalRobot). The operator sees the CAPTCHA picture in our app and
/// types it there. The CAPTCHA and e-Sevai screenshots are the only pictures the robot sends here.
public static class PortalEndpoints
{
    public record CaptchaRequest(string Text);
    public record RecordClickRequest(string Selector);
    public record RecordTypeRequest(string Selector, string Text);
    public record OpenServiceRequest(string ServiceKey);
    public record RobotModeDto(bool Hidden);

    public static void MapPortalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/portals").RequireAuthorization();

        // Hidden browser (default) or a visible window for testing; used from the next login.
        group.MapGet("/robot-mode", async (IPortalRobot robot, CancellationToken ct) => Results.Ok(new RobotModeDto(await robot.GetHiddenAsync(ct))));
        group.MapPut("/robot-mode", async (RobotModeDto r, IPortalRobot robot, CancellationToken ct) =>
            Results.Ok(new RobotModeDto(await robot.SetHiddenAsync(r.Hidden, ct))));

        // Opens the login page, types the saved user ID and password, takes the CAPTCHA picture.
        // fresh=true: "Log in again": the robot's window is closed and the login starts over.
        group.MapPost("/{portalKey}/login", async (string portalKey, bool? fresh, HttpContext http, IPortalRobot robot, CancellationToken ct) =>
            (await robot.StartLoginAsync(portalKey, http.User.UserId(), ct, fresh == true)).ToHttpResult());

        group.MapGet("/{portalKey}/session", async (string portalKey, IPortalRobot robot, CancellationToken ct) =>
            Results.Ok(await robot.StatusAsync(portalKey, ct)));

        group.MapGet("/{portalKey}/captcha", async (string portalKey, HttpContext http, IPortalRobot robot, CancellationToken ct) =>
        {
            var image = await robot.CaptchaImageAsync(portalKey, ct);
            if (image is null) return Results.NotFound(new { error = "No CAPTCHA waiting." });
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(image, "image/png");
        });

        // The operator typed the CAPTCHA: the robot puts it in and presses Login.
        group.MapPost("/{portalKey}/captcha", async (string portalKey, CaptchaRequest r, IPortalRobot robot, CancellationToken ct) =>
            (await robot.SubmitCaptchaAsync(portalKey, r.Text, ct)).ToHttpResult());

        group.MapPost("/{portalKey}/captcha/new", async (string portalKey, IPortalRobot robot, CancellationToken ct) =>
            (await robot.NewCaptchaAsync(portalKey, ct)).ToHttpResult());

        // Fallbacks for anything unexpected: a picture of the hidden page, or a visible window.
        group.MapGet("/{portalKey}/screen", async (string portalKey, HttpContext http, IPortalRobot robot, CancellationToken ct) =>
        {
            var image = await robot.ScreenAsync(portalKey, ct);
            if (image is null) return Results.NotFound(new { error = "The robot browser is not open." });
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(image, "image/png");
        });

        // Record helper (admin): buttons, links and fields on the robot's current page.
        group.MapGet("/{portalKey}/outline", async (string portalKey, IPortalRobot robot, CancellationToken ct) =>
            await robot.OutlineAsync(portalKey, ct) is { } outline
                ? Results.Ok(outline)
                : Results.NotFound(new { error = "The robot browser is not open." }))
            .RequireAuthorization(p => p.RequireRole("Admin"));

        group.MapPost("/{portalKey}/record/click", async (string portalKey, RecordClickRequest r, IPortalRobot robot, CancellationToken ct) =>
            (await robot.RecordClickAsync(portalKey, r.Selector, ct)).ToHttpResult())
            .RequireAuthorization(p => p.RequireRole("Admin"));

        // Record the fields of the form on the robot's current page (for new field maps).
        group.MapPost("/{portalKey}/record/form", async (string portalKey, IPortalRobot robot, CancellationToken ct) =>
            (await robot.RecordCurrentFormAsync(portalKey, ct)).ToHttpResult())
            .RequireAuthorization(p => p.RequireRole("Admin"));

        group.MapPost("/{portalKey}/record/type", async (string portalKey, RecordTypeRequest r, IPortalRobot robot, CancellationToken ct) =>
            (await robot.RecordTypeAsync(portalKey, r.Selector, r.Text, ct)).ToHttpResult())
            .RequireAuthorization(p => p.RequireRole("Admin"));

        // After login: open the application's service form (blank; nothing filled or submitted).
        group.MapPost("/{portalKey}/open-service", async (string portalKey, OpenServiceRequest r, IPortalRobot robot, CancellationToken ct) =>
            CSCMasterPro.Infrastructure.Services.ServiceCatalog.Find(r.ServiceKey) is { } s
                ? (await robot.OpenServiceAsync(portalKey, s.Code, s.Name, ct)).ToHttpResult()
                : Results.NotFound(new { error = "Service not found." }));

        group.MapPost("/{portalKey}/show", async (string portalKey, IPortalRobot robot, CancellationToken ct) =>
            (await robot.ShowBrowserAsync(portalKey, ct)).ToHttpResult());
    }
}
