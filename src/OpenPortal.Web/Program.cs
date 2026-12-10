using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Domain.Applications;
using OpenPortal.Access.Infrastructure.DependencyInjection;
using OpenPortal.Audit.Application.Abstractions;
using OpenPortal.Audit.Infrastructure.DependencyInjection;
using OpenPortal.Identity.Application.Abstractions;
using OpenPortal.Identity.Infrastructure.Configuration;
using OpenPortal.Identity.Infrastructure.DependencyInjection;
using OpenPortal.Notifications.Application.Abstractions;
using OpenPortal.Notifications.Infrastructure.DependencyInjection;
using OpenPortal.Web;
using OpenPortal.Web.Auditing;
using OpenPortal.Web.Authentication;
using OpenPortal.Web.Organizations;
using OpenPortal.Web.Authorization;
using OpenPortal.Web.Email;
using OpenPortal.Web.Geo;
using OpenPortal.Web.Health;
using OpenPortal.Web.Infrastructure;
using OpenPortal.Web.Localization;
using OpenPortal.Web.Middleware;
using OpenPortal.Web.Notifications;
using OpenPortal.Web.Observability;
using OpenPortal.Web.Scale;
using OpenPortal.Web.Webhooks;
using OpenPortal.Web.Oidc;
using OpenPortal.Web.Persistence;
using OpenPortal.Web.Privacy;
using OpenPortal.Web.Security;
using OpenPortal.Web.Users;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

// Traces, metrics and logs over OTLP, when an endpoint is configured (Observability:OtlpEndpoint).
builder.AddOpenPortalObservability();

// ---------------------------------------------------------------------------
// Database provider selection.
//
// The provider and connection string are read and validated here, because this is the only place allowed
// to know which engine is in use. Both module contexts are registered through the selector, so nothing
// downstream depends on the choice.
// ---------------------------------------------------------------------------
builder.Services.AddOptions<DatabaseOptions>()
    .Bind(builder.Configuration.GetSection(DatabaseOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.ConnectionString),
        $"Database:{nameof(DatabaseOptions.ConnectionString)} must be configured.")
    .ValidateOnStart();

var database = new DatabaseOptions
{
    Provider = Enum.TryParse<DatabaseProvider>(
        builder.Configuration[$"{DatabaseOptions.SectionName}:Provider"],
        ignoreCase: true,
        out var parsed)
        ? parsed
        : DatabaseProvider.Sqlite,
    ConnectionString = builder.Configuration.GetConnectionString("OpenPortal")
        ?? builder.Configuration[$"{DatabaseOptions.SectionName}:ConnectionString"]
        ?? string.Empty,
    MigrateOnStartup = builder.Configuration.GetValue(
        $"{DatabaseOptions.SectionName}:MigrateOnStartup",
        builder.Environment.IsDevelopment()),
};

if (string.IsNullOrWhiteSpace(database.ConnectionString))
{
    throw new InvalidOperationException(
        "No database connection string is configured. Set ConnectionStrings:OpenPortal or "
        + $"{DatabaseOptions.SectionName}:ConnectionString.");
}

builder.Services.Configure<DatabaseOptions>(options =>
{
    options.Provider = database.Provider;
    options.ConnectionString = database.ConnectionString;
    options.MigrateOnStartup = database.MigrateOnStartup;
});

builder.Services.AddOptions<BootstrapAdminOptions>()
    .Bind(builder.Configuration.GetSection(BootstrapAdminOptions.SectionName));

// Languages, request culture and the resource-based message catalog. Registered before the modules
// because the Identity module validates a saved language against ILanguageCatalog.
builder.Services.AddOpenPortalLocalization(builder.Configuration);

// ---------------------------------------------------------------------------
// Modules.
//
// Each module registers its own services. The host supplies only what belongs to the host: the
// database provider, the current-user adapter, and the answers to "may this caller do this", which come
// from the caller's portal pages (Authorization/PortalPages.cs).
// ---------------------------------------------------------------------------
builder.Services.AddSingleton<ICurrentUser, HttpContextCurrentUser>();
builder.Services.AddScoped<IUserAdministrationAuthorization, UserAdministrationAuthorization>();
builder.Services.AddScoped<IOrganizationInvitationAuthorization, OrganizationInvitationAuthorization>();
builder.Services.AddScoped<IInvitationAcceptance, InvitationAcceptance>();

// Organization domains are verified through their DNS (a TXT record), read over DNS-over-HTTPS.
builder.Services.AddOpenPortalOrganizations(builder.Configuration);
builder.Services.AddScoped<IUserPageSource, PortalUserPageSource>();

// Account email (invitations, address confirmation, approvals): delivery is the host's (SMTP or a pickup folder),
// the texts come from the resource files.
builder.Services.AddOpenPortalEmail(builder.Configuration);
builder.Services.AddScoped<HostAccountMessaging>();
builder.Services.AddScoped<IAccountMessaging>(provider => provider.GetRequiredService<HostAccountMessaging>());
builder.Services.AddScoped<MailTester>();
builder.Services.AddScoped<OpenPortal.Web.Operations.SystemStatus>();
builder.Services.AddScoped<OpenPortal.Web.Operations.OperationalJobs>();
builder.Services.AddSingleton<OpenPortal.SharedKernel.Jobs.IJobRegistry, OpenPortal.Web.Operations.PersistedJobRegistry>();

builder.Services.AddIdentityModule(
    builder.Configuration,
    options => DatabaseProviderSelector.Configure(options, database.Provider, database.ConnectionString));

// The notification bell polls and streams on its own: those requests do not keep an idle session alive.
builder.Services.Configure<SessionStoreOptions>(options =>
    options.IsBackgroundRequest = context =>
        context.Request.Path.StartsWithSegments("/api/notifications/count", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/api/notifications/stream", StringComparison.OrdinalIgnoreCase)
        || context.Request.Headers.ContainsKey("X-Background-Request"));

// Access: which applications sign in through the portal and who may open them. The host answers "is this
// caller an administrator" and supplies user names from Identity, so the two modules stay unaware of each
// other.
builder.Services.AddScoped<IAccessAdminAuthorization, AccessAdminAuthorization>();
builder.Services.AddScoped<IApplicationApiCaller, HttpApplicationApiCaller>();
builder.Services.AddScoped<IAccessCaller, HttpAccessCaller>();
builder.Services.AddScoped<IUserDirectory, IdentityUserDirectory>();
builder.Services.AddSingleton<IPortalPageCatalog, PortalPageCatalog>();

builder.Services.AddAccessModule(
    builder.Configuration,
    options => DatabaseProviderSelector.Configure(options, database.Provider, database.ConnectionString));

// Audit: the trail every module records to (IAuditTrail) and the log the audit page reads. The host says who
// is calling and from where, and who may read the log.
builder.Services.AddScoped<IAuditRequestContext, HttpAuditRequestContext>();
builder.Services.AddScoped<IAuditLogAuthorization, AuditLogAuthorization>();

builder.Services.AddAuditModule(
    builder.Configuration,
    options => DatabaseProviderSelector.Configure(options, database.Provider, database.ConnectionString));

// Webhooks: what the modules record is also posted to the applications that subscribed to it (signed, through the
// outbox). The trail every module records with is wrapped, so no module knows about webhooks.
builder.Services.AddScoped<WebhookPublisher>();
builder.Services.AddScoped<OpenPortal.SharedKernel.Messaging.IOutboxHandler, WebhookHandler>();
builder.Services.AddHttpClient(WebhookHandler.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
{
    var audit = builder.Services.Last(descriptor => descriptor.ServiceType == typeof(OpenPortal.SharedKernel.Auditing.IAuditTrail));
    builder.Services.Remove(audit);
    builder.Services.Add(ServiceDescriptor.Describe(
        typeof(OpenPortal.SharedKernel.Auditing.IAuditTrail),
        provider => ActivatorUtilities.CreateInstance<WebhookAuditTrail>(
            provider,
            audit.ImplementationFactory?.Invoke(provider)
                ?? ActivatorUtilities.CreateInstance(provider, audit.ImplementationType!)),
        audit.Lifetime));
}

// Notifications: the notifier every module tells people with (INotifier) and each user's notification center. The
// host says who is calling and which people each kind of work (a notice's roles) names.
builder.Services.AddScoped<INotificationContext, HostNotificationContext>();
builder.Services.AddScoped<INotificationMailer, HostNotificationMailer>();

// Real-time notification signals (the bell's event stream): in memory, or across instances through Redis.
builder.Services.AddSingleton<NotificationHub>();
builder.Services.AddSingleton<INotificationPublisher>(provider => provider.GetRequiredService<NotificationHub>());
builder.Services.AddHostedService<NotificationHubStarter>();
builder.Services.AddScoped<IAnnouncementAuthorization, AnnouncementAuthorization>();
builder.Services.AddScoped<IDeliveryAdministrationAuthorization, DeliveryAdministrationAuthorization>();

builder.Services.AddNotificationsModule(
    builder.Configuration,
    options => DatabaseProviderSelector.Configure(options, database.Provider, database.ConnectionString));

// ---------------------------------------------------------------------------
// Data protection.
//
// The session cookie, the antiforgery token and the OpenID Connect state are all encrypted with these keys.
// Kept in memory or in a per-machine default location, a restart (or a second instance) would sign every
// user out; persisted to one folder, sessions survive both. Several instances must share the folder.
// ---------------------------------------------------------------------------
var dataProtection = builder.Services.AddDataProtection()
    .SetApplicationName("OpenPortal")
    .PersistKeysToFileSystem(new DirectoryInfo(
        builder.Configuration["DataProtection:KeysPath"]
        ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data", "keys")));

// Several instances: Redis (Redis:ConnectionString) shares the rate limits, the cache, the notification signals and,
// with Redis:DataProtectionKeys, the key ring above. Without it everything stays in this process.
builder.Services.AddOpenPortalRedis(builder.Configuration, dataProtection);

// ---------------------------------------------------------------------------
// Web stack.
//
// There is no Razor and no view engine: this host serves a JSON API plus the compiled Vite output in
// wwwroot. In development SpaProxy forwards to the Vite dev server, so the browser talks to one origin
// and the session cookie stays first-party.
// ---------------------------------------------------------------------------
// Pins application/problem+json for every error body. Registered as an options configurator rather than
// inside AddControllers because the formatter needs MVC's JSON options from the container.
builder.Services.AddSingleton<IConfigureOptions<MvcOptions>, ConfigureProblemDetailsFormatter>();

builder.Services
    .AddControllers(options =>
    {
        options.Filters.Add<ValidateAntiforgeryTokenFilter>();
        options.Filters.Add<PersonalAccessTokenScopeFilter>();
        options.Filters.Add<TwoFactorSetupFilter>();

        // Keep "Async" in action names so CreatedAtAction(nameof(GetAsync), ...) resolves. With MVC's default
        // the suffix is trimmed, the lookup finds no route, and a create that already succeeded answers 500.
        options.SuppressAsyncSuffixInActionNames = false;
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        // An [ApiController] action rejects a malformed or incomplete body before it ever runs, and it does
        // so through this factory. Left at the default it would emit no errorCode extension, which is the
        // field clients branch on.
        options.InvalidModelStateResponseFactory = context =>
        {
            var problem = new ValidationProblemDetails(context.ModelState)
            {
                Status = StatusCodes.Status400BadRequest,
                Title = context.HttpContext.Localize("error.http.validation_failed", "The request is not valid."),
                Instance = context.HttpContext.Request.Path,
                Type = "https://tools.ietf.org/html/rfc9110#section-15.5.1",
            };

            // DataAnnotations messages on the request contracts are resource keys (validation.*), because
            // those contracts live in modules that must not depend on localization. Resolve them here;
            // anything that is not a known key (a binder's own message) is passed through untouched.
            foreach (var field in problem.Errors.Keys.ToArray())
            {
                problem.Errors[field] = problem.Errors[field]
                    .Select(message => message.StartsWith("validation.", StringComparison.Ordinal)
                        ? context.HttpContext.Localize(message, message)
                        : message)
                    .ToArray();
            }

            problem.Extensions["errorCode"] = "http.validation_failed";
            problem.Extensions["traceId"] = context.HttpContext.TraceIdentifier;

            return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
        };
    });

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.AddOpenPortalAuthorization();

// Personal access tokens: scripts call the portal's own API as their owner with Authorization: Bearer opp_….
builder.Services.AddPersonalAccessTokenAuthentication();

// Antiforgery for a cookie-authenticated API. The token cookie is readable by script on purpose: it is
// a per-session nonce, not a credential, and the client echoes it in a header so a cross-site form post
// cannot forge a state-changing request. The session cookie itself stays HttpOnly.
var requireSecureCookies = builder.Configuration.GetValue(
    $"{IdentityModuleOptions.SectionName}:Cookie:RequireSecure",
    !builder.Environment.IsDevelopment());

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.Name = AntiforgeryDefaults.CookieName;
    options.Cookie.HttpOnly = false;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = requireSecureCookies
        ? CookieSecurePolicy.Always
        : CookieSecurePolicy.SameAsRequest;
    options.HeaderName = AntiforgeryDefaults.HeaderName;
});

// Signing in with Google and Microsoft, configured by administrators from the portal (Settings → Sign-in providers).
builder.Services.AddOpenPortalExternalLogins(requireSecureCookies);

// OpenID Connect provider for other applications. Transport security follows the cookie setting, because the
// development server and the tests run over plain http.
builder.Services.AddOpenPortalOidcServer(builder.Configuration, builder.Environment, requireSecureCookies);

// Single logout: applications that registered a back-channel logout URI get a logout token when their user's portal
// session ends, delivered through the outbox.
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddScoped<BackChannelLogoutNotifier>();
builder.Services.AddScoped<IApplicationSessionLogout>(services => services.GetRequiredService<BackChannelLogoutNotifier>());
builder.Services.AddScoped<IAccountTokenRevocation, AccountTokenRevocation>();
builder.Services.AddScoped<OpenPortal.SharedKernel.Messaging.IOutboxHandler, BackChannelLogoutHandler>();
builder.Services.AddHttpClient(BackChannelLogoutHandler.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));

// Address suggestions (postal code -> places, city search) proxied from free public providers.
builder.Services.AddOpenPortalGeo(builder.Configuration);

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<DatabaseInitializer>();
builder.Services.AddScoped<AccountEraser>();
builder.Services.AddScoped<UserCsv>();
builder.Services.AddScoped<UserBulkActions>();

// Privacy rights: the copy of a person's data (gathered from every module) and the scheduled account deletions.
builder.Services.AddScoped<PersonalDataExport>();
builder.Services.AddSingleton<AccountDeletionService>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AccountDeletionService>());

// Hardening: browser security headers, request rate limits, a trusted reverse proxy's forwarded headers, and
// the health endpoints a load balancer or orchestrator probes.
builder.Services.AddOptions<SecurityHeadersOptions>().Bind(builder.Configuration.GetSection(SecurityHeadersOptions.SectionName));
builder.Services.AddOpenPortalRateLimiting(builder.Configuration);
builder.Services.AddOpenPortalReverseProxy(builder.Configuration);
builder.Services.AddOpenPortalHealthChecks();

// Two OpenAPI documents: v1 is the portal's own API (cookie session), apps is what the applications that sign in
// through the portal use (OpenID Connect, the application API, announcements) and is the one /scalar shows.
builder.Services.AddOpenApi(options =>
{
    options.ShouldInclude = description => !ApplicationApiDocument.Includes(description)
        || description.RelativePath!.StartsWith("api/apps/announce", StringComparison.OrdinalIgnoreCase);
    options.AddDocumentTransformer<SecuritySchemeTransformer>();
});

builder.Services.AddOpenApi(ApplicationApiDocument.DocumentName, options =>
{
    options.ShouldInclude = ApplicationApiDocument.Includes;
    options.AddDocumentTransformer<ApplicationApiDocument>();
    options.AddOperationTransformer<ApplicationApiDocument>();
});

var app = builder.Build();

// ---------------------------------------------------------------------------
// Startup work.
//
// Roles are always provisioned. Migrations run only when configured, because several instances
// migrating concurrently is a race; in production that belongs in a separate, ordered deployment step.
// ---------------------------------------------------------------------------
// The initializer depends on scoped services (both DbContexts, UserManager, RoleManager), so it runs
// inside its own scope rather than being resolved from the root provider.
//
// A bootstrap failure is deliberately allowed to propagate. Catching it here and exiting quietly would be
// friendlier for a human running `dotnet run`, but it hides the cause from every host that embeds this
// program - a test host would report only "the server has not been started" - and turning a specific,
// actionable error into a generic one is a bad trade. BootstrapAdminException therefore carries the
// diagnosis in its message instead.
//
// `--migrate` applies the migrations (and provisions roles and the bootstrap administrator) and exits: the
// separate, ordered deployment step that production uses instead of Database:MigrateOnStartup, for example
// the one-shot `migrate` service in docker-compose.yml.
var migrateOnly = args.Contains("--migrate", StringComparer.OrdinalIgnoreCase);

await using (var startupScope = app.Services.CreateAsyncScope())
{
    await startupScope.ServiceProvider
        .GetRequiredService<DatabaseInitializer>()
        .InitialiseAsync(forceMigrations: migrateOnly, CancellationToken.None)
        .ConfigureAwait(false);
}

if (migrateOnly)
{
    return;
}

// First, so the audit log, the rate limits and the https checks below see the client's real address and
// scheme when a trusted reverse proxy is in front (ReverseProxy:Enabled).
app.UseOpenPortalReverseProxy();

// Before anything that can answer, so every response (static files and errors included) carries them.
app.UseMiddleware<SecurityHeadersMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// In development, Microsoft.AspNetCore.SpaProxy forwards unmatched requests to the Vite dev server. It is
// wired automatically by the package's hosting startup, driven by the SpaRoot/SpaProxyLaunchCommand/
// SpaProxyServerUrl properties in the csproj, so there is nothing to call here. Routing through this origin
// rather than pointing the browser at Vite directly is what keeps the session cookie first-party: a
// two-origin dev setup would break every SameSite=Strict cookie request.

app.UseDefaultFiles();
app.UseStaticFiles();

// Before the exception handler, so even an error body is written in the caller's language.
app.UseRequestLocalization();

app.UseExceptionHandler();

// Gives an empty 401/403/404 a body, choosing ProblemDetails for /api and the static shell for a page.
app.UseOpenPortalStatusCodePages();

app.UseRouting();

// Before authentication, which handles the providers' answers (/signin-google, /signin-microsoft).
app.UseOpenPortalExternalLogins();

app.UseAuthentication();

// After authentication, so a signed-in caller is counted as themselves; after routing, so endpoints can opt
// into a stricter policy ([EnableRateLimiting]) or out (health probes).
app.UseRateLimiter();

app.UseAuthorization();

app.MapControllers();
app.MapOpenApi();

// The API reference for application developers. Everything it loads is served from here: the bundle ships in
// the Scalar package, the default (third-party) fonts, telemetry and the AI agent are off, and its inline start-up
// script carries a per-request nonce that SecurityHeadersMiddleware adds to the page's CSP.
app.MapScalarApiReference("/scalar", options => options
    .WithTitle("OpenPortal for applications")
    .AddDocument(ApplicationApiDocument.DocumentName, "Applications", isDefault: true)
    .WithFavicon("/favicon.svg")
    .WithNonce()
    .DisableDefaultFonts()
    .DisableTelemetry()
    .DisableAgent()
    .DisableMcp()
    .HideDeveloperTools()
    .AddPreferredSecuritySchemes([ApplicationApiDocument.OAuth2Scheme])
    .AddClientCredentialsFlow(ApplicationApiDocument.OAuth2Scheme, flow => flow.WithTokenUrl("/connect/token"))
    .AddDefaultScopes(ApplicationApiDocument.OAuth2Scheme, ApplicationApiScopes.All));

app.MapOpenPortalHealthChecks();

// Everything else is a client-side route: return the built SPA shell so a hard refresh or a deep link
// works.
//
// An unmatched /api path must NOT reach here. Answering it with index.html would turn a typo in a client
// call, or a route that was renamed, into a 200 carrying HTML: the caller would then try to parse an HTML
// page as JSON and report a confusing parse failure instead of a 404 it could act on.
app.MapFallback(async context =>
{
    // The OpenID Connect paths are machine endpoints too: an unknown one is a 404, not the SPA shell.
    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/connect", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/.well-known", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/openapi", StringComparison.OrdinalIgnoreCase)
        || context.Request.Path.StartsWithSegments("/scalar", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        context.Response.ContentType = ProblemResults.ProblemJson;

        await context.Response
            .WriteAsJsonAsync(
                new ProblemDetails
                {
                    Status = StatusCodes.Status404NotFound,
                    Title = context.Localize("error.http.endpoint_not_found", "The requested API endpoint does not exist."),
                    Instance = context.Request.Path,
                    Type = "https://tools.ietf.org/html/rfc9110#section-10.2.2",
                    Extensions = { ["errorCode"] = "http.endpoint_not_found" },
                },
                options: null,
                contentType: ProblemResults.ProblemJson)
            .ConfigureAwait(false);

        return;
    }

    var indexPath = Path.Combine(app.Environment.WebRootPath ?? string.Empty, "index.html");

    if (!File.Exists(indexPath))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(indexPath).ConfigureAwait(false);
});

await app.RunAsync();

/// <summary>
/// Declared so <c>WebApplicationFactory&lt;Program&gt;</c> can boot this exact host in integration tests.
/// </summary>
public partial class Program;
