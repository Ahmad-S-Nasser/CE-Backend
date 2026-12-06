using System.Security.Cryptography;
using CE.Api.Domain;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
namespace CE.Api.Admin;

/// <summary>Dev bootstrap: first super admin with a random password printed once to the console (never stored in the repo).
/// Set ADMIN_BOOTSTRAP_EMAIL / ADMIN_BOOTSTRAP_PASSWORD to choose them.</summary>
public static class AdminSeed
{
    public static void Run(IMongoDatabase db, ILogger log)
    {
        if (db.GetCollection<Source>("sources").CountDocuments(_ => true) == 0)
            db.GetCollection<Source>("sources").InsertMany([
                new Source { Id = "src-factory", Name = new("المصنع", "Factory") }, new Source { Id = "src-dealer", Name = new("الموزع المعتمد", "Authorised dealer") }]);
        if (db.GetCollection<Area>("areas").CountDocuments(_ => true) == 0)
            db.GetCollection<Area>("areas").InsertMany([ // sample areas only; real lists per city are an open question
                new Area { Id = "a-nasr", GovernorateId = "g-cai", Name = new("مدينة نصر", "Nasr City") }, new Area { Id = "a-maadi", GovernorateId = "g-cai", Name = new("المعادي", "Maadi") }]);

        var users = db.GetCollection<AdminUser>("adminUsers");
        if (users.CountDocuments(_ => true) > 0) return;
        var email = (Environment.GetEnvironmentVariable("ADMIN_BOOTSTRAP_EMAIL") ?? "admin@cementegypt.local").ToLowerInvariant();
        var pw = Environment.GetEnvironmentVariable("ADMIN_BOOTSTRAP_PASSWORD");
        var generated = pw is null; pw ??= Convert.ToBase64String(RandomNumberGenerator.GetBytes(12)).Replace('/', 'x').Replace('+', 'y');
        users.InsertOne(new AdminUser { Id = Guid.NewGuid().ToString("N"), Email = email, Name = "مشرف عام", RoleId = "super", PasswordHash = Passwords.Hash(pw) });
        log.LogWarning("Bootstrap admin created: {Email} / {Password}  (shown once{Gen})", email, generated ? pw : "(from ADMIN_BOOTSTRAP_PASSWORD)", generated ? "; change it" : "");
    }
}
