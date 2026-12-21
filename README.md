# SecureFileUpload

SecureFileUpload is a proof of concept for accepting uploads, inspecting them in the background, and making approved originals available to their owners. The initial release will support PDFs only. The original bytes will be preserved throughout inspection, and a file will be available for download only after every required check succeeds.

## Current status

The repository contains the ASP.NET Core API and React starter projects, plus separate xUnit unit and integration test projects. The API and frontend run separately at this stage. Authentication, upload quarantine, inspection, and real-time status updates are planned features.

## Prerequisites

- .NET 10 SDK
- Node.js 22.12 or newer with npm
- Visual Studio 2026 with the ASP.NET and web development workload if you prefer to run the API from Visual Studio

## Run locally

From the repository root, trust the ASP.NET Core development certificate and start the API:

```powershell
dotnet dev-certs https --trust
dotnet run --project backend/src/SecureFileUpload.Api --launch-profile https
```

In Visual Studio, open `backend/SecureFileUpload.slnx`, set `SecureFileUpload.Api` as the startup project, and select the `https` launch profile. Use the URL printed by the API to confirm it started.

In a second terminal, run the frontend from the repository root:

```powershell
cd frontend
npm.cmd ci
npm.cmd run dev
```

Open the local URL printed by Vite.

## Verify the scaffold

From the repository root:

```powershell
dotnet test backend/SecureFileUpload.slnx
cd frontend
npm.cmd ci
npm.cmd run lint
npm.cmd run build
```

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

The feature-organized API will use ASP.NET Core Identity with cookies, SQLite for upload status and pending scan work, and private local storage for file contents. A background worker will process pending uploads independently of the browser. SignalR will notify the React frontend when an authorized upload's status changes.

Inspection providers will be replaceable independently. The proof of concept will use one self-hosted provider per inspection role. Provider choices and setup will be documented here once confirmed. The full demo will run with Docker Compose, with a separate Windows development path for running the API and frontend directly.
