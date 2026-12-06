namespace CE.Api.Domain;

/// <summary>Website member. Accounts are created and managed by an admin (payment is offline); there is no self-registration.</summary>
public class Member
{
    public string Id { get; set; } = ""; public string Email { get; set; } = ""; public string Name { get; set; } = "";
    public string Phone { get; set; } = ""; public string Company { get; set; } = ""; public string Notes { get; set; } = "";
    public string PasswordHash { get; set; } = ""; public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; } public DateTime? LastLoginAt { get; set; }
    public int Failed { get; set; } public DateTime? LockedUntil { get; set; } public int TokenVersion { get; set; }
}

/// <summary>A paid period activated by an admin after offline payment. Access = Start..End inclusive, not cancelled.</summary>
public class Subscription
{
    public string Id { get; set; } = ""; public string MemberId { get; set; } = ""; public string PlanId { get; set; } = "";
    public Localized PlanName { get; set; } = new("", ""); // snapshot: renaming a plan later does not rewrite history
    public DateOnly Start { get; set; } public DateOnly End { get; set; }
    public string ActivatedBy { get; set; } = ""; public DateTime ActivatedAt { get; set; }
    public decimal? AmountPaid { get; set; } public string Note { get; set; } = "";
    public DateTime? CancelledAt { get; set; } public string? CancelledReason { get; set; }
}

/// <summary>"Request a subscription / renewal" from the plans page or the member area. Handled by the team offline.</summary>
public class SubscriptionRequest
{
    public string Id { get; set; } = ""; public string? MemberId { get; set; } public string Name { get; set; } = ""; public string Email { get; set; } = "";
    public string Phone { get; set; } = ""; public string Company { get; set; } = ""; public string PlanId { get; set; } = ""; public string Message { get; set; } = "";
    public DateTime CreatedAt { get; set; } public string Status { get; set; } = "new"; // new | handled | rejected
}

/// <summary>Scope = product and/or governorate (empty = all). Kind: below / above (level) or rise / fall / change (amount vs the previous day).</summary>
public class PriceAlert
{
    public string Id { get; set; } = ""; public string MemberId { get; set; } = "";
    public string? ProductId { get; set; } public string? GovernorateId { get; set; }
    public string Kind { get; set; } = "below"; public decimal? Threshold { get; set; }
    public string Channel { get; set; } = "app"; // app | email | whatsapp  (email/whatsapp delivery needs a provider: not connected yet)
    public bool Active { get; set; } = true; public DateTime CreatedAt { get; set; }
    public DateTime? LastFiredAt { get; set; } public string? LastFiredFor { get; set; } // price date the alert last fired for (fires once per day)
}

public class Notification
{
    public string Id { get; set; } = ""; public string MemberId { get; set; } = ""; public string AlertId { get; set; } = "";
    public Localized Text { get; set; } = new("", ""); public DateTime CreatedAt { get; set; } public bool Read { get; set; }
    public string Channel { get; set; } = "app"; public bool Delivered { get; set; }
}
