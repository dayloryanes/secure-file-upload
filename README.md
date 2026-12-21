# SecureFileUpload

Sign in, upload a PDF, and watch its inspection status update in the browser. When both checks pass, the owner and Admins can download the original PDF. This repository is a local proof of concept.

- [Architecture](ARCHITECTURE.md) shows how the browser, API, storage, and scanners fit together.
- [Technical walkthrough](TECHNICAL-WALKTHROUGH.md) follows a PDF from upload through live status and approved download, and explains the packages behind each step.

## Choose how to run it

| Setup | What you need on the host | Where the PDF tools run | Open |
| --- | --- | --- | --- |
| [Full Docker Compose](#run-with-docker-compose) | Docker with Compose v2 and Linux containers. On Windows, the .NET 10 SDK for the certificate. On Linux or macOS, OpenSSL. | Docker downloads qpdf during the build and pulls the ClamAV image. | `https://localhost:8443` |
| [Windows development with a Docker scanner](#develop-on-windows-with-a-docker-scanner) | .NET 10 SDK, Node.js 24, and Docker with Compose v2 and Linux containers. | PowerShell sets up qpdf on Windows. Docker pulls and runs ClamAV. | `https://localhost:5173` |
| [Windows development without Docker](#develop-on-windows-without-docker) | .NET 10 SDK and Node.js 24 on x64 Windows. | PowerShell sets up qpdf and ClamAV on Windows. | `https://localhost:5173` |

## Set up HTTPS on Windows

Run this once from the repository root. If you already trust your ASP.NET Core development certificate on this Windows account, skip the first line. The other two lines export the existing certificate and its key for Docker or Vite. If you already exported the same certificate in this checkout, reuse those files.

```powershell
dotnet dev-certs https --trust
New-Item -ItemType Directory -Force .certs | Out-Null
dotnet dev-certs https --export-path .certs/localhost.pem --format PEM --no-password
```

You can check trust without changing it by running `dotnet dev-certs https --check --trust`. Adding trust persists in your Windows user certificate store. The export uses the valid certificate from that store when one exists and writes `localhost.pem` and `localhost.key` to the ignored `.certs` directory. Keep the private key local. Re-export if you replace the development certificate or delete the files. [Microsoft’s .NET certificate command reference](https://learn.microsoft.com/dotnet/core/tools/dotnet-dev-certs)

## Run with Docker Compose

Allow at least 5 GiB of memory for Docker. On Windows, complete the [HTTPS setup](#set-up-https-on-windows), then run this from the repository root:

```powershell
$env:SFU_DEMO_ACCOUNTS = 'true'
docker compose up --build -d --wait --wait-timeout 300
```

On Linux or macOS, create the certificate and start the stack from the repository root:

```bash
mkdir -p .certs
openssl req -x509 -newkey rsa:2048 -sha256 -days 365 -noenc -subj /CN=localhost \
  -addext subjectAltName=DNS:localhost -keyout .certs/localhost.key -out .certs/localhost.pem
SFU_DEMO_ACCOUNTS=true docker compose up --build -d --wait --wait-timeout 300
```

Open **https://localhost:8443** when the app and scanner are healthy. On the first start, ClamAV downloads its signatures. If you generated the certificate with OpenSSL, trust the public certificate in your local browser’s trust store. To check the endpoint from PowerShell, run `curl.exe --fail --cacert .certs/localhost.pem https://localhost:8443/healthz`. Use `curl` in place of `curl.exe` on Linux or macOS. Set `SFU_HTTPS_PORT` before starting Compose if you need a different host port.

On subsequent runs, reuse the certificate files and rerun the start command. Use `docker compose down` to stop the stack and keep its data. The `app-data` volume holds SQLite, private PDFs, and application session keys. Other volumes hold the scanner signatures and the container’s certificate copies. `docker compose down --volumes` deletes these volumes, including demo accounts and uploads.

## Develop on Windows with a Docker scanner

On x64 Windows, install the .NET 10 SDK and Node.js 24, and start Docker with Linux containers enabled. Complete the [HTTPS setup](#set-up-https-on-windows) and run [Set up qpdf on Windows](#set-up-qpdf-on-windows). From the repository root, start the ClamAV container:

```powershell
docker compose -f compose.yaml -f compose.dev.yaml up -d --wait --wait-timeout 300 scanner
```

The first start may take a few minutes while ClamAV downloads its signatures. Once Compose reports the scanner healthy, continue with [Start the Windows API and frontend](#start-the-windows-api-and-frontend). The API connects to `127.0.0.1:3310`. To stop the scanner and keep its signatures, run `docker compose -f compose.yaml -f compose.dev.yaml stop scanner`.

## Develop on Windows without Docker

On x64 Windows, install the .NET 10 SDK and Node.js 24. Complete the [HTTPS setup](#set-up-https-on-windows), run [Set up qpdf on Windows](#set-up-qpdf-on-windows), and return here to set up ClamAV. Run the following commands in PowerShell from the project folder. [ClamAV release](https://github.com/Cisco-Talos/clamav/releases/tag/clamav-1.5.5)

If you already have `clamav-1.5.5.win.x64.zip`, put it in `.scratch/downloads` to reuse it.

```powershell
New-Item -ItemType Directory -Force -Path '.scratch/downloads', '.scratch/clamav' | Out-Null

$clamavZip = '.scratch/downloads/clamav-1.5.5.win.x64.zip'

if (!(Test-Path -LiteralPath $clamavZip)) {
    Invoke-WebRequest -UseBasicParsing -ErrorAction Stop `
        -Uri 'https://github.com/Cisco-Talos/clamav/releases/download/clamav-1.5.5/clamav-1.5.5.win.x64.zip' `
        -OutFile "$clamavZip.partial"
    Move-Item -LiteralPath "$clamavZip.partial" -Destination $clamavZip -ErrorAction Stop
}

tar.exe -xf $clamavZip -C .scratch/clamav --strip-components 1
if ($LASTEXITCODE -ne 0) { throw 'Could not extract the ClamAV ZIP.' }

Test-Path .scratch/clamav/freshclam.exe
Test-Path .scratch/clamav/clamd.exe
```

Once both checks return `True`, continue in the same terminal to create the scanner configs and download signatures. The config uses loopback and the API’s default port, `3310`. [ClamAV signature management](https://docs.clamav.net/manual/Usage/SignatureManagement.html)

```powershell
Set-Location .scratch/clamav
$db = (New-Item -ItemType Directory -Force database).FullName

$freshclamConfig = @"
DatabaseDirectory $db
DatabaseMirror database.clamav.net
"@

$clamdConfig = @"
DatabaseDirectory $db
Foreground yes
TCPAddr 127.0.0.1
TCPSocket 3310
ScanPDF yes
HeuristicAlerts yes
AlertExceedsMax yes
StreamMaxLength 32M
MaxFileSize 32M
MaxScanSize 128M
MaxScanTime 45000
MaxRecursion 12
MaxFiles 1000
MaxThreads 2
MaxQueue 8
ReadTimeout 30
CommandReadTimeout 10
"@

[IO.File]::WriteAllText((Join-Path $PWD.Path 'freshclam-local.conf'), $freshclamConfig)
[IO.File]::WriteAllText((Join-Path $PWD.Path 'clamd-local.conf'), $clamdConfig)
.\freshclam.exe --config-file=.\freshclam-local.conf
```

Once `freshclam` finishes successfully, start ClamAV from the same directory and leave the terminal running:

```powershell
.\clamd.exe --config-file=.\clamd-local.conf
```

Continue with [Start the Windows API and frontend](#start-the-windows-api-and-frontend). On later runs, open PowerShell in the project folder, run `Set-Location .scratch/clamav`, and start `clamd` again. Run `freshclam` from that directory when you need to update signatures. Ctrl+C stops the foreground scanner.

## Set up qpdf on Windows

Run this block once from the project folder for either Windows development setup. If you already have `qpdf-12.4.4-msvc64.zip`, put it in `.scratch/downloads` to reuse it. [qpdf release](https://github.com/qpdf/qpdf/releases/tag/v12.4.4)

```powershell
New-Item -ItemType Directory -Force -Path '.scratch/downloads', '.scratch/qpdf' | Out-Null

$qpdfZip = '.scratch/downloads/qpdf-12.4.4-msvc64.zip'

if (!(Test-Path -LiteralPath $qpdfZip)) {
    Invoke-WebRequest -UseBasicParsing -ErrorAction Stop `
        -Uri 'https://github.com/qpdf/qpdf/releases/download/v12.4.4/qpdf-12.4.4-msvc64.zip' `
        -OutFile "$qpdfZip.partial"
    Move-Item -LiteralPath "$qpdfZip.partial" -Destination $qpdfZip -ErrorAction Stop
}

tar.exe -xf $qpdfZip -C .scratch/qpdf --strip-components 1
if ($LASTEXITCODE -ne 0) { throw 'Could not extract the qpdf ZIP.' }

.\.scratch\qpdf\bin\qpdf.exe --version
```

Once qpdf prints its version, return to [Windows with a Docker scanner](#develop-on-windows-with-a-docker-scanner) or [Windows without Docker](#develop-on-windows-without-docker) to finish setting up the scanner.

## Start the Windows API and frontend

In a new PowerShell terminal at the repo root, start the API. Use your actual qpdf path if it differs from the example.

```powershell
$env:DemoAccounts__Enabled = 'true'
$env:Inspection__Enabled = 'true'
$env:Inspection__Qpdf__Executable = (Resolve-Path '.scratch/qpdf/bin/qpdf.exe').Path

dotnet run --project backend/src/SecureFileUpload.Api --launch-profile https
```

Both scanner setups above use `3310`. If your existing Windows ClamAV config uses another port, such as `13310`, set `$env:Inspection__ClamAv__Port = '13310'` before starting the API. If you only want to explore sign-in and uploads, you can omit the inspection settings and skip the scanner. Uploads will remain **Pending**.

In a second terminal at the repo root, start Vite:

```powershell
Set-Location frontend
npm.cmd ci
npm.cmd run dev
```

Open **https://localhost:5173**. Vite forwards API and WebSocket traffic to `https://localhost:7283`. Visual Studio users can open `backend/SecureFileUpload.slnx` and use the API’s `https` profile with the same settings.

Run `npm.cmd ci` on the first checkout, after a lockfile change, or when `node_modules` is missing. It installs locked frontend dependencies locally, including Vite. For later starts, run only `npm.cmd run dev`. Start the scanner and API again as needed. Repeat the `$env:` settings in a new backend terminal. Stop the API and Vite with Ctrl+C.

## Try the demo

| Role | Email | Password |
| --- | --- | --- |
| User | `user@example.test` | `DemoUser!2026` |
| Admin | `admin@example.test` | `DemoAdmin!2026` |

Sign in as the demo User, upload one ordinary PDF, and watch the status change. When it reaches **Approved**, use the download action to retrieve the original. Admins can see upload owners and download approved files from any owner. These credentials are for local development. Demo account creation is opt-in and idempotent. Turning it off leaves existing accounts in persisted data.

## Local settings and what stays on disk

| Scope | Settings |
| --- | --- |
| Compose inputs | `SFU_DEMO_ACCOUNTS` enables demo seeding. `SFU_HTTPS_PORT` changes the host port from `8443`. |
| Windows API | `DemoAccounts__Enabled`, `Inspection__Enabled`, and `Inspection__Qpdf__Executable` configure the demo and inspection. `Inspection__ClamAv__Host` and `Inspection__ClamAv__Port` default to `127.0.0.1:3310`. |
| Storage and sizes | `Storage__Root` accepts an absolute path for isolated data. `Uploads__MaxBytes` defaults to 25 MiB. `Inspection__ClamAv__MaxInputBytes` defaults to 32 MiB. Keep the latter aligned with the daemon’s `StreamMaxLength` and `MaxFileSize`. |
| Inspection timing | `Inspection__PollInterval`, `Inspection__RetryDelay`, and `Inspection__AttemptTimeout` default to one second, two seconds, and 60 seconds. Use .NET time spans such as `00:00:02`. |
| Frontend | Vite’s local URLs and TLS paths are in [vite.config.ts](frontend/vite.config.ts). The browser app uses relative API URLs. |

PowerShell `$env:` assignments apply to that terminal and its child processes. Close the terminal or remove a setting with a command such as `Remove-Item Env:Inspection__ClamAv__Port` before restarting the affected process. The local API writes data to `.local` by default. The portable scanner files, exported PEM files, and installed frontend dependencies remain in the checkout. npm and NuGet can also populate user-level download caches. Certificate trust and Docker storage persist independently of the terminal.

## Verify the project

The commands above start the app. Use the commands below when you want to run tests or build the frontend.

```powershell
dotnet test backend/SecureFileUpload.slnx
Set-Location frontend
npm.cmd ci
npm.cmd test
npm.cmd run lint
npm.cmd run build
```

To test your Windows setup with Playwright, leave the API and Vite ports free, start the scanner, and set the qpdf executable and any scanner address overrides in the terminal that launches Playwright. From `frontend`, install Chromium once and run the browser suite:

```powershell
npx.cmd playwright install chromium
npm.cmd run test:e2e
```

Playwright starts the API and Vite with test storage under `.scratch/e2e-data`. Set `SFU_E2E_BASE_URL` to target a running demo instead. Set `SFU_E2E_COMPOSE=1` with a running Compose demo to also test persistence after recreating the app container. `SFU_E2E_CHANNEL` can select an installed browser channel. [Playwright configuration](frontend/playwright.config.ts)

The real provider tests use `SFU_TEST_QPDF`, `SFU_TEST_CLAMAV_HOST`, and optional `SFU_TEST_CLAMAV_PORT` (default `3310`). Where permitted, `SFU_TEST_EICAR_PATH` enables the live antivirus detection check with the official [EICAR test artifact](https://www.eicar.org/download-anti-malware-testfile/). GitHub Actions provisions a fresh Linux Compose stack and runs the frontend checks, browser suite, and backend/provider tests. [Verification workflow](.github/workflows/verification.yml)
