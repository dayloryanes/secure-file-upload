# SecureFileUpload architecture

SecureFileUpload is a single-instance proof of concept for receiving PDFs, inspecting them asynchronously, and releasing the original bytes after both providers pass. SQLite is the source of truth for identity, ownership, pending work, and inspection verdicts. The filesystem holds the original bytes separately.

## Components and deployment

```mermaid
flowchart LR
    Browser["Browser · React and TanStack Query"]
    subgraph App["App container · ASP.NET Core"]
        API["Kestrel · Identity, upload API, SignalR"]
        Wakeup["In-process channel"]
        Worker["Background inspection worker"]
        Qpdf["qpdf subprocess"]
    end
    subgraph Data["Persistent app volume"]
        SQLite[("SQLite · identities, records, verdicts")]
        Originals[("Private files · staged and original PDFs")]
        Keys[("Data Protection keys")]
    end
    Clam["Scanner container · ClamAV"]
    Signatures[("Persistent scanner signatures")]

    Browser -->|HTTPS REST| API
    API -->|SignalR invalidation| Browser
    API -->|Identity and upload records| SQLite
    API -->|Stage originals and serve approved bytes| Originals
    API -->|Protect session and CSRF cookies| Keys
    API -->|Signal after commit| Wakeup
    Wakeup -->|Wake worker| Worker
    Worker -->|Poll and update verdicts| SQLite
    Worker -->|Read originals and remove rejected bytes| Originals
    Worker -->|Inspect PDF structure and policy| Qpdf
    Worker -->|Stream original bytes via INSTREAM| Clam
    Clam --> Signatures
```

| Component | Responsibility |
| --- | --- |
| React, TanStack Query, and SignalR client | Render the session and upload list, submit one PDF per request, and refetch status after a notification or reconnect. |
| ASP.NET Core and EF Core | Serve the built frontend in Compose, authenticate callers, enforce upload and download rules, and persist Identity and upload data. |
| Inspection worker | Process one upload at a time, persist attempts and outcomes, and recover work and rejected-file cleanup after restart. |
| qpdf and ClamAV | Inspect PDF structure and document policy, then scan original bytes for malware. Each provider has its own interface and configuration. |

[Compose](compose.yaml) publishes the app on loopback over HTTPS. The app holds SQLite, PDF bytes, and session-protection keys in the `app-data` volume. ClamAV uses a separate signature volume and is reached through the Compose network on TCP port 3310. A short-lived certificate service copies the local TLS certificate and key into a separate volume for Kestrel. With the [Windows development overlay](compose.dev.yaml), Vite proxies HTTPS API and WebSocket traffic to the native API, and the scanner is available on loopback. [Setup and configuration](README.md#run-with-docker-compose)

## Upload and inspection lifecycle

1. **Accept.** An authenticated caller sends `POST /api/uploads` with one multipart file and a CSRF token. The API enforces the configured size limit, checks the file extension and PDF signature, and streams the bytes into a private staging file under a generated ID.
2. **Persist.** The API moves the staged file to its generated original-file path and commits a `Pending` record with the owner ID, display name, byte count, and creation time. It returns HTTP 202 after the commit. Startup reconciliation deletes leftover staging files and original files that have no matching record in SQLite.
3. **Inspect.** The in-process channel wakes the worker shortly after the upload commits. Periodic polling finds durable work even when a wakeup is missed. The worker records each attempt in SQLite, runs qpdf against the original, and streams the same original to ClamAV if qpdf passes. qpdf runs with bounded output, and the worker passes a cancellation deadline to both providers.
4. **Record the outcome.** Both providers must pass for the worker to record `Approved`. Policy rejection or malware detection produces `Rejected`. Timeouts, unavailable providers, and incomplete results are retried up to three total attempts. Exhaustion produces `InspectionFailed`.
5. **Notify and release.** The worker commits the verdict before publishing a SignalR notification. Approved originals stay in private storage and are streamed through the download endpoint only after authorization.

```mermaid
stateDiagram-v2
    state "Inspection failed" as InspectionFailed
    [*] --> Pending: Upload committed
    Pending --> Inspecting: Worker claims due work
    Inspecting --> Approved: Both providers pass
    Inspecting --> Rejected: Policy or malware rejection
    Inspecting --> Pending: Unavailable or interrupted, attempts remain
    Inspecting --> InspectionFailed: Attempt limit reached
```

A rejected verdict is committed before the original is deleted. A cleanup flag lets the worker retry deletion after errors or restart. Approved and failed-inspection bytes remain private on disk. If the API restarts during inspection, the worker recovers the recorded `Inspecting` work and counts the interrupted attempt toward the limit. With inspection disabled, uploaded files stay pending until both providers are enabled and the API restarts. The default poll interval is one second, the retry delay is two seconds, and each inspection attempt has a 60-second deadline. [Worker implementation](backend/src/SecureFileUpload.Api/Inspection/InspectionWorker.cs)

## Authorization and live status

- **Session.** ASP.NET Core Identity issues a Secure, HttpOnly session cookie. Login, logout, and upload validate the `X-CSRF-Token` header. The React client obtains that token from `GET /api/auth/csrf`.
- **Visibility.** `GET /api/uploads` scopes regular Users to their own records and gives Admins the cross-user list, including Owner IDs. SignalR requires authentication, checks the origin when supplied, and sends an invalidation event to the owner and Admin group. The client fetches fresh state over REST.
- **Download.** `GET /api/uploads/{id}/download` applies the same role and ownership scope, then requires an approved verdict and an available original of the recorded length. The endpoint streams those bytes as a PDF attachment. Owners can download their own approved PDFs. Admins can download approved PDFs from any owner. [Endpoint implementation](backend/src/SecureFileUpload.Api/Uploads/UploadEndpoints.cs)

## Operational boundaries

- One API process owns each storage root through an exclusive filesystem lock. SQLite and the private file store sit under that root, outside the public web root.
- The local data and certificate volumes contain private material. Windows protects persisted Data Protection keys with DPAPI. In Compose, filesystem permissions protect the private application volume.
- Inspection is PDF-only and depends on the document policy, scanner configuration, and current signatures. Failed inspections retain their private bytes until operational cleanup.
- The backend integration tests cover upload validation, authorization, restart recovery, provider outcomes, and original-byte equality. Playwright and Linux CI cover the HTTPS browser flow against the real Compose stack and persistence after application container recreation. [Verification workflow](.github/workflows/verification.yml)
