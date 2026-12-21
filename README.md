# SecureFileUpload

SecureFileUpload is a proof of concept for accepting uploads, inspecting them in the background, and making approved originals available to their owners. The initial release will support PDFs only. The original bytes will be preserved throughout inspection, and a file will be available for download only after every required check succeeds.

## Current status

The ASP.NET Core API and React app support signing in, restoring the session on a page refresh, and signing out. ASP.NET Core Identity stores the accounts in SQLite. The API migrates the database at startup and uses HTTPS-only, HttpOnly session cookies and CSRF tokens for sign-in and sign-out.

## Prerequisites

- .NET 10 SDK
- Node.js 22.12 or newer with npm
- Visual Studio 2026 with the ASP.NET and web development workload if you prefer to run the API from Visual Studio

## Run locally

From the repository root, trust the ASP.NET Core development certificate and export it for Vite. The local certificate and private key stay in the ignored `.certs` directory.

```powershell
dotnet dev-certs https --trust
New-Item -ItemType Directory -Force .certs | Out-Null
dotnet dev-certs https --export-path .certs/localhost.pem --format PEM --no-password
```

Start the API with demo seeding explicitly enabled.

```powershell
$env:DemoAccounts__Enabled = 'true'
dotnet run --project backend/src/SecureFileUpload.Api --launch-profile https
```

For Visual Studio, open `backend/SecureFileUpload.slnx`, set `SecureFileUpload.Api` as the startup project, and select the `https` launch profile. Set `DemoAccounts__Enabled=true` in the local launch environment if you want demo accounts.

In a second terminal, run the frontend from the repository root.

```powershell
cd frontend
npm.cmd ci
npm.cmd run dev
```

Open the HTTPS URL printed by Vite, typically `https://localhost:5173`. Vite proxies API requests to `https://localhost:7283` using the exported development certificate.

| Role | Email | Password |
| --- | --- | --- |
| User | `user@example.test` | `DemoUser!2026` |
| Admin | `admin@example.test` | `DemoAdmin!2026` |

Use these known demo credentials on a local instance only. The default database is `.local/secure-file-upload.db` at the repository root. Set `Storage__Root` to an absolute path to use a separate data directory. Turning seeding off leaves any existing accounts in that database.

## Upload and quarantine

Sign in and choose a PDF in the upload form. The API accepts one file per request and checks the .pdf extension and PDF header before storing it. The default file limit is 25 MiB. Set the API environment variable `Uploads__MaxBytes` to a byte count to change it.

The original bytes are stored in the private `quarantine` subdirectory of the storage root using generated names. Each accepted upload has a pending record in SQLite. The User can view their own uploads, and the Admin can view all records. Downloads become available in a later slice, after inspection is implemented.

Run a single application instance for each storage root. At startup the API removes incomplete staging files and private files without a corresponding database record.

## Inspection worker

The API processes one upload at a time. SQLite records pending work, attempts, and outcomes. The in-process Channel wakes the worker immediately after an upload commits, and polling finds due work even after a missed wakeup. Interrupted attempts count toward the three-attempt limit.

The worker needs both a PDF inspector and a malware scanner. Until both are registered, uploads stay pending. A policy rejection is recorded before the worker deletes the quarantined file. If cleanup is interrupted, the next worker run retries it. Operational failures keep the bytes private and end in Inspection Failed when all three attempts are exhausted.

`Inspection__PollInterval`, `Inspection__RetryDelay`, and `Inspection__AttemptTimeout` configure worker timing with .NET time spans such as `00:00:02`. Downloads are still pending the release slice.

## Verify

From the repository root:

```powershell
dotnet test backend/SecureFileUpload.slnx
cd frontend
npm.cmd ci
npm.cmd test
npm.cmd run lint
npm.cmd run build
```

To smoke-test sign-in, use each demo account, refresh and verify that the email and role still appear, then sign out and refresh again. In an authenticated browser tab, `/api/auth/admin` returns 204 for the Admin and 403 for the User. An anonymous session lookup returns 401.

## Project layout

```text
backend/
  SecureFileUpload.slnx
  src/SecureFileUpload.Api/
  tests/SecureFileUpload.UnitTests/
  tests/SecureFileUpload.IntegrationTests/
frontend/
  src/
```

## Planned architecture

SQLite tracks pending uploads and private local storage holds the original bytes. A background worker processes pending uploads independently of the browser. SignalR will notify the React frontend when an authorized upload's status changes.

Inspection providers will be replaceable independently. The proof of concept will use one self-hosted provider per inspection role. Provider choices and setup will be documented here once confirmed. The full demo will run with Docker Compose, with a separate Windows development path for running the API and frontend directly.
