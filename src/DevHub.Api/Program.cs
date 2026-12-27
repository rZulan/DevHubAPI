using DevHub.Api.OpenApi;
using DevHub.Api.Errors;
using DevHub.Application;
using DevHub.Application.Connections;
using DevHub.Infrastructure;
using DevHub.Api.Realtime;
using Scalar.AspNetCore;
using Microsoft.AspNetCore.HttpOverrides;
using DevHub.Api.Security;
using Microsoft.AspNetCore.SignalR;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRequestSecurity(builder.Configuration);
builder.Services.AddHttpClient("mobile-oauth", client => client.Timeout = TimeSpan.FromSeconds(6))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<MobileGoogleSignIn>();
builder.Services.AddSingleton<MobileGitHubSignIn>();
var platformAdmin = new PlatformAdminAccess(builder.Configuration);
builder.Services.AddSingleton(platformAdmin);
builder.Services.AddAuthorization(options => options.AddPolicy(PlatformAdminAccess.Policy, platformAdmin.ConfigurePolicy));
builder.WebHost.ConfigureKestrel(options =>
{
    options.AddServerHeader = false;
    options.Limits.MaxRequestBodySize = 28 * 1024 * 1024;
    options.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
    options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(15);
    options.Limits.MaxConcurrentUpgradedConnections = 200;
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Trust the default loopback proxies only (the local Nginx server).
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});

builder.Services
    .AddControllers()
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
            ApiProblemDetails.CreateModelValidationResult(
                context.ModelState,
                context.HttpContext);
    });

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
        ApiProblemDetails.Standardize(
            context.ProblemDetails,
            context.HttpContext,
            $"Http.{context.ProblemDetails.Status ?? StatusCodes.Status500InternalServerError}");
});

builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    options.MaximumReceiveMessageSize = 32 * 1024;
    options.MaximumParallelInvocationsPerClient = 1;
    options.AddFilter<RealtimeAbuseFilter>();
});
builder.Services.AddSingleton<Microsoft.AspNetCore.SignalR.IUserIdProvider, ChatUserIdProvider>();
builder.Services.AddSingleton<WorkshopRealtimeDatabase>();
builder.Services.AddSingleton<SqlWorkshopPresence>();
builder.Services.AddSingleton<SqlWorkshopLifetimeManager>();
builder.Services.AddSingleton<HubLifetimeManager<WorkshopHub>>(sp => sp.GetRequiredService<SqlWorkshopLifetimeManager>());
builder.Services.AddSingleton<WorkshopPresenceTracker>();
builder.Services.AddSingleton<IdeasSelectionTracker>();
builder.Services.AddSingleton<WorkshopSubscriptions>();
builder.Services.AddScoped<WorkshopRealtime>();
builder.Services.AddHostedService<WorkshopPresenceCleanup>();
builder.Services.AddHostedService<WorkshopRealtimeReceiver>();

builder.Services.AddOpenApi(options =>
{
    options.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_2;
    options.AddDocumentTransformer<ApiDocumentMetadataTransformer>();
    options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
});

var allowedOrigins = builder.Configuration
    .GetSection("Frontend:AllowedOrigins")
    .Get<string[]>() ?? ["http://localhost:5173"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials());
});

builder.Services
    .AddApplication()
    .AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<IConnectionChangeNotifier, ConnectionChangeNotifier>();

var app = builder.Build();

app.UseForwardedHeaders();

app.UseExceptionHandler(new ExceptionHandlerOptions {StatusCodeSelector = RequestSecurity.ExceptionStatusCode});
app.UseStatusCodePages(async context =>
{
    var problemDetailsService =
        context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();

    await problemDetailsService.WriteAsync(new ProblemDetailsContext
    {
        HttpContext = context.HttpContext,
        ProblemDetails = ApiProblemDetails.CreateStatusCodeProblem(
            context.HttpContext.Response.StatusCode,
            context.HttpContext)
    });
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.UseHttpsRedirection();

app.UseCors("Frontend");
app.UseMiddleware<BrowserRequestSecurityMiddleware>();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapHub<WorkshopHub>("/hubs/workshop", options =>
{
    options.EnableAuthenticationRefresh = true;
    options.CloseOnAuthenticationExpiration = true;
});
app.MapHub<ChatHub>("/hubs/chat", options =>
{
    options.EnableAuthenticationRefresh = true;
    options.CloseOnAuthenticationExpiration = true;
});

app.Run();
