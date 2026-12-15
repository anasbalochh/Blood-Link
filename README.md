# BloodLink

BloodLink is a blood donation platform that connects donors with hospitals. It is built as a .NET 8 Blazor Web App (Interactive Server) using MudBlazor, EF Core on SQL Server, and ASP.NET Core Identity with four roles: Donor, Recipient, Hospital and Admin. Each role has its own dashboard.

The diagrams and mockups are in the Figma file, on the "BloodLink" page. This build follows the class diagram (entities, enums and service interfaces), both state machines (BloodRequest and Appointment) and the eight mockup screens.

## Solution layout

```
BloodLink.sln
├─ src/BloodLink.Domain          entities, enums, compatibility matrix, Haversine
├─ src/BloodLink.Application     DTOs, service interfaces + implementations, ports (IAppDbContext, IGeocodingClient, IWeatherClient, IEmailSender)
├─ src/BloodLink.Infrastructure  AppDbContext (Identity + EF Core), Nominatim / Open-Meteo typed HttpClients, MailKit sender, DbSeeder
├─ src/BloodLink.Web             Blazor pages, layout, Leaflet JS interop, REST API (/api), background maintenance worker
└─ tests/BloodLink.Tests         xUnit tests (domain rules + services on EF InMemory)
```

## Requirements

- .NET SDK 8 or later (the projects target `net8.0`, and the .NET 8 runtime has to be installed)
- SQL Server Express, or SQL Server LocalDB, which comes with Visual Studio
- An internet connection for the map tiles, geocoding and the weather forecast. The app still works offline, but the map stays blank, addresses fall back to central Lahore, and forecasts show "not available".

## Setup

1. **Database.** By default the app connects to LocalDB:
   `Server=(localdb)\MSSQLLocalDB;Database=BloodLink;...` (set in `src/BloodLink.Web/appsettings.json`).
   To use SQL Server Express instead, change `ConnectionStrings:DefaultConnection` to
   `Server=.\SQLEXPRESS;Database=BloodLink;Trusted_Connection=True;TrustServerCertificate=True`.
2. **Build and test:**
   ```powershell
   dotnet build
   dotnet test
   ```
3. **Run:**
   ```powershell
   dotnet run --project src/BloodLink.Web --launch-profile http
   ```
   Then open http://localhost:5080. On first start the app creates the database and loads the seed data.
4. **Email (optional).** Fill in the `Smtp` section of appsettings (`Host`, `Port`, `Username`, `Password`, `FromAddress`). While `Smtp:Host` is empty, emails are not sent. Each one is written to the log as `[email not sent: SMTP not configured] To=... Subject=...`. Every notification is also stored in the app.
5. **Migrations (optional).** While the project has no migrations, startup calls `EnsureCreated`. To switch to EF migrations:
   ```powershell
   dotnet tool restore
   dotnet ef migrations add InitialCreate --project src/BloodLink.Infrastructure --startup-project src/BloodLink.Web --output-dir Persistence/Migrations
   ```
   Once a migration exists, startup runs `Migrate()` instead. If the database was already created by `EnsureCreated`, drop it first:
   `dotnet ef database drop --project src/BloodLink.Infrastructure --startup-project src/BloodLink.Web`.

> **Windows Smart App Control.** If Smart App Control is set to *On*, Windows refuses to load locally built, unsigned DLLs. `dotnet test`, `dotnet run` and `dotnet ef` then fail with *"An Application Control policy has blocked this file (0x800711C7)"*. `dotnet build` still works. To run the app on that PC, open Windows Security → App & browser control → Smart App Control and switch it off. Turning it back on needs a Windows reset. The other option is to run the app on a machine where Smart App Control is off.

## Seed logins

| Role | Email | Password | Notes |
|------|-------|----------|-------|
| Admin | `sara@bloodlink.app` | `Admin@123` | Sara Ali |
| Hospital (verified) | `admin@cityhosp.pk` | `Hospital@123` | City Hospital Lahore, Jail Road. Has 3 open requests, 11 inventory batches and 4 camps |
| Hospital (pending) | `info@alshifa.pk` | `Hospital@123` | Al-Shifa Clinic, waiting for admin verification |
| Donor | `ayesha@mail.com` | `Donor@123` | Ayesha Khan, O+, eligible, 6 donations, 60 points (Silver), appointment in 2 days |
| Donor | `bilal@mail.com` | `Donor@123` | Bilal Ahmed, O- |
| Donor | `hina@mail.com` | `Donor@123` | Hina Raza, A+ |
| Donor | `ali@mail.com` | `Donor@123` | Ali Hassan, AB+, donated 30 days ago, so not eligible yet |
| Donor (blocked) | `usman@mail.com` | `Donor@123` | Usman Tariq, B+, blocked, so login is refused |
| Hospital (verified) | `info@serviceshosp.pk` | `Hospital@123` | Services Hospital Lahore, second hospital, so the resource manager can suggest transfers |
| Recipient | `sana@mail.com` | `Recipient@123` | Sana Malik, B+ (thalassaemia), one open request through City Hospital |

The seed also adds about 80 accident reports from the last 90 days around Lahore hotspots (Kalma Chowk, Thokar Niaz Baig, Ring Road, ...) so the heatmap and the forecasts have data.

Seed data is only inserted into an empty database. To start over, drop the `BloodLink` database.

> **Upgrading an existing database.** This version adds tables (recipients, accident reports, agent runs, health screenings) and a column on blood requests. `EnsureCreated` does not change a database that already exists, so drop it once: `dotnet ef database drop --project src/BloodLink.Infrastructure --startup-project src/BloodLink.Web`, or delete the `BloodLink` database in SQL Server Object Explorer. The next start recreates and reseeds it.

## Business rules

- **Compatibility matrix** (`Domain/BloodCompatibility.cs`): O- can donate to every group, and AB+ can receive from every group.
- **90-day gap:** a donor is eligible only when `LastDonationDate + 90 days <= today`. This rule applies when matching, accepting a request, booking an appointment and recording a donation.
- **Radius:** `MatchingService` uses the Haversine distance between the donor and the request location. It must be no more than the request's `RadiusKm`.
- **Request state machine:** Open → PartiallyFilled → Fulfilled. A request can also become Cancelled (by the hospital) or Expired (when `RequiredBy` passes). `MaintenanceWorker` expires overdue requests every 5 minutes (`Maintenance:IntervalMinutes`).
- **Appointment state machine:** Booked → Rescheduled → Completed, Cancelled or NoShow. Donors can reschedule or cancel up to 2 hours before the slot. A booking that is not completed becomes NoShow 2 hours after its slot ends.
- **Slots:** each blood bank offers 30-minute slots from 09:00 to 12:00 and from 14:00 to 16:00, one donor per slot.
- **Recording a donation:** this completes the appointment, sets `LastDonationDate`, gives the donor +10 points (Bronze < 50 ≤ Silver < 100 ≤ Gold) and adds an inventory batch. The expiry date depends on the component: whole blood 35 days, red cells 42, platelets 5, plasma 365.
- **Inventory alerts:** a blood group is low-stock when it has fewer than 5 units. A batch is flagged when it expires within 3 days.
- **Verification:** a hospital cannot post requests or camps until an admin verifies it.

## AI features

| Feature | Where | How it works |
|---|---|---|
| **Disease prediction** (anaemia, type-2 diabetes) | `/health-ai`, `Application/AI/LogisticRegression.cs`, `DiseaseModels.cs` | Our own logistic regression (gradient descent, L2, standardised features, no ML library), trained at start-up from the CSVs in `Application/AI/Data`. Scores on the 20% held-out split: anaemia 98.9% accuracy (AUC 1.00), diabetes 77.9% accuracy (AUC 0.86). Results show the factors that drove them and whether the person can donate. |
| **Accident prediction** | `/accidents/heatmap`, `/ai/forecast`, `Application/AI/AccidentRiskModel.cs` | Learns from user accident reports: recency-weighted daily rate (30-day half-life), day-of-week pattern, severity mix and 1 km hotspot cells, then applies weather rules from the Open-Meteo forecast (rain ×1.3, fog ×1.35, storm ×1.5). Forecasts accidents and blood units for the next 7 days. |
| **Rule-based resource management** | `/ai/forecast`, dashboards, `Application/AI/ResourceManager.cs` | Demand per hospital and group = request history + routine floor + forecast accident units (split by Pakistan's blood-group shares and nearest hospital). Rules R1–R6: shortage vs a 1.2× safety target, transfer from hospitals within 30 km, donor outreach, camp when the city is 15+ units short, use expiring units first, keep a 10-unit O- trauma reserve. |
| **Agentic AI** | `/agents`, `Application/Agents/*`, `Infrastructure/External/ClaudeAgentPlanner.cs`, `Web/Services/AgentWorker.cs` | A coordinator agent receives a goal and calls six specialist agents: `accident_analyst`, `demand_forecaster`, `inventory_checker`, `resource_manager`, and the action agents `hospital_alerter` and `donor_mobiliser`. Every call is stored and shown step by step. A serious or critical accident report starts a run automatically, and a daily briefing is sent to admins. |

**Planner.** Without an API key the coordinator uses the rule-based planner (works offline). To let Claude plan and choose the agents through tool use, set `Ai:Claude:ApiKey` in user secrets (`dotnet user-secrets set "Ai:Claude:ApiKey" "<key>" --project src/BloodLink.Web`) or the `ANTHROPIC_API_KEY` environment variable. The model is `Ai:Claude:Model` (default `claude-opus-5-5`), with Anthropic's server-side refusal fallback turned on. If the API call fails before any agent ran, the rule-based planner takes over.

**Datasets.** `anemia.csv`: 1,421 CBC records (sex, haemoglobin, MCH, MCHC, MCV), the public Kaggle "Anemia dataset". `diabetes.csv`: the Pima Indians Diabetes dataset (768 records, originally from the US National Institute of Diabetes and Digestive and Kidney Diseases, via the UCI repository). Both are for teaching use; the predictions are a screening aid, not a diagnosis.

## Integrations

- **Leaflet + OpenStreetMap**: `wwwroot/js/map.js`, used through the `LeafletMap` component (JS interop). Clicking a marker calls back into .NET.
- **Nominatim geocoding**: `NominatimClient`, a typed HttpClient. Results are cached for 24 hours in `IMemoryCache`, and calls are throttled to 1 request per second as Nominatim's usage policy asks.
- **Open-Meteo forecast**: `OpenMeteoClient`, a typed HttpClient. It returns the daily max temperature and weather code, and covers today plus 15 days. Results are cached for 1 hour.
- **leaflet.heat**: heat layer for the accident heatmap (loaded from unpkg; the map falls back to circles if it does not load).
- **Anthropic Claude** (optional): coordinator planner for the agents, through the official `Anthropic` NuGet package.
- **MailKit SMTP**: `SmtpEmailSender`. It logs instead of sending when SMTP is not configured.

## Pages

| Area | Route | Page |
|------|-------|------|
| Admin | `/admin` | Admin dashboard: totals, accident heatmap, AI forecast and resource actions, latest agent runs, pending hospitals |
| Hospital | `/hospital` | Hospital dashboard: open requests, stock vs 7-day forecast per group, resource actions, accidents within 10 km |
| Recipient | `/recipient`, `/recipient/requests/new`, `/recipient/profile` | Recipient dashboard: requests with donor progress, compatible supply nearby; file a request through a verified hospital; profile |
| Everyone | `/blood-cp` | Blood CP (compatibility panel): checker, red-cell matrix, plasma rules, live stock and eligible donors per group, upcoming camps |
| Signed in | `/accidents/report`, `/accidents/heatmap` | Report an accident (map pin, browser location or address); heatmap with hotspots and 7-day risk; admins verify or reject reports |
| Signed in | `/health-ai` | Disease prediction with the custom-trained models, model scores and screening history |
| Admin, Hospital | `/ai/forecast`, `/agents` | Accident and demand forecast with the rule-based resource plan; agent console |
| Public | `/` | Landing page: urgent requests, next camp with forecast, approved feedback |
| Public | `/account/login`, `/account/register`, `/account/register?as=hospital` | Login and register |
| Public / Donor | `/camps` | Donation camps with forecast; donors can register or cancel |
| Donor | `/donor` | Dashboard: blood group, eligibility, donations and points, matching requests with Accept/Decline, next appointment with forecast, availability switch |
| Donor | `/donor/requests` | Matching requests |
| Donor | `/donor/appointments`, `/donor/appointments/book` | Appointments, booking with free slots, Open-Meteo forecast and the pre-donation checklist; reschedule and cancel |
| Donor | `/donor/history`, `/notifications`, `/feedback` | Donation history, notifications, feedback |
| Hospital | `/hospital/requests`, `/hospital/requests/new` | Requests with donor responses and cancel; create request with Nominatim geocoding |
| Hospital | `/hospital/find-donors` | Find donors on the Leaflet map, then Send request |
| Hospital | `/hospital/inventory` | Inventory by group, low-stock and expiry alerts, add/issue/discard batch |
| Hospital | `/hospital/appointments` | Appointments with Record Donation |
| Hospital | `/hospital/camps`, `/hospital/reports` | Camps with registrations and attendance; hospital reports |
| Admin | `/admin/users` | Users: search, block/unblock, change role, add, delete; pending hospitals panel |
| Admin | `/admin/hospitals`, `/admin/feedback`, `/admin/reports` | Hospital verification, feedback approval, reports dashboard with charts |

## REST API

All routes are under `/api` and use JSON. Enums are sent and returned as strings. `POST /api/auth/login` sets the Identity cookie that the other calls use. A broken business rule returns `400` with a problem-details body, a missing login returns `401`, and the wrong role returns `403`.

| Method | Route | Role |
|--------|-------|------|
| POST | `/api/auth/register`, `/api/auth/login`, `/api/auth/logout` | anonymous |
| GET | `/api/donors/me` · PUT `/api/donors/me/availability` | Donor |
| GET | `/api/hospitals` (verified hospitals) | anonymous |
| GET | `/api/requests?scope=mine\|matching\|urgent\|open` · GET `/api/requests/{id}` | any |
| POST | `/api/requests` · POST `/api/requests/{id}/cancel` | Hospital |
| GET | `/api/requests/{id}/responses` · GET `/api/requests/{id}/matches` | Hospital |
| POST | `/api/requests/{id}/responses` `{ "accept": true }` · DELETE `/api/requests/{id}/responses/me` | Donor |
| GET | `/api/appointments` · `/api/appointments/slots?hospitalId=&date=` · `/api/appointments/forecast?hospitalId=&date=` | signed in |
| POST | `/api/appointments` · PUT `/api/appointments/{id}` · DELETE `/api/appointments/{id}` | Donor |
| GET | `/api/donations` · POST `/api/donations` | Donor (own history) / Hospital (record) |
| GET/POST | `/api/inventory` · POST `/api/inventory/{id}/consume` | Hospital |
| GET | `/api/camps` · POST `/api/camps` (Hospital) · POST/DELETE `/api/camps/{id}/register` (Donor) | — |
| GET | `/api/notifications` · POST `/api/notifications/{id}/read` | signed in |
| GET | `/api/admin/hospitals/pending` · POST `/api/admin/hospitals/{id}/verify` · `/reject` | Admin |
| GET | `/api/reports/summary` | Admin |
| GET/PUT | `/api/recipients/me` · GET/POST `/api/recipients/me/requests` · POST `/api/recipients/me/requests/{id}/cancel` · GET `/api/recipients/me/supply` | Recipient |
| GET | `/api/blood-cp` | anonymous |
| POST/GET | `/api/accidents` · GET `/api/accidents/mine` · GET `/api/accidents/heatmap?days=&minSeverity=` · POST `/api/accidents/{id}/status` (Admin) | signed in |
| GET | `/api/ai/forecast/accidents` (signed in) · `/api/ai/forecast/demand` · `/api/ai/resource-plan` (Admin, Hospital) | — |
| GET/POST | `/api/ai/disease/models` · POST `/api/ai/disease/anemia` · POST `/api/ai/disease/diabetes` | anonymous (saved to history when signed in) |
| GET/POST | `/api/agents` · `/api/agents/runs` · `/api/agents/runs/{id}` · POST `/api/agents/runs` `{ "goal": "..." }` | Admin, Hospital |

Example:

```powershell
$s = New-Object Microsoft.PowerShell.Commands.WebRequestSession
Invoke-RestMethod http://localhost:5080/api/auth/login -Method Post -ContentType application/json -Body '{"email":"ayesha@mail.com","password":"Donor@123"}' -WebSession $s
Invoke-RestMethod http://localhost:5080/api/donors/me -WebSession $s
```

## Tests

`tests/BloodLink.Tests` contains:

- the compatibility matrix
- Haversine distances
- 90-day eligibility
- the 2-hour reschedule/cancel rule
- request status transitions and expiry
- inventory flags
- Blood CP rules (plasma, population shares, live availability)
- the logistic regression and both disease models (accuracy on held-out data, high/low risk cases)
- the accident-risk model (rates, weather rules, hotspots) and the rule-based resource manager (R2–R6)
- accident reports (location, agent hand-off, rejected reports), recipient requests, the agent orchestrator with the rule-based planner, and the demand forecast
- service tests on EF InMemory: matching filters, notifying donors, accept flow, auto-expiry, slot booking and double-booking, recording a donation, no-shows, inventory overview
