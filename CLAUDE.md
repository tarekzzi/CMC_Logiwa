# CLAUDE.md

> **Work in progress.** CMC_Logiwa is the successor of CMC_VER1 (same machine protocol; no wave import, no 3PLWMS; orders come from the web VM instead). Sections below that mention the wave import, 3PLWMS login/API or the `CMC` database still describe V1 and are being rewritten as the new version is built. Done so far: local login (`LocalAuthService`), per-PC Database settings (`DbSettings`, DPAPI file under ProgramData), SQL scripts in `db/` (run order 001, 000, 002, 003, 004, 005, 006, 007, 008 (008 = warehouse chosen in Settings > Machine: required, orders and label requests are limited to it), 009 (009 = user roles: Users.IsAdmin; only administrators manage users and settings, switch DEV/PRO and change the web VM settings) (use `dbInstall-LocalDb.ps1 -Environment DEV|PRO`: one set of scripts, names swapped for PRO; PRO set-up and go-live: `DOCPRO-go-live-checklist.md`); 004 = procedures for the Settings / Overview / Errors screens, 005 = dashboard speed procedures, 006 = machine settings table: machine ID, IP, port, auto reconnect, edited in Settings > Machine, 007 = shipped check: status Shipped + LogiwaStatus columns, procs sp_Shipped_*, ENQ and reset refuse shipped orders). Design: `CMC_VER1DOCCMC_Logiwa-design-v1.md`. Database: `Local_CMC_Logiwa_DEV` / `_PRO`, SQL logins `CMC_Logiwa_app_dev` / `_pro`.

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

CMC_Logiwa is a WPF desktop app (.NET Framework 4.7.2, old-style `.csproj` + `packages.config`) that acts as the bridge between a **CMC CartonWrap packing machine** (TCP socket protocol) and the **3PLWMS WMS API** (`api1.3plwms.com.au`), using a local SQL Server database (`CMC`) as the working store. There are no tests.

## Build / run

Run from the solution directory (`CMC_Logiwa/`, the one containing `CMC_Logiwa.sln`):

```
nuget restore CMC_Logiwa.sln
msbuild CMC_Logiwa.sln /p:Configuration=Debug
CMC_Logiwa\bin\Debug\CMC_Logiwa.exe
```

- Needs Visual Studio / Build Tools MSBuild (not `dotnet build` — this is a non-SDK project). NuGet packages live in the solution-level `packages/` folder.
- New `.cs` files must be added as `<Compile Include=...>` entries in `CMC_Logiwa/CMC_Logiwa.csproj`; they are not picked up automatically.
- Deployment is ClickOnce (`publish/`, manifests signed with `the CMC_Logiwa signing certificate (CN=CMC_Logiwa, in the Windows user certificate store, thumbprint set in the csproj)`).
- The app needs network access to the SQL Server named in `App.config` (`CMCConnection`, currently `CMC_Control\CMC_Control`; alternative dev connection strings are commented out there) and to the WMS API.

## Architecture

**Startup flow:** `App.xaml` (`StartupUri`) → `LoginWindow` (authenticates via `AuthenticationService` against the 3PLWMS Users API) → stores ApiKey/Warehouse/UserEmail into the static `Models/SessionVariables` → opens `MainWindow`. All WMS API calls read `API-Key` / `User-Email` headers from `SessionVariables`.

**Main window (`MainWindow.xaml` + `.xaml.cs`)** has two independent responsibilities:
1. **Wave import:** user picks a wave (`GetListAllWavesByTypeAndStatuses`) → `WaveApiService.RequestCMCPackingTaskAsync` returns fulfilment numbers → for each, `ProcessCMCPackingTaskAsync` returns items (incl. label data) → saved to SQL via `sp_AddNewOrder`. Warehouse code is currently hard-coded to `"B"`.
2. **Machine connection:** creates a `NetworkManager` (IP, port, machine ID, job number textbox) and pipes its log events into the message log (`AppendLog`, marshalled with `Dispatcher.BeginInvoke`).

**Machine protocol pipeline** (the core of the app):
- `Services/NetworkManager.cs` — TCP client. Messages are ASCII framed as `<STX>payload<ETX>`; `SendAsync` takes the payload *without* framing. Also owns the CIS counter (`GetNextCisCounter`, 1..999999) used for messages the app originates.
- `Services/FormatProcessMessages.cs` — parses incoming pipe-delimited payloads (`MachineId|TYPE|Counter|Reference|...`) into `Models/MessageProcessingResult`, and builds all outgoing payloads (`Format*Response` / `FormatPrnRequest`).
- `Services/MessageRouter.cs` — switch on message type → `Handlers/*Handler`.
- **Case convention:** UPPERCASE type = request from the machine, lowercase = response. The app replies to each machine request with the lowercase echo (`ENQ`→`enq`, `LAB`→`lab`, etc.). The app's own `PRN` request gets a `prn` result back from the machine.

Message flow per carton:
| Machine sends | Handler | Stored proc | Reply / side effect |
|---|---|---|---|
| `HBT` | inline in router | — | `hbt` |
| `ENQ` (barcode scan) | `EnquiryHandler` | `sp_ENQ_Get_Data` | `enq` with PackJobID as reference + MatchLab |
| `IND` (inducted) | `InductedHandler` | — | `ind` |
| `ACK` | `AckHandler` | `sp_Update_ACK_Status`, `sp_Get_PRN_Data` | `ack`; if ACK result = 1, sends `PRN` with label data |
| `prn` (print result) | `PrnResultHandler` | `sp_Update_PRN` | — |
| `LAB` (label/measure) | `LabHandler` | `sp_Update_LAB` | `lab` with result + MatchLab |
| `END` (carton done) | `EndHandler` | `sp_Update_END` | calls WMS `UpdateShipmentInfo` (Completed/Failed + box dims/weights), then `end` |
| `REM` (removed) | `RemHandler` | `sp_Update_REM` | `rem` |

The `Reference` field carries the PackJobID assigned at ENQ time. Handlers swallow DB/API exceptions so the machine always gets its reply — preserve that when editing.

**Data access:** `Services/SLQManager.cs` (class `SQLManager`, file name is misspelled) — only exposes `ExecuteStoredProcedure(name, Dictionary<string, object>)` returning a `DataTable`. All business logic lives in SQL Server stored procedures, which are **not in this repo**.

**API endpoints:** `Helpers/ApiEndpoints.cs` (production URLs active; QA `qaapi.3plwms.com.au` URLs commented out above them). The auth endpoint is hard-coded separately in `AuthenticationService`.

## Conventions / gotchas

- Many files contain an older version of the whole file commented out at the top; the live code is below it.
- UI is WPF. All colours, fonts and control styles (primary/secondary/danger buttons, text boxes, combo box, scroll bars) live in `Theme.xaml`, merged in `App.xaml`; use its brushes/styles rather than hard-coding colours. New XAML files must be added to `CMC_Logiwa.csproj` as `<Page Include=...>` (code-behind as `<Compile>` with `DependentUpon`). Per-monitor DPI awareness is declared in `app.manifest`. The implicit `TextBlock` style is deliberately absent: setting Foreground there overrides button text colours — set `Foreground` on the window instead.
- Two JSON libraries are in use: `Newtonsoft.Json` (auth) and `System.Text.Json` (wave/shipment APIs).
- This folder is its own git repo, but it sits inside an unrelated repo rooted at `C:\Users\tarek\Desktop`; run git commands from here, never from a parent folder.


## Weekly report progress log (standing instruction)

The owner sends a weekly executive report to the MDs every Friday. A separate "Weekly Executive Reports" session builds it from a running log, so it only knows what is written here.

Log as you go, not at the end: append an entry right after each task or meaningful change (feature built or fixed, deployed, decision made, blocker found or cleared, test result, risk spotted), and also at least once an hour while a session is running, even if the task is unfinished (use Status: In progress). Sessions can crash or restart and anything not written to the log is lost. Append to `C:\WeeklyReports\logs\Logiwa-CMC.md`. Do not rewrite or delete older entries. Use this shape:

```
## YYYY-MM-DD HH:mm - <repo or area> - <short title>
- What changed: plain words, no jargon where possible
- Why it matters: business effect (what it lets the warehouse or users do, or what risk it removes)
- Status: Done / In progress / Blocked / Waiting on someone
- Risks or blockers: or "none"
- Next step: or "none"
- Evidence: commit hash(es) or test result
```

Rules: write for a non-technical reader first, add technical detail after. Be honest about what is untested or not yet run against the live system. Never put passwords, API keys, connection strings or customer details (names, addresses, phone numbers) in the log. Skip tiny edits (typos, formatting). Keep it quick, a few lines per entry.


## Task tracker (standing instruction)

`DOC\Task-Tracker.xlsx` (in the CMC_Logiwa repo) is the single list of tasks: date raised, task, status, how it was completed, how verified, completion date, evidence.

- **Every day, at the start of the session:** open the tracker, go through it, and list the open, in-progress, waiting and high-priority items to the owner before starting work.
- **When the owner raises a task:** add a row immediately.
- **After EVERY task completion or change:** (1) update its row (never delete rows unless the owner asks; "Done" only when verified, otherwise "not tested"), and (2) append an entry to the weekly report log (`C:\WeeklyReports\logs\Logiwa-CMC.md`) naming the completed task and pointing to the tracker file, so the weekly executive report session sees the tasks and the Excel file.
- If the file is open in Excel, ask the owner to close it before updating. Tracker helper scripts are not kept; use Excel COM from PowerShell (no Python on this PC).
