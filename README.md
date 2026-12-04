# AeroAuth.Api

ASP.NET Core (.NET 8) Web API for the QA Authorization Management Portal. SQL Server with Dapper, JWT bearer authentication, Swagger.

## Run it in VS Code

The portal has two build surfaces:

- **Frontend:** the static HTML, CSS and JavaScript in `wwwroot`. Run **Tasks: Run Task > Frontend: build** to stage it in `dist/frontend`. No Node.js build step is required.
- **Backend:** the ASP.NET Core API and static-file host in `AeroAuth.Api.csproj`. Run **Tasks: Run Task > Backend: build** to compile it, or **Backend: watch** to run it with hot reload.
- **All: build** runs both build tasks in sequence.

In development, the backend serves the live files directly from `wwwroot` at `http://localhost:5080`; `dist/frontend` is the separable staged build output.

1. Install the .NET 8 SDK and SQL Server (Developer or Express). In VS Code, install the recommended extensions when prompted (C# Dev Kit, REST Client, SQL Server).
2. Create the database. In the SQL Server extension (or SSMS) run, in order (SQL Server 2016 SP1 or later):
   - `database/01_schema.sql`
   - `database/02_dev_seed.sql` (sample organizations, users, trainer, approvals)
   - `database/03_auth_and_users.sql` (password hashes, lockout, logout and password-reset tables, migration tracking)
   - `database/04_audit_notifications_settings.sql` (general audit log, notifications, settings, remarks)
   - `database/05_review_workflow_certificates.sql` (Returned status, review history, scope review, certificate history, attendance)
   - `database/06_domain_extensions.sql` (extra columns on existing tables)
   - `database/07_views.sql` (authorization status, CAASL status, audit trail, review queue)
   - `database/08_dev_seed_passwords.sql` (DEVELOPMENT ONLY: sets the password `AeroAuth#Dev2026` on the four seed users)
   - `database/09_trainer_nominations.sql` (trainer nomination review gate and numbered authorization letters)

   Scripts 03 to 07 and 09 are safe to re-run and never delete data. Each records itself in `dbo.SchemaMigrations`
   and checks its prerequisites. With sqlcmd add `-b` so it stops on the first error. Validate schema changes on a
   throw-away database before applying them to a shared environment.
3. Check `ConnectionStrings:AeroAuth` in `appsettings.json`. For SQL login instead of Windows login use:
   `Server=localhost;Database=AeroAuthDb;User Id=sa;Password=...;TrustServerCertificate=True;`
4. Store your own JWT signing key (32+ characters) instead of the development one:
   ```
   dotnet user-secrets init
   dotnet user-secrets set "Jwt:Key" "<a long random value>"
   ```
5. Press F5 (launch profile "AeroAuth.Api (Development)") or run `dotnet run`. Swagger opens at http://localhost:5080/swagger.
6. Open `AeroAuth.Api.http` and click **Send Request** on the numbered requests, top to bottom.

## Sign in (development)

`POST /api/auth/dev-login` with `{ "identity": "admin@aeroauth.local" }` returns a token. Seed identities:

| Identity | Role | Organization |
|---|---|---|
| admin@aeroauth.local | AdminQA | none |
| viewer@aeroauth.local | InternalQA (read-only) | none |
| gat.user@aeroauth.local | ExternalAMO | GAT |
| asm.user@aeroauth.local | ExternalAMO | ASM |

In Swagger, click Authorize and paste the token. The dev login returns 404 outside the Development environment.

## Endpoints

| Area | Endpoints | Who |
|---|---|---|
| Auth | `POST /api/auth/dev-login`, `GET /api/auth/me` | anyone / signed in |
| Organizations, stations | `GET/POST /api/organizations`, `GET/POST /api/stations` | read: all (AMO sees its own), write: Admin QA |
| Staff | `GET /api/staff`, `GET /api/staff/{id}`, `POST /api/staff` | read: all (scoped), create: Admin QA, AMO |
| Staff admin | `PATCH /api/staff/{id}`, `POST /api/staff/{id}/freeze`, `POST /api/staff/{id}/unfreeze` | Admin QA |
| Training | `GET /api/training-sessions`, `GET .../{id}`, `POST /api/training-sessions`, `POST .../{id}/acknowledgments` | read: all (scoped), write: Admin QA, AMO |
| Trainer nominations | `GET/POST /api/trainer-nominations`, `GET .../{id}/letter` | read: all (scoped), submit: Admin QA, AMO |
| Training materials | `GET/POST /api/training-materials`, `PATCH .../{id}/current` | read: all, write: Admin QA |
| Review | `GET /api/review/queue`, `PUT /api/review/{staff, training-session or TrainerNomination}/{id}` | queue: Admin and Internal QA, decide: Admin QA |
| CAASL | `GET /api/caasl-approvals`, `.../expiring?days=90`, `POST`, `POST .../{id}/discontinue`, `GET/POST .../{id}/remarks` | read: all (scoped), write: Admin QA |
| Audit | `GET /api/audit` | Admin and Internal QA |
| Register | `POST /api/reports/certifying-staff-register` | Admin QA |
| Reference lists | `GET/POST /api/reference/{aircraft-types or issuing-naas or freeze-reasons}`, `PATCH .../{id}/active` | read: all, write: Admin QA |

## How the main rules are enforced

- **Tenant isolation:** `ICurrentUser.ScopeOrganization` is called by every query that returns tenant data. For an External AMO user it always returns the organization from the signed-in token and ignores any `organizationId` the client sends. It fails closed if the token has no organization. A record from another organization returns 404. The database adds a second layer: composite foreign keys reject a station, trainer, session or attendee from a different organization.
- **Review gate:** new staff, training sessions and trainer nominations are saved as Pending. Decisions only match rows that are still Pending, so a second reviewer gets 409 instead of overwriting the first. Rejecting needs a comment. Approving a session numbers one certificate per attendee; approving a trainer nomination marks the staff member as a trainer and issues an organization/year-scoped letter number through `usp_GetNextCounter`. The letter has a printable portal view; PDF archiving remains a production follow-up.
- **Audit:** freeze, unfreeze and direct edits write to `AdminActionsLog` in the same transaction as the change. A freeze needs an active freeze reason. The table cannot be updated or deleted (triggers and a DENY on the app role).
- **Scheduled expiry:** `CaaslExpiryWorker` runs daily at `ExpiryWorker:UtcHour`, sends reminders (every `ReminderRepeatDays` within `ReminderWindowDays`) and stop-work notices, and records what it sent so a missed run catches up.

## Before production

- Replace the dev login with your organization's identity provider (Entra ID or similar). Keep the `sub`, `role` and `org` claims, or look the user up in `dbo.Users` on each request, and check `IsActive` there.
- Replace `LogNotifier` with a real mail sender and add certificate and letter PDF generation and archiving. Training material records currently store a file path; upload and retention need a production storage service.
- Use a SQL login with only the `AeroAuthApp` role, keep secrets in user-secrets or a vault, enable HTTPS and set real CORS origins.
- Not built yet: certificate resend and void, station history report, training material upload, monthly staff verification. These follow the same patterns.

# AeroAuth Interface

<img width="1730" height="869" alt="Screenshot 2026-12-02 151602" src="https://github.com/user-attachments/assets/a4b5c17c-d27f-4f1f-8997-4a4fbd7c6f07" />
<img width="1738" height="872" alt="Screenshot 2026-12-02 151648" src="https://github.com/user-attachments/assets/391d6aed-34a7-4ee4-80bd-1fff62d624d4" />
<img width="1722" height="871" alt="Screenshot 2026-12-02 151703" src="https://github.com/user-attachments/assets/03fde1f0-1007-4a0c-862c-b23ab6959290" />
<img width="1738" height="872" alt="Screenshot 2026-12-02 151730" src="https://github.com/user-attachments/assets/639dd6e9-d3fb-4c54-a282-cc582d912e4c" />
<img width="1720" height="868" alt="Screenshot 2026-12-02 151805" src="https://github.com/user-attachments/assets/fe16bd9a-6e59-4e23-8757-3d71eeafe802" />
<img width="1712" height="872" alt="Screenshot 2026-12-02 151822" src="https://github.com/user-attachments/assets/060780bf-647a-45d5-93cf-0901e2e4bded" />
<img width="1718" height="866" alt="Screenshot 2026-12-02 151845" src="https://github.com/user-attachments/assets/1ca25a20-e5fe-4719-9f59-6c9526708b6b" />
<img width="1724" height="873" alt="Screenshot 2026-12-02 151902" src="https://github.com/user-attachments/assets/acc24c92-2623-4da4-887a-da3c77986fbe" />
<img width="1732" height="876" alt="Screenshot 2026-12-02 151919" src="https://github.com/user-attachments/assets/806db344-34be-43b8-82c2-38eec1dc57d1" />











