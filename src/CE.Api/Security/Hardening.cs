using System.Net;
using System.Security.Cryptography;
using System.Text;
using CE.Api.Domain;
using Ganss.Xss;
using MongoDB.Driver;

namespace CE.Api.Security;

/// <summary>One password rule for every account type (admin users, members, admin-created members).</summary>
public static class PasswordPolicy
{
    public const int Min = 12, Max = 200;
    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password1234", "123456789012", "qwertyuiop12", "administrator", "cementegypt1", "cementegypt12", "password12345", "1234567890ab",
    };
    /// <summary>Returns an error code (weak_password) or null when acceptable.</summary>
    public static string? Check(string? pw, string? email = null)
    {
        if (pw is null || pw.Length < Min || pw.Length > Max) return "weak_password";
        if (pw.Distinct().Count() < 5) return "weak_password"; // "aaaaaaaaaaaa", "121212121212"
        if (Common.Contains(pw)) return "weak_password";
        if (email is { Length: > 0 } && (pw.Equals(email, StringComparison.OrdinalIgnoreCase) || pw.Contains(email.Split('@')[0], StringComparison.OrdinalIgnoreCase) && email.Split('@')[0].Length >= 6)) return "weak_password";
        return null;
    }
}

/// <summary>Per-account lockout: 5 wrong passwords in a row lock the account for 15 minutes. While locked the answer is the same generic 401 as a wrong password (no account enumeration).</summary>
public static class Lockout
{
    public const int Max = 5;
    public static readonly TimeSpan For = TimeSpan.FromMinutes(15);
    public static bool IsLocked(DateTime? until) => until is { } u && u > DateTime.UtcNow;
    /// <summary>Burn the same CPU as a real check so unknown emails are not distinguishable by response time.</summary>
    static readonly string Dummy = Admin.Passwords.Hash("dummy-password-for-timing");
    public static void Burn(string? password) => Admin.Passwords.Verify(password ?? "", Dummy);
}

/// <summary>Rich-text (HTML) cleaner. Everything an editor submits is cleaned here on the server before it is stored, whatever the client sent.</summary>
public static class Rich
{
    static readonly HtmlSanitizer S = Build();
    static HtmlSanitizer Build()
    {
        var s = new HtmlSanitizer();
        s.AllowedTags.Clear();
        foreach (var t in new[] { "p", "br", "strong", "b", "em", "i", "u", "s", "h2", "h3", "h4", "ul", "ol", "li", "blockquote", "a", "hr", "img", "table", "thead", "tbody", "tr", "th", "td", "code", "pre" }) s.AllowedTags.Add(t);
        s.AllowedAttributes.Clear();
        foreach (var a in new[] { "href", "src", "alt", "colspan", "rowspan", "dir", "target", "rel" }) s.AllowedAttributes.Add(a);
        s.AllowedSchemes.Clear();
        foreach (var a in new[] { "https", "mailto", "tel" }) s.AllowedSchemes.Add(a);
        s.AllowedCssProperties.Clear();
        s.PostProcessNode += (_, e) =>
        {
            if (e.Node is not AngleSharp.Dom.IElement el) return;
            if (el.LocalName == "a")
            {
                var href = el.GetAttribute("href") ?? "";
                if (href.StartsWith("//")) el.RemoveAttribute("href");
                if (href.StartsWith("https://")) { el.SetAttribute("target", "_blank"); el.SetAttribute("rel", "noopener noreferrer nofollow"); }
                else { el.RemoveAttribute("target"); el.RemoveAttribute("rel"); }
            }
            else if (el.LocalName == "img")
            {
                var src = el.GetAttribute("src") ?? "";
                var ok = (src.StartsWith('/') && !src.StartsWith("//")) || src.StartsWith("https://");
                if (!ok) el.Remove(); else el.SetAttribute("loading", "lazy");
            }
        };
        return s;
    }

    /// <summary>Clean one HTML string. Plain text (no tags) becomes escaped paragraphs so old content keeps rendering.</summary>
    public static string Clean(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var x = html.Contains('<') ? html : string.Concat(html.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(p => "<p>" + WebUtility.HtmlEncode(p.Trim()).Replace("\n", "<br>") + "</p>"));
        var o = S.Sanitize(x).Trim();
        return o == "<p></p>" || o == "<p><br></p>" ? "" : o;
    }
    public static Localized Clean(Localized l) => new(Clean(l.Ar), Clean(l.En));
}

/// <summary>Response headers for every API answer. The API serves JSON and images only, so the policy is as strict as possible.</summary>
public static class SecurityHeaders
{
    public static void UseSecurityHeaders(this WebApplication app) => app.Use(async (ctx, next) =>
    {
        var h = ctx.Response.Headers;
        h["X-Content-Type-Options"] = "nosniff";
        h["X-Frame-Options"] = "DENY";
        h["Referrer-Policy"] = "no-referrer";
        h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; sandbox";
        h["Cross-Origin-Resource-Policy"] = "same-site";
        if (ctx.Request.Path.StartsWithSegments("/api")) h["Cache-Control"] = "no-store";
        await next();
    });
}

/// <summary>Optional allow-list for the admin API: Admin:AllowedIps (addresses or CIDR ranges). Empty = no restriction.</summary>
public static class AdminIpGate
{
    public static void UseAdminIpGate(this WebApplication app)
    {
        var rules = (app.Configuration.GetSection("Admin:AllowedIps").Get<string[]>() ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(Parse).ToList();
        if (rules.Count == 0) return;
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api/admin") && !(ctx.Connection.RemoteIpAddress is { } ip && rules.Any(r => r(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip))))
            {
                ctx.Response.StatusCode = 403; await ctx.Response.WriteAsJsonAsync(new { error = "ip_not_allowed" }); return;
            }
            await next();
        });
    }
    static Func<IPAddress, bool> Parse(string s)
    {
        var parts = s.Trim().Split('/');
        var net = IPAddress.Parse(parts[0]);
        var bits = parts.Length > 1 ? int.Parse(parts[1]) : net.GetAddressBytes().Length * 8;
        var nb = net.GetAddressBytes();
        return ip =>
        {
            var b = ip.GetAddressBytes();
            if (b.Length != nb.Length) return false;
            for (int i = 0, left = bits; i < nb.Length && left > 0; i++, left -= 8)
            {
                var mask = left >= 8 ? 0xFF : 0xFF << (8 - left) & 0xFF;
                if ((b[i] & mask) != (nb[i] & mask)) return false;
            }
            return true;
        };
    }
}

/// <summary>Refuse to start in production with unsafe configuration.</summary>
public static class StartupChecks
{
    const string DevMarker = "dev-only";
    public static void Run(WebApplication app)
    {
        if (app.Environment.IsDevelopment()) return;
        var c = app.Configuration; var problems = new List<string>();
        var key = c["Jwt:Key"] ?? "";
        if (Encoding.UTF8.GetByteCount(key) < 32 || key.Contains(DevMarker) || key.Contains("change-me")) problems.Add("Jwt:Key must be a random secret of at least 32 bytes (not the dev key)");
        var mk = c["Jwt:MemberKey"];
        if (string.IsNullOrEmpty(mk) || mk == key || Encoding.UTF8.GetByteCount(mk) < 32) problems.Add("Jwt:MemberKey must be a different random secret of at least 32 bytes");
        var cs = c["Mongo:ConnectionString"] ?? "";
        if (!cs.Contains('@') && !cs.Contains("authMechanism", StringComparison.OrdinalIgnoreCase) && !c.GetValue<bool>("Mongo:AllowNoAuth")) problems.Add("Mongo:ConnectionString must carry credentials (user:password@host) — MongoDB authentication is required in production");
        if ((c.GetSection("Cors:Origins").Get<string[]>() ?? []).Any(o => !o.StartsWith("https://"))) problems.Add("Cors:Origins must be https:// origins only in production");
        if ((c["AllowedHosts"] ?? "*") == "*") problems.Add("AllowedHosts must list the real host names, not *");
        if (problems.Count > 0) throw new InvalidOperationException("Unsafe production configuration:\n - " + string.Join("\n - ", problems));
    }
}

public static class LockoutStore
{
    /// <summary>Counts one wrong password. Returns true when this attempt locked the account.</summary>
    public static bool Fail<T>(MongoDB.Driver.IMongoCollection<T> col, string id, Func<T, int> failed)
    {
        var f = MongoDB.Driver.Builders<T>.Filter.Eq("_id", id);
        var after = col.FindOneAndUpdate(f, MongoDB.Driver.Builders<T>.Update.Inc("Failed", 1), new MongoDB.Driver.FindOneAndUpdateOptions<T> { ReturnDocument = MongoDB.Driver.ReturnDocument.After });
        if (after is null || failed(after) < Lockout.Max) return false;
        col.UpdateOne(f, Builders<T>.Update.Combine(Builders<T>.Update.Set("Failed", 0), Builders<T>.Update.Set("LockedUntil", DateTime.UtcNow + Lockout.For)));
        return true;
    }
    public static void Reset<T>(MongoDB.Driver.IMongoCollection<T> col, string id) =>
        col.UpdateOne(MongoDB.Driver.Builders<T>.Filter.Eq("_id", id), Builders<T>.Update.Combine(Builders<T>.Update.Set("Failed", 0), Builders<T>.Update.Set("LockedUntil", (DateTime?)null)));
    /// <summary>Signs every open session of the account out.</summary>
    public static void Revoke<T>(MongoDB.Driver.IMongoCollection<T> col, string id) =>
        col.UpdateOne(MongoDB.Driver.Builders<T>.Filter.Eq("_id", id), MongoDB.Driver.Builders<T>.Update.Inc("TokenVersion", 1));
}
