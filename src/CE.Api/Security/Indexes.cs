using CE.Api.Admin;
using CE.Api.Domain;
using MongoDB.Driver;

namespace CE.Api.Security;

/// <summary>Indexes created at start-up (idempotent). Unique emails are enforced by the database, not only by code.
/// Prices are not unique-indexed on purpose: replacing or soft-deleting a price keeps the old row for reporting.</summary>
public static class Indexes
{
    public static void Ensure(IMongoDatabase db)
    {
        db.GetCollection<AdminUser>("adminUsers").Indexes.CreateOne(new CreateIndexModel<AdminUser>(Builders<AdminUser>.IndexKeys.Ascending(x => x.Email), new CreateIndexOptions { Unique = true }));
        db.GetCollection<Member>("members").Indexes.CreateOne(new CreateIndexModel<Member>(Builders<Member>.IndexKeys.Ascending(x => x.Email), new CreateIndexOptions { Unique = true }));
        db.GetCollection<AuditEntry>("audit").Indexes.CreateOne(new CreateIndexModel<AuditEntry>(Builders<AuditEntry>.IndexKeys.Descending(x => x.At)));
        db.GetCollection<PriceEntry>("prices").Indexes.CreateOne(new CreateIndexModel<PriceEntry>(Builders<PriceEntry>.IndexKeys.Descending(x => x.Date).Ascending(x => x.TradeNameId)));
    }
}
