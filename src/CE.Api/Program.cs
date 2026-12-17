using System.Threading.RateLimiting;
using CE.Api.Admin;
using CE.Api.Data;
using CE.Api.Domain;
using CE.Api.Endpoints;
using CE.Api.Members;
using CE.Api.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);
var mongo = builder.Configuration.GetSection("Mongo");
var client = new MongoClient(mongo["ConnectionString"] ?? "mongodb://localhost:27017");
var db = client.GetDatabase(mongo["Database"] ?? "cement_egypt");
builder.Services.AddSingleton<IMongoDatabase>(db);
builder.Services.AddSingleton<ICatalog, MongoCatalog>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<Access>();

// Jwt:Key comes from configuration (appsettings.Development.json for dev, environment/secret store in production). Never committed for prod.
var tokens = new TokenService(builder.Configuration);
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false; // keep "sub" as "sub"
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = "ce-admin", ValidAudience = "ce-admin", IssuerSigningKey = tokens.Key,
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
    };
});
// members: separate scheme + audience, so an admin token is never a member token and vice versa
builder.Services.AddAuthentication().AddJwtBearer("Member", o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = "ce-admin", ValidAudience = "ce-member", IssuerSigningKey = tokens.MemberKey,
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
    };
});
builder.Services.AddHostedService<AlertWorker>();
builder.Services.AddAuthorization();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:6017"])
    .WithHeaders("content-type", "authorization", "x-requested-with").WithMethods("GET", "POST", "PUT", "DELETE")));
// behind a reverse proxy / the Next server the real client address arrives in X-Forwarded-For; only trusted when Proxy:Trust is true (the API must then be reachable only from that proxy)
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1; o.KnownNetworks.Clear(); o.KnownProxies.Clear();
});
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("forms", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(10) }));
    o.AddPolicy("register", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromHours(1) }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
});

var app = builder.Build();
StartupChecks.Run(app); // production refuses to start with dev keys, open Mongo or wildcard hosts
if (args.FirstOrDefault() == "import-catalog") return CatalogImport.Run(db, app.Configuration, app.Environment, args); // one-off data import, then exit
if (app.Environment.IsDevelopment())
{
    Seed.Run(db);
    AdminSeed.Run(db, app.Logger);
}
else
{
    AdminSeed.Production(db, app.Logger); // first super admin only from ADMIN_BOOTSTRAP_* environment variables
    app.UseExceptionHandler(e => e.Run(async c => { c.Response.StatusCode = 500; await c.Response.WriteAsJsonAsync(new { error = "server_error" }); }));
    app.UseHsts();
    app.UseHttpsRedirection();
}
if (app.Configuration.GetValue<bool>("Proxy:Trust")) app.UseForwardedHeaders();
app.UseSecurityHeaders();
app.UseAdminIpGate();
Indexes.Ensure(db);
app.UseUploads();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok(new { ok = true }));
app.MapPublic();
app.MapContent();
app.MapAdminAccess();
app.MapAdminPrices();
app.MapAdminContent();
app.MapAdminReports();
app.MapAdminMoreReports();
app.MapAdminAvailability();
app.MapAdminTradeNames();
app.MapAdminAnalytics();
app.MapAdminMembers();
app.MapMember();
MapEndpoints.Map(app.MapGroup("/api/member/map"), b => b.NeedMember(premium: true)); // paid members
MapEndpoints.Map(app.MapGroup("/api/admin/map"), b => b.Need("map"));                // admin dashboard
app.Run();
return 0;
