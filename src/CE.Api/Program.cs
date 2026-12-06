using CE.Api.Data;
using CE.Api.Endpoints;

var builder = WebApplication.CreateBuilder(args);
// Dev: seeded in-memory catalog (no MongoDB installed locally). Mongo-backed ICatalog replaces this next.
builder.Services.AddSingleton<ICatalog, InMemoryCatalog>();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:3000"])
    .AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
app.UseCors();
app.MapGet("/health", () => Results.Ok(new { ok = true }));
app.MapPublic();
app.Run();
