using System.Text.Json;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Infrastructure.Robots;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;

namespace CSCMasterPro.Tests;

/// The robot protocol: the server's AgentPortalRobot talks to the agent's RobotCommandHost in JSON
/// (here through the in-process transport; no browser is started by these tests).
public class RobotProtocolTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cscpro-protocol", Guid.NewGuid().ToString("N"));
    private PortalRobotService _service = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        _service = new PortalRobotService(null,
            new PortalRobotOptions { ProfileDir = Path.Combine(_dir, "profile"), ModeFile = Path.Combine(_dir, "mode.txt") },
            NullLogger<PortalRobotService>.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _service.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private (AgentPortalRobot Robot, RobotCommandHost Host) Make(RobotHostOptions? options = null)
    {
        options ??= new RobotHostOptions();
        options.TempDir = () => Path.Combine(_dir, "tmp");
        var host = new RobotCommandHost(_service, options);
        return (new AgentPortalRobot(new InProcessRobotTransport(host), new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>()), host);
    }

    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(600, 400);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(SKColors.LightGray);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, 90).ToArray();
    }

    [Fact]
    public async Task Mode_and_status_round_trip_through_the_agent()
    {
        var (robot, _) = Make();
        Assert.True(await robot.GetHiddenAsync(default));          // hidden by default
        Assert.False(await robot.SetHiddenAsync(false, default));  // a visible window, kept per PC
        Assert.Equal("visible", File.ReadAllText(Path.Combine(_dir, "mode.txt")).Trim());
        var status = await robot.StatusAsync("tn.esevai", default);
        Assert.Equal(RobotState.NotStarted, status.State);
        Assert.Null(await robot.CaptchaImageAsync("tn.esevai", default));
        Assert.Null(await robot.LastCanResultAsync(default));
    }

    [Fact]
    public async Task Steps_that_need_a_page_say_so_instead_of_failing()
    {
        var (robot, _) = Make();
        var result = await robot.SubmitCaptchaAsync("tn.esevai", "ABCD", default);
        Assert.Equal(ResultStatus.Conflict, result.Status);           // OperationResult survives the JSON trip
        Assert.Contains("login", result.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ResultStatus.ValidationFailed,
            (await robot.SubmitCaptchaAsync("tn.esevai", " ", default)).Status);
        Assert.Equal("none", await robot.CanPlaceAsync("nope", default));
    }

    [Fact]
    public async Task No_browser_on_the_shop_PC_is_reported_before_the_password_is_read()
    {
        var (robot, host) = Make(new RobotHostOptions { BrowserAvailable = () => false });
        Assert.False(host.Info.HasBrowser);
        var login = await robot.StartLoginAsync("tn.esevai", Guid.NewGuid(), default);   // no SettingsService is registered: it must not be asked
        Assert.Equal(ResultStatus.Conflict, login.Status);
        Assert.Contains("Microsoft Edge is not installed", login.Error);
    }

    [Fact]
    public async Task An_agent_that_cannot_be_reached_gives_a_reason_the_app_can_show()
    {
        var robot = new AgentPortalRobot(new Unreachable(), new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
        var result = await robot.RegisterCanAsync("tn.esevai", default);
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains("not connected", result.Error);
        var status = await robot.StatusAsync("tn.esevai", default);
        Assert.Equal(RobotState.NotStarted, status.State);
        Assert.Contains("not connected", status.Message);
        await Assert.ThrowsAsync<RobotUnavailableException>(() => robot.CanPlaceAsync("tn.esevai", default));   // the API turns this into a 409
    }

    private sealed class Unreachable : IRobotTransport
    {
        public Task<RobotReply> SendAsync(RobotCommand command, TimeSpan timeout, CancellationToken ct) =>
            throw new RobotUnavailableException("The Shop Agent is not connected.");
    }

    [Fact]
    public async Task An_unknown_step_is_refused_by_an_older_agent()
    {
        var (_, host) = Make();
        var reply = await host.ExecuteAsync(new RobotCommand("future.step", "{}"), default);
        Assert.Contains("update the agent", reply.Error);
    }

    [Fact]
    public async Task Upload_reads_only_files_the_agent_keeps_and_reports_a_missing_one()
    {
        var kept = Path.Combine(_dir, "images");
        Directory.CreateDirectory(kept);
        var outside = Path.Combine(_dir, "secret.jpg");
        await File.WriteAllBytesAsync(outside, Picture());
        var (robot, _) = Make(new RobotHostOptions { PathAllowed = p => p.StartsWith(kept, StringComparison.OrdinalIgnoreCase) });

        var missing = await robot.UploadDocumentAsync("Aadhaar", "1", [new RobotFile(Path.Combine(kept, "none.jpg"), null, "none.jpg")], null, default);
        Assert.Equal("Aadhaar: the file is missing on this PC.", missing.Error);
        var notAllowed = await robot.UploadDocumentAsync("Aadhaar", "1", [new RobotFile(outside, null, "secret.jpg")], null, default);
        Assert.Equal("Aadhaar: the file is missing on this PC.", notAllowed.Error);
    }

    [Fact]
    public async Task A_checked_picture_made_from_the_agents_own_image_stays_on_the_shop_PC()
    {
        var path = Path.Combine(_dir, "front.jpg");
        await File.WriteAllBytesAsync(path, Picture());
        var (robot, _) = Make();

        var own = await robot.PreviewDocumentAsync([new RobotFile(path, null, "front.jpg")], "Any Address Proof", null, false, default);
        Assert.Equal(ResultStatus.Success, own.Status);
        Assert.Null(own.Value!.Content);                       // nothing but a path comes back
        Assert.True(File.Exists(own.Value.Path));
        Assert.Equal("image/jpeg", own.Value.ContentType);

        var server = await robot.PreviewDocumentAsync([new RobotFile(null, Picture(), "front.jpg")], "Any Address Proof", null, false, default);
        Assert.NotNull(server.Value!.Content);                 // a copy the server keeps itself is sent back as before
        Assert.Null(server.Value.Path);
    }

    [Fact]
    public async Task Preview_in_development_on_one_PC_returns_the_picture()
    {
        var path = Path.Combine(_dir, "front.jpg");
        await File.WriteAllBytesAsync(path, Picture());
        var (robot, _) = Make(new RobotHostOptions { PreviewInline = true });
        var r = await robot.PreviewDocumentAsync([new RobotFile(path, null, "front.jpg")], null, null, true, default);
        Assert.NotNull(r.Value!.Content);
    }

    [Fact]
    public void Tuples_and_enums_survive_the_JSON_trip()
    {
        var paid = OperationResult<(string Message, byte[] Receipt)>.Success(("Paid.", [1, 2, 3]));
        var back = JsonSerializer.Deserialize<OperationResult<(string Message, byte[] Receipt)>>(
            JsonSerializer.Serialize(paid, RobotJson.Options), RobotJson.Options)!;
        Assert.Equal("Paid.", back.Value.Message);
        Assert.Equal(new byte[] { 1, 2, 3 }, back.Value.Receipt);

        var status = new RobotStatus("tn.esevai", RobotState.WaitingForCaptcha, "Type it.", DateTimeOffset.UtcNow, 3, true);
        var s = JsonSerializer.Deserialize<RobotStatus>(JsonSerializer.Serialize(status, RobotJson.Options), RobotJson.Options)!;
        Assert.Equal(RobotState.WaitingForCaptcha, s.State);
        Assert.Equal(3, s.CaptchaVersion);
    }

    [Fact]
    public void A_form_map_travels_whole()
    {
        var map = PortalFormMaps.ServiceForms.Values.First();
        var back = JsonSerializer.Deserialize<PortalFormMap>(JsonSerializer.Serialize(map, RobotJson.Options), RobotJson.Options)!;
        Assert.Equal(map.Key, back.Key);
        Assert.Equal(map.Fields.Count, back.Fields.Count);
        Assert.Equal(map.Fields.Select(f => f.Guess), back.Fields.Select(f => f.Guess));
    }
}
