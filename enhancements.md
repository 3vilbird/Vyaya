# Vyaya — Future Enhancements

## 1. Local Wi-Fi Web Access (`feature/webview`)

**Status:** Planned (design & roadmap documented; not implemented yet)  
**Branch:** `feature/webview`

### Goal
Host Vyaya's expense tracker directly from the installed Android app so that when a computer and phone are on the same local Wi-Fi network, the user can open `http://<phone-ip>:<port>` in a desktop browser and perform all CRUD operations available in the mobile app — 100% offline with zero cloud backend.

### Feasibility
**Feasible.** Vyaya already separates business logic behind DI services (`IExpenseService`, `ICategoryService`, `IExpenseReportService`, `ICsvImportService`, `IExportService`, `ISmsReaderService`), so no core business logic or SQLite schema rewrite is required.

```text
Computer Browser (Chrome / Edge / Firefox)
          │  http://192.168.x.x:<port>  (Wi-Fi LAN + PIN / Token)
          ▼
Embedded HTTP Server inside Vyaya (Android)
   ├── Static Web UI (bundled in Resources/Raw/web/)
   └── JSON REST API (/api/...)
          │
          ▼
Existing Vyaya Services & DI
   ├── IExpenseService       (Expenses CRUD + search/filter)
   ├── ICategoryService      (List, search, add custom category)
   ├── IExpenseReportService (Monthly & annual summaries)
   ├── ISmsReaderService     (Pending/dismissed review queue, approve, scan)
   ├── ICsvImportService     (Upload & import PhonePe/Vyaya CSV)
   └── IExportService        (Generate CSV for browser download)
          │
          ▼
Local SQLite (vyaya_expenses.db3)  ◄──►  Phone MAUI UI (live refresh event)
```

### Recommended Tech Choices
- **HTTP Server:** Lightweight `TcpListener`-based minimal HTTP/1.1 router (zero heavy dependencies, minimal APK impact, full control over binding/streaming/trimming). Avoid embedding full ASP.NET Core/Kestrel due to size bloat and trimming/R8 friction.
- **JSON Serialization:** `System.Text.Json` **source generation** (`JsonSerializerContext`) so Release builds (`PublishTrimmed=true`, `TrimMode=partial`, `AndroidEnableProfiledAot=true`, and R8 in `src/Vyaya/Vyaya.csproj`) do not strip DTO metadata.
- **Frontend UI:** Self-contained single-page app (HTML + CSS + vanilla JS or bundled offline libs) packaged as `MauiAsset`s inside `src/Vyaya/Resources/Raw/web/`. No external CDN links; styled to match Vyaya's dark palette (`src/Vyaya/Resources/Styles/Colors.xaml`).

### Full CRUD & API Surface Mapping

| Area | Vyaya Service | Planned Endpoints |
| :--- | :--- | :--- |
| **Auth / Session** | New `ILocalWebServerService` | `POST /api/auth/login`, `POST /api/auth/logout` |
| **Dashboard / Reports** | `IExpenseReportService` | `GET /api/summary?year=&month=`, `GET /api/summary/annual?year=` |
| **Expenses CRUD** | `IExpenseService` | `GET /api/expenses` (search/category/method/status filters), `GET /api/expenses/{id}`, `POST /api/expenses`, `PUT /api/expenses/{id}`, `PATCH /api/expenses/{id}/status`, `DELETE /api/expenses/{id}` |
| **Categories** | `ICategoryService` | `GET /api/categories?q=`, `POST /api/categories` |
| **Bank SMS Review** | `ISmsReaderService` | `GET /api/sms/pending`, `POST /api/sms/{id}/approve`, `POST /api/sms/{id}/dismiss`, `POST /api/sms/restore-dismissed`, `POST /api/sms/scan` |
| **CSV Import** | `ICsvImportService` | `POST /api/csv/analyze` (upload stream), `POST /api/csv/import` |
| **Export & Stats** | `IExportService` | `GET /api/export/csv` (browser download), `GET /api/settings/stats` |

*(Destructive actions such as "Reset All Data" should remain phone-only or require confirmation on the device.)*

### Implementation Roadmap (6 Phases)
1. **Phase 1 — Core Server & Service Contract**
   - Define `ILocalWebServerService` (Start/Stop, running state, LAN URL, port, session PIN/token, connection status).
   - Build the `TcpListener` HTTP/1.1 parser/router with body size limits, query parsing, upload streaming, static asset serving, and source-generated JSON DTOs.
   - Add `DefaultLocalWebServerService` (non-Android stub) + unit tests for routing, auth, and CRUD handlers.
2. **Phase 2 — Security & Auth Layer**
   - Require a session PIN/token before serving `/api/*`.
   - Restrict incoming connections to private LAN subnets (`10.x`, `172.16–31.x`, `192.168.x`).
   - Issue `HttpOnly; SameSite=Strict` session cookies after login, omit wildcard CORS (`*`), rate-limit PIN attempts, and add an optional idle auto-stop timeout (e.g., 30 min).
3. **Phase 3 — Phone UI Controls (Settings Page)**
   - Add a **Desktop Web Access (Local Wi-Fi)** card in Settings with Start/Stop toggle, active URL (`http://192.168.x.x:8080`), PIN display, copy button, and optional QR code for quick pairing.
4. **Phase 4 — Android Foreground Service & Network Detection**
   - Optionally run an Android `ForegroundService` with a persistent notification and **Stop** action so the server stays alive when the phone screen locks.
   - Detect the active Wi-Fi/hotspot IPv4 address reliably (ignoring loopback `127.0.0.1` and cellular interfaces) and stop cleanly on Wi-Fi disconnect.
5. **Phase 5 — Embedded Offline Web UI**
   - Build responsive screens matching Vyaya's mobile tabs: Home/Summary, Add/Edit Expense, History (search & filters), Analytics (offline charts), Bank SMS Review, CSV Upload & Export, and Categories.
6. **Phase 6 — Live Sync, Hardening & Release Verification**
   - Emit a shared `DataChanged` event (similar to `ISmsReaderService.DraftsChanged`) whenever web requests modify expenses/categories/SMS drafts so the phone UI and notification badges refresh immediately.
   - Serialize SQLite writes across `AppDatabase` consumers and consider WAL mode / `busy_timeout`.
   - Verify both **Debug** and **Release AAB** builds (R8 + partial trimming + profiled AOT) on physical Wi-Fi and Xiaomi/HyperOS devices.

### Complexities, Gotchas & Risks
1. **Security on Shared Wi-Fi (Highest Risk):** Anyone on the same Wi-Fi network can reach an open port. Require explicit opt-in, manual start/stop, and PIN/token auth — never auto-start in the background. Warn users against public/untrusted Wi-Fi.
2. **Plain HTTP vs HTTPS:** Browser-trusted TLS certificates are impractical for offline private IPs (`192.168.x.x`), and self-signed certs trigger browser warnings. Plain HTTP on a trusted home LAN with session auth is the practical tradeoff.
3. **Android Background Limits & Xiaomi/HyperOS:** Without a `ForegroundService`, Doze mode and HyperOS suspend sockets and kill the process after screen lock. With `targetSdkVersion` 36, Android requires declaring `FOREGROUND_SERVICE` and a valid `foregroundServiceType` (plus a Play Console declaration and demo video).
4. **Network & Router Quirks:**
   - **AP / Client Isolation** on office, hostel, hotel, or guest Wi-Fi blocks phone-to-laptop LAN traffic completely (phone mobile hotspot usually works as a fallback).
   - **Multiple interfaces** (loopback, cellular, Wi-Fi, VPN) require careful IPv4 selection.
   - **Dynamic DHCP IPs** change across reconnects; displaying the live IP + copy button is more reliable than mDNS (`vyaya.local`).
5. **SQLite Concurrency:** `AppDatabase` uses `SharedCache`, and currently only `SmsDraftRepository` serializes writes via a lock. Concurrent browser requests + phone UI edits + `SmsBroadcastReceiver` inserts can trigger `database is locked` errors unless writes are serialized or WAL/busy timeout is enabled.
6. **Dual-UI Maintenance Overhead:** Future features and schema changes will need updates in both MAUI XAML and the web UI (`Resources/Raw/web/`).
7. **File Import/Export Differences:** Web export must stream CSV bytes directly (`Content-Disposition: attachment`) instead of invoking `ShareExportedFileAsync`. CSV uploads need bounded request size limits (e.g., 5–10 MB) to prevent out-of-memory crashes.
8. **Live Phone ↔ Browser Sync:** `HomeViewModel`, `ExpensesViewModel`, and `MonthlySummaryViewModel` currently reload on `OnAppearing`/refresh; add a shared change event (and re-sync `SmsBadgeNotificationManager`) so browser mutations update the phone immediately.
9. **Release Trimming / AOT / R8:** Reflection-based serializers or web frameworks can work in Debug and fail in Release. Use source-generated `JsonSerializerContext` from the start.
10. **Google Play Policy Review:** Exposing `READ_SMS`-derived drafts over local HTTP and adding `FOREGROUND_SERVICE` / `ACCESS_WIFI_STATE` requires keeping the privacy policy, Data Safety, and Play Console declarations aligned (strictly opt-in, local-LAN-only, no cloud relay).

---

### Design Options to Decide Before Implementation

#### Option A — Server Lifetime
- [ ] **A1 — App-open / Screen-on only (Recommended for v1):** Server runs while Vyaya is open on the phone (optionally keeping the screen on). Avoids `FOREGROUND_SERVICE` manifest/Play Console declarations and HyperOS background-kill issues.
- [ ] **A2 — Android `ForegroundService`:** Server stays alive with the screen locked via a persistent notification with a **Stop** button. Best UX for long desktop sessions, but requires `FOREGROUND_SERVICE` + `foregroundServiceType` + Play Console justification.

#### Option B — Authentication
- [ ] **B1 — Random 6-digit PIN generated per session (Recommended):** Fresh PIN every time the server starts; no password management or weak reused PINs.
- [ ] **B2 — User-configurable fixed PIN:** Convenient for frequent desktop use, with higher risk if a weak PIN is chosen or shared.

#### Option C — Additional Nice-to-Haves
- [ ] QR code pairing in Settings (encodes URL for quick tablet/phone opening).
- [ ] Optional idle auto-stop timer (e.g., stop server after 30 minutes of inactivity).
- [ ] Keep destructive actions (e.g., Reset All Data) disabled from the web UI and restricted to the phone.
- [ ] Live updates in the browser (lightweight polling vs. Server-Sent Events).
