# SecureFileUpload architecture

The app accepts a PDF, stores it privately, and checks it in the background. The browser shows the saved inspection status. Once both checks pass, authorized users can download the original PDF.

## System overview

```mermaid
flowchart TB
    Browser["React browser app"] <-->|"HTTPS API and SignalR"| Api["ASP.NET Core API"]
    Api -->|"Wakes after upload"| Worker["Background inspection worker"]
    Api --> Data[("SQLite and private PDF storage")]
    Worker --> Data
    Worker -->|"PDF structure and policy"| Qpdf["qpdf"]
    Worker -->|"Malware scan"| ClamAV["ClamAV"]
```

The API handles sign-in, upload and download rules, and live status notifications. The worker runs in the API process. SQLite stores identities, upload ownership, inspection state, and retry information. The filesystem holds the original PDF bytes under generated names. The worker finds pending work in SQLite, so a missed in-process wakeup can be recovered by polling.

## Upload and inspection lifecycle

1. **Accept the upload.** An authenticated caller sends one multipart PDF and a CSRF token. The API enforces the size limit, checks the filename extension and PDF header, and streams the bytes into a private staging file.
2. **Make the upload durable.** The API moves the file to its private original-file path and commits a `Pending` record that includes the owner, display name, size, and creation time. It wakes the worker after the commit and returns HTTP 202. At startup, reconciliation removes abandoned staging files and originals with no matching record.
3. **Inspect the original.** The worker claims the next due record in SQLite and records the attempt. It runs qpdf as a subprocess. If the PDF passes, it streams the same original bytes to ClamAV over `INSTREAM`. qpdf output is bounded, and both checks share an attempt deadline.
4. **Save the outcome.** A policy rejection or malware detection becomes `Rejected`. Both checks must pass for `Approved`. Timeouts, incomplete checks, and provider outages can be retried. The third failed attempt ends in `InspectionFailed`.
5. **Notify after the commit.** SignalR tells the upload owner and the Admin group that the upload list changed. TanStack Query then reloads the authorized list from the API. Reconnecting or refreshing the page reads the persisted record again.

```mermaid
stateDiagram-v2
    state "Inspection failed" as Failed
    [*] --> Pending: Upload saved
    Pending --> Inspecting: Worker claims it
    Inspecting --> Approved: Both checks pass
    Inspecting --> Rejected: Policy or malware rejection
    Inspecting --> Pending: Retry available
    Inspecting --> Failed: Attempts exhausted
```

If the API restarts during inspection, the worker recovers `Inspecting` records and counts the interrupted attempt toward the limit. The default poll interval is one second, the retry delay is two seconds, and the deadline is 60 seconds per attempt. With inspection disabled, uploaded files stay pending. [Worker implementation](backend/src/SecureFileUpload.Api/Inspection/InspectionWorker.cs)

A rejected verdict is saved before deleting the original. A persisted cleanup flag lets the worker retry the deletion after an error or restart. Approved originals and files whose inspection failed stay private on disk. Failed inspections have no automatic expiry.

## Sign-in, live updates, and release

| Concern | How it works |
| --- | --- |
| Session | ASP.NET Core Identity issues a Secure, HttpOnly session cookie. Login, logout, and upload validate an `X-CSRF-Token` header. |
| Upload list | Owners see their own records. Admins can see records from all accounts, including Owner IDs. |
| Live update | The authenticated SignalR hub sends `UploadsChanged` to the owner and Admin group. The event tells the browser to fetch the list again. The list endpoint applies the same authorization on refresh or reconnect. |
| Download | The download endpoint checks ownership or Admin role, an approved verdict, and an available original of the recorded length. It streams the original as a PDF attachment. |

[Session endpoints](backend/src/SecureFileUpload.Api/Authentication/SessionEndpoints.cs) · [Upload and download endpoints](backend/src/SecureFileUpload.Api/Uploads/UploadEndpoints.cs) · [SignalR hub](backend/src/SecureFileUpload.Api/Uploads/UploadStatusHub.cs)

## Deployment and storage

| Setup | App and browser | Scanner and data |
| --- | --- | --- |
| Full Compose | One app container serves the built React UI and the API on loopback HTTPS. A short-lived certificate service copies the TLS files into the app’s certificate volume. | qpdf runs in the app container. ClamAV runs on the internal Compose network and has its own signature volume. The `app-data` volume holds SQLite, original PDFs, and Data Protection keys. |
| Windows with a Docker scanner | Vite proxies API and WebSocket requests to the native HTTPS API. | qpdf runs on Windows. The Compose overlay publishes ClamAV only on loopback. App data goes to `.local` by default. |
| Windows without Docker | Same native API and Vite setup. | Windows qpdf and a loopback Windows ClamAV daemon supply the two checks. App data goes to `.local` by default. |

An exclusive filesystem lock limits each storage root to one API process. Its private files sit outside the public web root. Windows protects the persisted Data Protection keys with DPAPI. Compose relies on volume filesystem permissions. [Run instructions](README.md#choose-how-to-run-it) · [App storage](backend/src/SecureFileUpload.Api/Data/AppStorage.cs) · [Compose configuration](compose.yaml)

The demo covers PDFs only. Its inspection results depend on the supported document policy and current ClamAV signatures. For the rationale, dependency roles, and a complete demo sequence, see the [technical walkthrough](TECHNICAL-WALKTHROUGH.md).
