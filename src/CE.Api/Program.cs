using System.Threading.RateLimiting;
using CE.Api.Admin;
using CE.Api.Data;
using CE.Api.Domain;
using CE.Api.Endpoints;
using CE.Api.Members;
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
        ValidIssuer = "ce-admin", ValidAudience = "ce-member", IssuerSigningKey = tokens.Key,
        ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ClockSkew = TimeSpan.FromMinutes(1),
    };
});
builder.Services.AddHostedService<AlertWorker>();
builder.Services.AddAuthorization();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:6017"])
    .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("forms", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(10) }));
    o.AddPolicy("register", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromHours(1) }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
});

var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    Seed.Run(db);
    AdminSeed.Run(db, app.Logger);
}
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
app.MapAdminAnalytics();
app.MapAdminMembers();
app.MapMember();
app.Run();
