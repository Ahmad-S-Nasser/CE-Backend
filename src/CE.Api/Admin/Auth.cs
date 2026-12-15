using CE.Api.Domain;
using CE.Api.Security;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using MongoDB.Driver;

namespace CE.Api.Admin;

public class Perm { public bool View { get; set; } public bool Manage { get; set; } public bool Delete { get; set; } }

/// <summary>Custom per-person role with a permission catalogue (view / manage / delete per resource). System roles can't be edited.</summary>
public class Role
{
    public string Id { get; set; } = ""; public string Name { get; set; } = "";
    public bool System { get; set; }
    public Dictionary<string, Perm> Permissions { get; set; } = [];
}

public class AdminUser
{
    public string Id { get; set; } = ""; public string Email { get; set; } = ""; public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = ""; public string RoleId { get; set; } = ""; public bool Active { get; set; } = true;
    /// <summary>Consecutive wrong passwords / lock end / session version (bumping it signs every open session out).</summary>
    public int Failed { get; set; } public DateTime? LockedUntil { get; set; } public int TokenVersion { get; set; }
}

public class AuditEntry
{
    public string Id { get; set; } = ""; public DateTime At { get; set; }
    public string UserId { get; set; } = ""; public string UserName { get; set; } = "";
    public string Action { get; set; } = ""; public string Entity { get; set; } = ""; public string? EntityId { get; set; }
    public string? Details { get; set; }
}

/// <summary>Permission catalogue (keys are stable ids; Arabic labels are used by the UI). Names follow the current dashboard plus the agreed additions.</summary>
public static class Catalogue
{
    // key, group, arabic label, whether only "view" applies
    public static readonly (string Key, string Group, string Label, bool ViewOnly)[] All =
    [
        ("news", "الأخبار", "الأخبار", false), ("newsCategories", "الأخبار", "تصنيفات الأخبار", false),
        ("products", "المنتجات والأسعار", "المنتجات", false), ("productTypes", "المنتجات والأسعار", "أنواع المنتجات", false),
        ("prices", "المنتجات والأسعار", "الأسعار", false), ("priceHistory", "المنتجات والأسعار", "تعديل الأسعار السابقة", false),
        ("sources", "المنتجات والأسعار", "المصادر", false), ("cities", "المنتجات والأسعار", "المدن", false),
        ("areas", "المنتجات والأسعار", "المناطق الإدارية", false), ("availability", "المنتجات والأسعار", "أماكن التوفر", false), ("companies", "المنتجات والأسعار", "الشركات", false),
        ("bulkPricing", "المنتجات والأسعار", "تسعير جماعي", false), ("stopReactivate", "المنتجات والأسعار", "إيقاف / تفعيل", false),
        ("producers", "الشركاء والمنتجون والتجار", "المنتجون", false), ("partners", "الشركاء والمنتجون والتجار", "الشركاء", false), ("producerCategories", "الشركاء والمنتجون والتجار", "فئات المنتجين", false), ("partnerCategories", "الشركاء والمنتجون والتجار", "فئات الشركاء", false),
        ("jobApplications", "التوظيف", "طلبات التوظيف", false), ("jobs", "التوظيف", "الوظائف", false),
        ("ads", "الإعلانات", "الإعلانات", false), ("slides", "الموقع", "شرائح الصفحة الرئيسية", false), ("pages", "الموقع", "الصفحات الثابتة", false),
        ("deals", "الصفقات", "الصفقات", false), ("reports", "التقارير", "التقارير", true), ("analytics", "التقارير", "التحليلات", true), ("map", "التقارير", "خريطة المصنعين", true),
        ("siteUsers", "عملاء الموقع", "عملاء الموقع", false), ("subscriptions", "عملاء الموقع", "الاشتراكات", false), ("plans", "عملاء الموقع", "الخطط", false), ("subscriptionRequests", "عملاء الموقع", "طلبات الاشتراك", false),
        ("dashboardStats", "إدارة النظام والصلاحيات", "إحصائيات لوحة التحكم", true), ("dashUsers", "إدارة النظام والصلاحيات", "مستخدمو لوحة التحكم", false),
        ("roles", "إدارة النظام والصلاحيات", "الأدوار والصلاحيات", false), ("audit", "إدارة النظام والصلاحيات", "سجل النشاط", true),
    ];
    public static Role SuperAdmin() => new()
    {
        Id = "super", Name = "مشرف عام", System = true,
        Permissions = All.ToDictionary(a => a.Key, a => new Perm { View = true, Manage = !a.ViewOnly, Delete = !a.ViewOnly }),
    };
}

public static class Passwords
{
    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);
        return $"v1.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(h)}";
    }
    public static bool Verify(string password, string stored)
    {
        var p = stored.Split('.');
        if (p.Length != 3 || p[0] != "v1") return false;
        var h = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(p[1]), 210_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(h, Convert.FromBase64String(p[2]));
    }
}

public class TokenService(IConfiguration cfg)
{
    public SymmetricSecurityKey Key => new(Encoding.UTF8.GetBytes(cfg["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured")));
    /// <summary>Members are signed with their own key (Jwt:MemberKey). In development, when it is not set, it is derived from Jwt:Key.</summary>
    public SymmetricSecurityKey MemberKey => new(cfg["Jwt:MemberKey"] is { Length: > 0 } k ? Encoding.UTF8.GetBytes(k) : HMACSHA256.HashData(Encoding.UTF8.GetBytes(cfg["Jwt:Key"] ?? ""), Encoding.UTF8.GetBytes("ce-member")));
    public string IssueMember(Member m)
    {
        var t = new JwtSecurityToken("ce-admin", "ce-member", [new Claim("sub", m.Id), new Claim("tv", m.TokenVersion.ToString())], expires: DateTime.UtcNow.AddDays(7), signingCredentials: new SigningCredentials(MemberKey, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(t);
    }
    public string Issue(AdminUser u)
    {
        var t = new JwtSecurityToken("ce-admin", "ce-admin",
            [new Claim("sub", u.Id), new Claim("name", u.Name), new Claim("tv", u.TokenVersion.ToString())], expires: DateTime.UtcNow.AddHours(4),
            signingCredentials: new SigningCredentials(Key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(t);
    }
}

/// <summary>Loads the caller's current role from the DB on every request, so permission edits apply immediately.</summary>
public class Access(IMongoDatabase db)
{
    public (AdminUser User, Role Role)? Resolve(ClaimsPrincipal p)
    {
        var id = p.FindFirstValue("sub");
        if (id is null) return null;
        var u = db.GetCollection<AdminUser>("adminUsers").Find(x => x.Id == id && x.Active).FirstOrDefault();
        if (u is null) return null;
        if ((p.FindFirstValue("tv") ?? "0") != u.TokenVersion.ToString()) return null; // session revoked (password change, deactivation, sign-out)
        var r = u.RoleId == "super" ? Catalogue.SuperAdmin() : db.GetCollection<Role>("roles").Find(x => x.Id == u.RoleId).FirstOrDefault();
        return r is null ? null : (u, r);
    }

    public static bool Allows(Role r, string resource, string level) =>
        r.Permissions.TryGetValue(resource, out var p) && level switch { "view" => p.View || p.Manage || p.Delete, "manage" => p.Manage, "delete" => p.Delete, _ => false };

    public void Audit(AdminUser u, string action, string entity, string? id = null, string? details = null) =>
        db.GetCollection<AuditEntry>("audit").InsertOne(new AuditEntry { Id = Guid.NewGuid().ToString("N"), At = DateTime.UtcNow, UserId = u.Id, UserName = u.Name, Action = action, Entity = entity, EntityId = id, Details = details });
}

public static class AdminGuard
{
    public const string Key = "ce.admin.ctx";
    /// <summary>Endpoint filter: requires a signed-in active admin whose role allows resource+level. Enforced on the server, not just in the UI.</summary>
    public static RouteHandlerBuilder Need(this RouteHandlerBuilder b, string resource, string level = "view") =>
        b.RequireAuthorization().AddEndpointFilter(async (ctx, next) =>
        {
            var access = ctx.HttpContext.RequestServices.GetRequiredService<Access>();
            var r = access.Resolve(ctx.HttpContext.User);
            if (r is null) return Results.Unauthorized();
            if (!Access.Allows(r.Value.Role, resource, level)) return Results.Json(new { error = "forbidden" }, statusCode: 403);
            ctx.HttpContext.Items[Key] = r.Value;
            return await next(ctx);
        });
    public static (AdminUser User, Role Role) Ctx(this HttpContext c) => ((AdminUser, Role))c.Items[Key]!;
}
