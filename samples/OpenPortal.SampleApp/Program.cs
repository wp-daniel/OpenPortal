using System.Text.Encodings.Web;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using OpenPortal.Client;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var redis = builder.Configuration["OpenPortal:RedisConnectionString"];
if (!string.IsNullOrWhiteSpace(redis))
{
    var authority = builder.Configuration["OpenPortal:Authority"]?.TrimEnd('/') ?? string.Empty;
    var issuerKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(authority)));
    var instance = $"openportal-sample:{issuerKey}:{builder.Configuration["OpenPortal:ClientId"]}:";
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redis));
    builder.Services.AddSingleton<IOpenPortalLogoutStore, RedisLogoutStore>();
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redis;
        options.InstanceName = instance;
    });
    builder.Services.AddDataProtection().SetApplicationName(instance);
    builder.Services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
        .Configure<IConnectionMultiplexer>((options, connection) =>
            options.XmlRepository = new Microsoft.AspNetCore.DataProtection.StackExchangeRedis.RedisXmlRepository(
                () => connection.GetDatabase(), instance + "keys"));
}

builder.Services.AddOpenPortalAuthentication(builder.Configuration);
builder.Services.AddAuthentication().AddOpenPortalApiAuthentication(builder.Configuration);
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Content("""
    <!doctype html>
    <html lang="en"><meta charset="utf-8"><title>OpenPortal sample</title>
    <h1>OpenPortal sample</h1><a href="/session">Sign in</a></html>
    """, "text/html"));

app.MapGet("/session", (HttpContext http, IAntiforgery antiforgery) =>
{
    var tokens = antiforgery.GetAndStoreTokens(http);
    var encode = HtmlEncoder.Default;
    var name = encode.Encode(http.User.Identity?.Name ?? "Signed-in user");
    var organization = http.User.GetOpenPortalOrganization();
    var organizationName = encode.Encode(organization?.Name ?? string.Empty);
    http.Response.Headers.CacheControl = "no-store";
    return Results.Content($"""
        <!doctype html>
        <html lang="en"><meta charset="utf-8"><title>OpenPortal session</title>
        <h1>{name}</h1>
        <p id="organization">{organizationName}</p>
        <form method="post" action="/account/logout">
          <input type="hidden" name="{encode.Encode(tokens.FormFieldName)}" value="{encode.Encode(tokens.RequestToken!)}">
          <button type="submit">Sign out</button>
        </form></html>
        """, "text/html");
}).RequireAuthorization();

app.MapGet("/api/me", (HttpContext http) => Results.Ok(new
{
    subject = http.User.FindFirst("sub")?.Value,
    name = http.User.Identity?.Name,
})).RequireAuthorization(new AuthorizeAttribute { AuthenticationSchemes = "OpenPortal.Bearer" });

app.MapOpenPortalBackChannelLogout();
app.MapOpenPortalSignOut().RequireAuthorization().AddEndpointFilter(async (context, next) =>
{
    var antiforgery = context.HttpContext.RequestServices.GetRequiredService<IAntiforgery>();
    return await antiforgery.IsRequestValidAsync(context.HttpContext) ? await next(context) : Results.BadRequest();
});

app.Run();
