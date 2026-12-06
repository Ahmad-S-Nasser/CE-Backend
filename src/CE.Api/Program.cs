using System.Threading.RateLimiting;
using CE.Api.Data;
using CE.Api.Endpoints;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);
var mongo = builder.Configuration.GetSection("Mongo");
var client = new MongoClient(mongo["ConnectionString"] ?? "mongodb://localhost:27017");
var db = client.GetDatabase(mongo["Database"] ?? "cement_egypt");
builder.Services.AddSingleton<IMongoDatabase>(db);
builder.Services.AddSingleton<ICatalog, MongoCatalog>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:6017"])
    .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("forms", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "x", _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(10) }));
});

var app = builder.Build();
if (app.Environment.IsDevelopment()) Seed.Run(db);
app.UseCors();
app.UseRateLimiter();
app.MapGet("/health", () => Results.Ok(new { ok = true }));
app.MapPublic();
app.MapContent();
app.Run();
