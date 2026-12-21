# SecureFileUpload technical walkthrough

## What the demo does

A signed-in user uploads a PDF and can go about their work while it is checked. The app keeps the PDF private, shows the current inspection status, and allows a download after both the document-policy check and the malware scan pass. An Admin can see uploads across users and download approved originals.

## Follow one PDF through the app

| Step | What happens | What makes it work |
| --- | --- | --- |
| 1. Sign in | The browser gets a session cookie. The client gets a CSRF token for protected actions such as upload. | ASP.NET Core Identity, the ASP.NET Core antiforgery service, and the React sign-in form. |
| 2. Upload | The API checks that one file was submitted, applies the 25 MiB default limit, and checks the `.pdf` extension and PDF header. It streams the original to a private file and saves a `Pending` row before returning HTTP 202. | ASP.NET Core Minimal APIs, private filesystem storage, and EF Core with SQLite. |
| 3. Check the document | The worker opens the same original with qpdf. It checks structure and applies document policy. The policy rejects structural damage, encrypted or password-protected PDFs, JavaScript, attachments, automatic actions, XFA forms, and rich media. Ordinary HTTP and HTTPS links, internal navigation, and basic fillable forms can pass this check. | A .NET background service, the qpdf executable, and the application’s PDF policy. |
| 4. Scan for malware | If qpdf passes, the worker streams the original bytes to ClamAV. Both checks must pass for `Approved`. An incomplete check, timeout, or provider failure keeps the file private and can be retried up to three total attempts. | The ClamAV daemon, its signature database, and the application’s TCP `INSTREAM` adapter. |
| 5. Update the browser | The worker saves the verdict. SignalR notifies the owner and Admin viewers that the list changed. The React app requests the current list and shows the new status. | ASP.NET Core SignalR, `@microsoft/signalr`, and `@tanstack/react-query`. |
| 6. Download | The API checks that the caller owns the upload or is an Admin, that the record is approved, and that the original is available. It streams the original PDF as an attachment. | ASP.NET Core authorization and the same private file created at upload. |

An upload can finish in **Approved**, **Rejected**, or **Inspection failed**. **Rejected** means a provider identified a policy or malware violation. **Inspection failed** means the checks could not produce a complete result within the retry limit. Both outcomes keep the file unavailable for download. Rejected originals are deleted after the verdict is recorded. Failed-inspection originals remain private.

[Upload and download code](backend/src/SecureFileUpload.Api/Uploads/UploadEndpoints.cs) · [Worker](backend/src/SecureFileUpload.Api/Inspection/InspectionWorker.cs) · [PDF policy](backend/src/SecureFileUpload.Api/Inspection/QpdfPolicy.cs) · [ClamAV adapter](backend/src/SecureFileUpload.Api/Inspection/ClamAvScanner.cs) · [Browser updates](frontend/src/useUploadUpdates.ts)

## Why these pieces are here

- **A background worker keeps upload requests short.** The API replies once it has stored the PDF and saved the pending record. SQLite keeps the work available across a restart. An in-process notification wakes the worker promptly, and periodic polling catches work if the wakeup is missed.
- **SQLite stores records. The filesystem holds PDF bytes.** SQLite tracks accounts, ownership, status, and attempts. Private files let the providers inspect the bytes and let the API stream the approved original back to the caller. This suits the demo’s single-process storage model and requires no separate database server.
- **qpdf and ClamAV provide distinct checks.** qpdf supplies structural and object information for the application’s PDF policy. ClamAV checks the file for malware using its scanner and signatures. Each provider can be substituted through its own interface.
- **SignalR makes the UI responsive.** Its event says the list changed. The client refetches the list through the authorized REST endpoint, where the persisted state is authoritative. The same path works after a reconnect or page refresh.

## Packages and tools

| Role | What the project uses |
| --- | --- |
| Browser runtime | `react` and `react-dom` render the UI. `@tanstack/react-query` caches and refetches server state. `@microsoft/signalr` connects the browser to the live status hub. |
| API runtime | ASP.NET Core on .NET 10 provides HTTPS, Minimal APIs, cookies, antiforgery, and the SignalR server. `Microsoft.AspNetCore.Identity.EntityFrameworkCore` stores accounts and roles. `Microsoft.EntityFrameworkCore.Sqlite` stores upload metadata and inspection state in SQLite. `Microsoft.AspNetCore.OpenApi` exposes the development OpenAPI document. |
| Build and schema | Vite and its React plugin serve the development frontend and produce the static bundle. TypeScript checks frontend types. `Microsoft.EntityFrameworkCore.Design` supports migration authoring. The API applies migrations at startup. |
| PDF providers | qpdf is a separate executable started by the API. ClamAV is a separate scanner daemon reached over TCP. The Docker build uses qpdf 12.4.4 and Compose uses the ClamAV 1.5.5 image. |
| Verification | xUnit, the .NET test SDK, ASP.NET Core test hosting, and the .NET SignalR client exercise the backend. Coverlet is available for coverage. Vitest, Testing Library, and jsdom exercise the React app. ESLint checks the frontend, and Playwright exercises the complete flow in a browser. |

The direct dependency declarations are in the [frontend manifest](frontend/package.json), [API project](backend/src/SecureFileUpload.Api/SecureFileUpload.Api.csproj), [integration test project](backend/tests/SecureFileUpload.IntegrationTests/SecureFileUpload.IntegrationTests.csproj), and [unit test project](backend/tests/SecureFileUpload.UnitTests/SecureFileUpload.UnitTests.csproj). The [npm lockfile](frontend/package-lock.json) records the resolved frontend versions, including transitive dependencies. For the backend graph, run `dotnet list backend/SecureFileUpload.slnx package --include-transitive` after restore.

## Show the behavior

1. Start the app using any of the [three run setups](README.md#choose-how-to-run-it).
2. Sign in as the User and upload a small, ordinary PDF. Watch the row update without manually refreshing. Inspection can finish quickly enough to skip a visible intermediate state.
3. Once the row says **Approved**, download it and refresh the browser. The saved record still shows the verdict.
4. Sign in as the Admin and show the cross-user list, including the owner and the approved download. Explain that pending, rejected, and failed inspections have no download action and the API also checks the verdict and access on the download request.

## What verification covers

The backend suite covers upload validation, access control, retries and restart recovery, and download integrity. The browser suite exercises the HTTPS flow, status updates, and access to approved originals. GitHub Actions builds a fresh Compose stack, exercises persistence across app-container recreation, and runs the backend tests with real qpdf and ClamAV. For running commands, go to the [README](README.md). For storage and deployment details, see [ARCHITECTURE.md](ARCHITECTURE.md). [Verification workflow](.github/workflows/verification.yml)
