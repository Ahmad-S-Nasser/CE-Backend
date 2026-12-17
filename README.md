# CE-Backend

C# / .NET 10 API for Cement Egypt. MongoDB storage. Public read API + admin API.

## Run (development)
1. MongoDB on `mongodb://localhost:27017` (no auth in dev). Database `cement_egypt`.
2. `cd src/CE.Api && ASPNETCORE_ENVIRONMENT=Development dotnet run` — listens on **http://localhost:6016**.
3. In Development the API seeds sample data once (prices, news, slides, plans, pages) and creates the first super admin.
   The generated password is printed **once** in the console log. Set `ADMIN_BOOTSTRAP_EMAIL` / `ADMIN_BOOTSTRAP_PASSWORD` to choose them.
   Never commit credentials.

## Configuration
| Key | Dev | Production |
|---|---|---|
| `Mongo:ConnectionString` / `Mongo:Database` | local, no auth | **must carry credentials** (`mongodb://app:***@host/db?tls=true`), from environment/secret store |
| `Jwt:Key` | in `appsettings.Development.json` | random secret, 32+ bytes |
| `Jwt:MemberKey` | derived from `Jwt:Key` | **different** random secret, 32+ bytes (admin and member tokens use separate keys) |
| `Cors:Origins` | `http://localhost:6017` | https origins only |
| `AllowedHosts` | `localhost` | real host names, not `*` |
| `Proxy:Trust` | false | `true` when the API sits behind Next/a reverse proxy and is reachable **only** from it (client IP comes from `X-Forwarded-For`; needed for rate limits, lockout logs and the IP allow-list) |
| `Admin:AllowedIps` | empty (no limit) | optional list of addresses/CIDR ranges allowed to reach `/api/admin/*` |
| `ADMIN_BOOTSTRAP_EMAIL` / `ADMIN_BOOTSTRAP_PASSWORD` | optional | first start only, creates the first super admin (12+ chars); remove afterwards |

Use environment variables with the `__` form, e.g. `Jwt__Key`, `Mongo__ConnectionString`, `Cors__Origins__0`.
In Production the API **refuses to start** with the dev key, a missing member key, Mongo without credentials, http origins or `AllowedHosts=*`.

## Security (done)
- Passwords: one policy everywhere (12-200 chars, not trivial, not the email), PBKDF2-SHA256 210k.
- Lockout: 5 wrong passwords lock an account for 15 minutes (admin and member). The answer stays the generic 401, so it reveals nothing. IP rate limits also apply.
- Sessions: admin token 4 h; every account has a session version. A new password, deactivation or sign-out bumps it and kills the open tokens on all devices (checked on every request).
- Rich text: long texts (news, static pages, jobs) are HTML. The server cleans it on every save with an allow-list sanitizer (no scripts, handlers, styles, iframes, `javascript:` links; images only from /uploads or https). The site renders only that cleaned HTML.
- API response headers (nosniff, no framing, CSP `default-src 'none'`, no-store for `/api`); HSTS + HTTPS redirect and a JSON error handler outside Development.
- Indexes: unique emails (admin users, members) enforced by Mongo.
- Dev data and the dev admin are seeded **only** in Development.

## Still to do before go-live
MongoDB auth/TLS/network limits/backups (infrastructure), email verification and password reset (needs an email provider), optional 2FA for admins, alert delivery provider, QuestPDF licence check, hosting config (TLS reverse proxy).

## Layout
- `Domain/` models · `Data/` catalog cache + seed
- `Endpoints/` public API (`/api/public/*`) · `Admin/` auth, roles, audit, prices, bulk pricing, stop/reactivate (`/api/admin/*`)
- Every admin endpoint declares the permission it needs (`.Need("prices", "manage")`); the role is loaded from the DB per request, so role edits apply immediately. Every admin write goes to the `audit` collection.

## Catalogue import and manufacturers map
- `data/catalog/` holds the real producers, products, trade names, governorates and where each brand is sold (built from `companies and products.xlsx` by `tools/catalog/build-catalog.js`; logos converted with `convert-logos.ps1`). The file has **no prices**.
- Load it: `dotnet run --no-build -- import-catalog` (dry run) then `... import-catalog --replace`. `--replace` **drops** categories, products, producers, trade names, governorates, areas, prices, availability and alerts first.
- Map API: `/api/member/map/{overview,region,producer/{id}}` (active subscription required) and `/api/admin/map/*` (permission `map`). A brand shows in a governorate/area when it is in `availability` or has a price row there.
- Availability editor: Admin > أماكن التوفر (`/api/admin/availability`, permission `availability`; `manage` to save). Edited per governorate or per area; names that already have a price there show as "له أسعار" and stay on. Every save is audit-logged (`availability.set`).
- One-by-one editing: Admin > منتجات الشركات (`/api/admin/trade-names`): add/edit a company's product (`products` manage), set where it is sold (`availability` manage), stop/reactivate, delete only if it never had a price (`products` delete). Note `import-catalog --replace` overwrites all such edits.
- Map outlines: geoBoundaries ADM1 (CC BY 4.0), converted by the front end's `scripts/build-egypt-map.mjs`.

## Reports
`/api/admin/reports/{daily.pdf,daily.xlsx,range.xlsx,average.xlsx}` (Excel via ClosedXML, PDF via QuestPDF).
- QuestPDF runs under its **Community licence** (free below its revenue threshold): confirm it fits the owner's company before production, or buy a licence.
- The PDF font (Alexandria, OFL) ships in `src/CE.Api/Fonts/`; QuestPDF does not read system fonts.

## Members and subscriptions
- Members are created by an admin (no self-registration). Payment is offline: an admin activates a subscription with start/end dates (Admin > Members). Periods of one member never overlap; extend or cancel from the same dialog. Everything is audit-logged.
- Member login: `POST /api/member/login` (rate limited). Members use their own JWT scheme/audience (`ce-member`), so admin and member tokens are not interchangeable.
- Premium endpoints (history, compare, export, alerts, monthly reports) check an active subscription on **every request** on the server (`403 subscription_required` otherwise).
- Alerts: `AlertWorker` evaluates them every 5 minutes (once per price date). In-app notifications work now; **email/WhatsApp delivery needs a provider and is not connected** (notifications are stored as undelivered).
- Monthly report PDFs are generated on demand from the price data.
