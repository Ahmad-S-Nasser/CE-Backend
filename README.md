# CE-Backend

C# / .NET 10 API for Cement Egypt. MongoDB storage. Public read API + admin API.

## Run (development)
1. MongoDB on `mongodb://localhost:27017` (no auth in dev). Database `cement_egypt`.
2. `cd src/CE.Api && ASPNETCORE_ENVIRONMENT=Development dotnet run` — listens on **http://localhost:6016**.
3. In Development the API seeds sample data once (prices, news, slides, plans, pages) and creates the first super admin.
   The generated password is printed **once** in the console log. Set `ADMIN_BOOTSTRAP_EMAIL` / `ADMIN_BOOTSTRAP_PASSWORD` to choose them.
   Never commit credentials.

## Configuration
`Mongo:ConnectionString`, `Mongo:Database`, `Cors:Origins`, `Jwt:Key` (dev key lives in `appsettings.Development.json`; production must supply it from environment/secret store).

## Production checklist (not done yet)
MongoDB auth + network limits + TLS + backups; real `Jwt:Key`; HTTPS only; remove Development seeding.

## Layout
- `Domain/` models · `Data/` catalog cache + seed
- `Endpoints/` public API (`/api/public/*`) · `Admin/` auth, roles, audit, prices, bulk pricing, stop/reactivate (`/api/admin/*`)
- Every admin endpoint declares the permission it needs (`.Need("prices", "manage")`); the role is loaded from the DB per request, so role edits apply immediately. Every admin write goes to the `audit` collection.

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
