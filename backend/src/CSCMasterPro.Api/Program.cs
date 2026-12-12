using System.Text;
using CSCMasterPro.Api.Agents;
using CSCMasterPro.Api.Endpoints;
using CSCMasterPro.Api.Setup;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure;
using CSCMasterPro.Infrastructure.Agents;
using CSCMasterPro.Infrastructure.Applications;
using CSCMasterPro.Infrastructure.Customers;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Rexl;
using CSCMasterPro.Infrastructure.Robots;
using CSCMasterPro.Infrastructure.Security;
using CSCMasterPro.Infrastructure.Services;
using CSCMasterPro.Infrastructure.Settings;
using CSCMasterPro.Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);

// The API runs on the shop PC; only this machine (app + extension) talks to it.
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://localhost:5080");

// Enums travel as names ("AadhaarQr", "PanCard"), not numbers, so the app and the
// extension do not depend on enum order.
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

builder.Services.AddDbContext<CscDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default")
        ?? throw new InvalidOperationException("Missing ConnectionStrings:Default.")));

// Storage and encryption keys: {Storage:Root}/documents and {Storage:Root}/keys.
var storage = builder.Configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
storage.Root = Path.GetFullPath(storage.Root, builder.Environment.ContentRootPath);
builder.Services.AddSingleton(storage);
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("CSCMasterPro")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(storage.Root, "keys")));
if (OperatingSystem.IsWindows()) dataProtection.ProtectKeysWithDpapi(protectToLocalMachine: true);

var ocrOptions = builder.Configuration.GetSection("Ocr").Get<OcrOptions>() ?? new OcrOptions();
ocrOptions.TessdataPath = Path.GetFullPath(ocrOptions.TessdataPath, builder.Environment.ContentRootPath);
builder.Services.AddSingleton(ocrOptions);
builder.Services.AddSingleton<IOcrEngine, TesseractOcrEngine>();

builder.Services.AddSingleton(_ => new AadhaarSecureQrDecoder(LoadUidaiCertificate(builder.Configuration)));
builder.Services.AddSingleton<SecureStore>();
builder.Services.AddSingleton<JwtTokenGenerator>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<DocumentIntakeService>();
builder.Services.AddScoped<CustomerService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<ServiceContentService>();
builder.Services.AddScoped<FirstStartService>();
builder.Services.AddScoped<ServiceSetupTransferService>();
builder.Services.AddScoped<ServiceAvailabilityService>();
builder.Services.AddScoped<AadhaarDisplay>();
builder.Services.AddScoped<ApplicationService>();
builder.Services.AddScoped<CanStepService>();
builder.Services.AddScoped<ServiceFormService>();
builder.Services.AddScoped<PortalDocumentService>();
builder.Services.AddScoped<ScanPageService>();
builder.Services.AddHttpClient<CSCMasterPro.Infrastructure.Typing.TamilTypingService>();

// Shop Agent: a tray program on the shop PC that connects out to /hubs/agent. It keeps the
// application images on the shop PC and reads them there; only paths and details come here.
// 16 MB: the robot's answers carry the CAPTCHA picture, e-Sevai screenshots and the payment receipt picture.
builder.Services.AddSignalR(o => o.MaximumReceiveMessageSize = 16 * 1024 * 1024);
builder.Services.AddSingleton<AgentConnections>();
builder.Services.AddScoped<CurrentAgent>();   // the agent on the operator's own PC (header X-Agent-Id)
builder.Services.AddScoped<IShopAgent, ShopAgentGateway>();
builder.Services.AddScoped<AgentKeys>();
// The Shop Agent installer offered on Config > Storage (folder relative to the API's own folder).
var agentInstaller = builder.Configuration.GetSection("Agent:Installer").Get<AgentInstallerOptions>() ?? new AgentInstallerOptions();
agentInstaller.Folder = Path.GetFullPath(agentInstaller.Folder, builder.Environment.ContentRootPath);
builder.Services.AddSingleton(agentInstaller);
builder.Services.AddSingleton<AgentInstaller>();
builder.Services.AddSingleton<AgentInstallerTickets>();

// Portal robot: it drives Edge, so it runs inside the Shop Agent on the shop PC, not here (docs/shop-agent.md).
// This server sends each step over the agent's connection (HubRobotTransport) and keeps all decisions.
// Robot:InProcess = true (development on one PC, no agent running): the robot runs inside this API instead.
builder.Services.AddScoped<IPortalRobot, AgentPortalRobot>();
if (builder.Configuration.GetValue<bool>("Robot:InProcess"))
{
    var robotOptions = builder.Configuration.GetSection("Robot").Get<PortalRobotOptions>() ?? new PortalRobotOptions();
    robotOptions.ProfileDir = Path.Combine(storage.Root, "robot-profile");
    robotOptions.ModeFile = Path.Combine(storage.Root, "robot-mode.txt");
    builder.Services.AddSingleton(robotOptions);
    builder.Services.AddSingleton(sp => new PortalRobotService(sp.GetRequiredService<IServiceScopeFactory>(), robotOptions,
        sp.GetRequiredService<ILogger<PortalRobotService>>()));
    builder.Services.AddSingleton(sp => new RobotCommandHost(sp.GetRequiredService<PortalRobotService>(),
        new RobotHostOptions { TempDir = () => Path.Combine(storage.Root, "tmp"), PreviewInline = true }));
    builder.Services.AddSingleton<IRobotTransport, InProcessRobotTransport>();
}
else
    builder.Services.AddScoped<IRobotTransport, HubRobotTransport>();
builder.Services.AddSingleton<IRexlBridge, FakeRexlBridge>();
builder.Services.AddHostedService<RetentionWorker>();
builder.Services.AddHostedService<ShopCopyWorker>();   // uploads not yet on a shop PC are sent to one

var jwtKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
// A server must have its own key (Jwt__Key, docs/deploy-vps.md), never the placeholder from appsettings.json.
if (!builder.Environment.IsDevelopment() && (jwtKey.StartsWith("REPLACE_") || jwtKey.Length < 32))
    throw new InvalidOperationException("Set Jwt:Key (Jwt__Key) to a random secret of at least 32 characters.");
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = false,
        ValidateAudience = false,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey)),
        ClockSkew = TimeSpan.Zero,
    });
builder.Services.AddAuthorization();

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .SetIsOriginAllowed(origin =>
        origin.StartsWith("chrome-extension://") ||
        Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback)
    .AllowAnyHeader()
    .AllowAnyMethod()));

// Setup commands print their result on standard output (export-services can write JSON there);
// their logs go to standard error.
if (AdminCommands.IsCommand(args) || ServiceCommands.IsCommand(args))
    builder.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(
        o => o.LogToStandardErrorThreshold = LogLevel.Trace);

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CscDbContext>();
    await db.Database.MigrateAsync();

    // Aadhaar lookup codes for rows saved before search by Aadhaar existed.
    await scope.ServiceProvider.GetRequiredService<AadhaarDisplay>().FillLookupCodesAsync(CancellationToken.None);

    // Plain copies in the application folders for uploads made before they were kept.
    await scope.ServiceProvider.GetRequiredService<ApplicationService>().CopyMissingToFoldersAsync(CancellationToken.None);

    // Reference data: the starting question/document drafts into the tables (once per service).
    var firstStart = scope.ServiceProvider.GetRequiredService<FirstStartService>();
    await firstStart.SeedReferenceDataAsync(CancellationToken.None);

    // Server setup commands (docs/deploy-vps.md): `create-admin`, `admin-status`,
    // `export-services`, `import-services`. They run
    // against the database and exit; the web server is not started.
    if (AdminCommands.IsCommand(args))
        return await AdminCommands.RunAsync(args, firstStart, app.Configuration);
    if (ServiceCommands.IsCommand(args))
        return await ServiceCommands.RunAsync(args, scope.ServiceProvider.GetRequiredService<ServiceSetupTransferService>());

    // A brand new database gets one admin login, from SeedAdmin:Phone/Password. There is no
    // password in the repository: on a server it is typed with `create-admin` (or given once
    // as SeedAdmin__Password); only a development PC falls back to Admin@123.
    if (!await firstStart.HasUsersAsync(CancellationToken.None))
    {
        var password = app.Configuration["SeedAdmin:Password"];
        if (string.IsNullOrEmpty(password) && app.Environment.IsDevelopment()) password = "Admin@123";
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FirstStart");
        if (string.IsNullOrEmpty(password))
            log.LogWarning("No login exists yet. Create the admin with: dotnet CSCMasterPro.Api.dll create-admin");
        else
        {
            var created = await firstStart.CreateFirstAdminAsync(
                app.Configuration["SeedAdmin:Phone"] ?? FirstStartService.DefaultAdminPhone, password, CancellationToken.None);
            if (created.Status == CSCMasterPro.Domain.Common.ResultStatus.Success)
                log.LogInformation("Created the admin login {Phone}.", created.Value!.Phone);
            else
                log.LogError("The admin login was not created: {Error}", AdminCommands.Describe(created));
        }
    }
}

// The robot cannot be reached (no Shop Agent, no Edge, no answer): the app shows the reason (HTTP 409).
app.Use(async (http, next) =>
{
    try { await next(); }
    catch (RobotUnavailableException ex) when (!http.Response.HasStarted)
    {
        http.Response.StatusCode = StatusCodes.Status409Conflict;
        await http.Response.WriteAsJsonAsync(new { error = ex.Message });
    }
});
app.UseCors();
// Which Shop Agent this request is for: the one on the operator's own PC, named by the web app (it asks the agent
// at http://127.0.0.1:47821/whoami). Without it no agent is addressed: never "any online agent".
app.Use(async (http, next) =>
{
    if (Guid.TryParse(http.Request.Headers["X-Agent-Id"].ToString(), out var agentId))
        http.RequestServices.GetRequiredService<CurrentAgent>().Id = agentId;
    await next();
});
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
// Opening the API's address in a browser shows that it runs (the app itself is on its own address).
app.MapGet("/", () => Results.Text("CSCMasterPro API is running. Open the CSCMasterPro app (http://localhost:8080) to work."));
app.MapAuthEndpoints();
app.MapDocumentEndpoints();
app.MapCustomerEndpoints();
app.MapSettingsEndpoints();
app.MapServiceEndpoints();
app.MapApplicationEndpoints();
app.MapPortalEndpoints();
app.MapAgentEndpoints();
app.MapTypingEndpoints();
app.MapHub<AgentHub>("/hubs/agent");

app.Run();
return 0;

// UIDAI's public certificate for the secure QR signature (download from uidai.gov.in
// and set Aadhaar:QrCertificatePath). Without it the QR is read but not verified.
static System.Security.Cryptography.X509Certificates.X509Certificate2? LoadUidaiCertificate(IConfiguration config)
{
    var path = config["Aadhaar:QrCertificatePath"];
    return string.IsNullOrEmpty(path) || !File.Exists(path)
        ? null
        : System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(path);
}

public partial class Program;
