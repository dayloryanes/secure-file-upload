# SecureFileUpload

SecureFileUpload is a local proof of concept for accepting, inspecting, and releasing PDFs. ASP.NET Core Identity provides demo sign-in, SQLite records upload and inspection state, and SignalR keeps the React upload list current. Owners and Admins can download approved original PDF attachments.

The [architecture guide](ARCHITECTURE.md) shows how the frontend, API, storage, and scanners work together, with diagrams of the system and upload lifecycle.

## Run with Docker Compose

Use Docker with the Compose v2 plugin and Linux containers. Allow at least 5 GiB of memory for Docker, including up to 4 GiB for ClamAV. The build pulls public images and qpdf, and ClamAV updates signatures from its public database mirrors.

From the repository root on Linux or macOS, generate a local HTTPS certificate and start the stack.

```bash
mkdir -p .certs
openssl req -x509 -newkey rsa:2048 -sha256 -days 365 -noenc -subj /CN=localhost \
  -addext subjectAltName=DNS:localhost -keyout .certs/localhost.key -out .certs/localhost.pem
SFU_DEMO_ACCOUNTS=true docker compose up --build -d --wait --wait-timeout 300
```

On Windows with the .NET 10 SDK, use the trusted ASP.NET Core development certificate.

```powershell
dotnet dev-certs https --trust
New-Item -ItemType Directory -Force .certs | Out-Null
dotnet dev-certs https --export-path .certs/localhost.pem --format PEM --no-password
$env:SFU_DEMO_ACCOUNTS = 'true'
docker compose up --build -d --wait --wait-timeout 300
```

Open `https://localhost:8443` after the app and scanner are healthy. For an OpenSSL-generated certificate, trust `.certs/localhost.pem` in the local browser's trust store. `curl --cacert .certs/localhost.pem https://localhost:8443/healthz` checks the HTTPS endpoint directly. Set `SFU_HTTPS_PORT` before starting Compose to choose a different local port.

| Role | Email | Password |
| --- | --- | --- |
| User | `user@example.test` | `DemoUser!2026` |
| Admin | `admin@example.test` | `DemoAdmin!2026` |

Use these known credentials on a local demo instance. Demo seeding is opt-in and idempotent. Turning seeding off leaves existing accounts in persisted data.

Compose stores SQLite, quarantined originals, and session keys in the `app-data` volume. It stores the scanner's signature database separately. Use `docker compose down` to stop the stack and keep its data. `docker compose down --volumes` also removes the local accounts, upload records, originals, certificates copied into Docker, and scanner signatures.

## Develop on Windows

Install the .NET 10 SDK, Node.js 22.12 or newer, and qpdf 12.4. Export the ASP.NET Core certificate using the Windows commands above. To run just the scanner, use the overlay from the repository root.

```powershell
docker compose -f compose.yaml -f compose.dev.yaml up -d --wait scanner
```

Start the native API. Update the qpdf path for your installation.

```powershell
$env:DemoAccounts__Enabled = 'true'
$env:Inspection__Enabled = 'true'
$env:Inspection__Qpdf__Executable = 'C:\tools\qpdf\bin\qpdf.exe'
dotnet run --project backend/src/SecureFileUpload.Api --launch-profile https
```

In a second terminal, start Vite and open the printed HTTPS URL, typically `https://localhost:5173`. Vite forwards API and WebSocket traffic to `https://localhost:7283`.

```powershell
Set-Location frontend
npm.cmd ci
npm.cmd run dev
```

The native API stores data in `.local`. Set `Storage__Root` to an absolute path to isolate it. Visual Studio users can open `backend/SecureFileUpload.slnx` and choose the API's `https` profile with the same environment variables.

## PDF policy and providers

Upload one file at a time. The API checks the `.pdf` extension and PDF header before assigning a generated name and copying the bytes to private storage. The default limit is 25 MiB. Set `Uploads__MaxBytes` to change it.

- [qpdf](https://qpdf.readthedocs.io/en/stable/) verifies structure and inspects objects without rewriting the original. It rejects structural damage, encryption and password protection, JavaScript, automatic actions, attachments, XFA, and rich media. Ordinary HTTP and HTTPS links, internal navigation, and basic fillable forms can pass.
- [ClamAV](https://docs.clamav.net/manual/Usage/ClamdProtocol.html) scans the original bytes over INSTREAM. Use a private daemon configured to scan PDFs and report supported scan limits. The provided configuration is in `deploy/clamd.conf`. Compose keeps the scanner port on its internal network. The Windows overlay publishes it on loopback.

Both checks must pass before release. When a provider times out, fails, or reports an incomplete or skipped check, the file stays private. SQLite retains pending work across restart, with up to three total attempts. The worker records policy rejection before deleting rejected bytes and retries incomplete cleanup. Inspection failures retain their private bytes.

`Inspection__Qpdf__Executable`, `Inspection__ClamAv__Host`, and `Inspection__ClamAv__Port` configure the providers. The scanner adapter streams up to 32 MiB by default. Align `Inspection__ClamAv__MaxInputBytes` with the daemon's `StreamMaxLength` and `MaxFileSize` if changing it. Worker poll, retry, and attempt timings can be set with `Inspection__PollInterval`, `Inspection__RetryDelay`, and `Inspection__AttemptTimeout`. Use .NET time spans such as `00:00:02`.

To substitute a provider, replace its `IPdfInspector` or `IMalwareScanner` registration independently. Implementations return passed, rejected, or unavailable results and honor cancellation. Run one application instance per storage root. With inspection disabled, new uploads stay pending.

## Live status and downloads

The upload list shows Pending, Inspecting, Approved, Rejected, and Inspection failed. SignalR notifies the owner and Admin viewers of changes. TanStack Query reloads the REST list after notifications and reconnects. A page refresh reads the current SQLite state.

Users can view their own records and download their own approved PDFs. Admins can view the Owner ID on every record and download approved PDFs from any owner. Every download requires an approved verdict.

## Verify

Run the backend and frontend checks from the repository root.

```powershell
dotnet test backend/SecureFileUpload.slnx
Set-Location frontend
npm.cmd ci
npm.cmd test
npm.cmd run lint
npm.cmd run build
```

To run Playwright against the Windows development setup, start the scanner, set the qpdf executable as shown above, and leave the API and Vite ports free. From `frontend`, install the Chromium test browser and run the suite. Playwright starts both application processes with isolated test storage.

```powershell
npx.cmd playwright install chromium
npm.cmd run test:e2e
```

To test a running Compose stack from `frontend`, set `SFU_E2E_BASE_URL=https://localhost:8443` before running `npm run test:e2e`. Set `SFU_E2E_COMPOSE=1` to additionally recreate the application container and verify its session, records, and original download survive. Use these tests with a local demo instance.

Set `SFU_TEST_QPDF` to the qpdf executable and `SFU_TEST_CLAMAV_HOST` to a running daemon to enable the real provider integration checks. `SFU_TEST_CLAMAV_PORT` overrides port 3310. Where the host permits the official [EICAR test artifact](https://www.eicar.org/download-anti-malware-testfile/), set `SFU_TEST_EICAR_PATH` to exercise a real detection. GitHub Actions runs the fresh Compose and Playwright checks and the real provider suite on Linux.

## Current limitations

The demo uses one app instance and one inspection worker with local storage. It accepts PDFs only and relies on the supported checks and current antivirus signatures. Quarantined inspection failures have no automatic expiry. The Linux app volume contains private originals, database records, and session keys and relies on its filesystem permissions. On Windows the session key files are protected with DPAPI.
