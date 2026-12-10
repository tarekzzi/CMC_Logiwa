# Order history: who changed an order, and why (design, 2026-12-08)

Status: design for the owner to approve. Nothing is built.

## 1. Goal

For any order or box, the owner can see a time-ordered trail that says:

- **When** (shown as local time, dd/MM/yyyy, UTC kept in the database),
- **Who** changed it: Logiwa, the web VM (which worker), the packing PC (machine or operator), or an operator (with the user name),
- **What** changed (from, to),
- **Why** (the reason in plain words, for example "Logiwa answered 503", "operator pressed Push everything again").

Example trail for one order:

| When | Who | What | Why |
|---|---|---|---|
| 08/12/2026 13:18:32 | Logiwa | Order received (Ready to ship) | webhook |
| 08/12/2026 13:18:40 | Web worker (order lookup) | Order details fetched, 1 tracking number | |
| 08/12/2026 13:18:55 | Web worker (label fetch) | Label downloaded | |
| 08/12/2026 14:55:26 | Packing PC (machine 002) | Box finished: 250 x 209 x 58 mm, 132 g | |
| 08/12/2026 14:56:10 | Packing PC | Result sent to the web VM | failed: 404, will retry |
| 08/12/2026 15:21:05 | Operator tarek | Push everything again | End of day |
| 08/12/2026 15:21:20 | Web worker (result push) | Weight and size written to Logiwa | |
| 08/12/2026 15:21:30 | Web worker (success mark) | Order marked SUCCESS in Logiwa | |

## 2. What exists today (and why it is not enough)

- Web VM: `WebhookEvents` (raw Logiwa notifications, 1 row per notification, no "who/why"), `WebSettingAudits` (settings only), status columns on `ShipmentOrders` / `ShipmentResults` that are overwritten (no previous value, no time of each change), `LastError` (only the latest).
- Packing PC: `PackJobEvent` (every machine step per box: ENQ, ACK, PRN, LAB, END, REM). Operator actions (Ignore, Clear errors, Release, Reset, Reject) are not recorded as events.
- Nothing records "operator X pressed Push everything again" or "the catch-up reset this order".

## 3. Design

### 3.1 One new table in the web database: `OrderEvents`

| Column | Type | Meaning |
|---|---|---|
| Id | bigint identity | |
| At | datetimeoffset | UTC |
| OrderCode | nvarchar(100) null | the client order number |
| ShipmentOrderId | bigint null | link to `ShipmentOrders.Id` |
| TrackingNumber | nvarchar(100) null | the box, when the event is about one box |
| PackJobId | int null | the packing PC's box job, when known |
| Source | nvarchar(20) | `Logiwa`, `WebWorker`, `PackingPC`, `Operator`, `System` |
| Actor | nvarchar(100) null | worker name (OrderLookup, LabelFetch, ResultPush, SuccessMark, CatchUp), machine id, or the operator's user name |
| EventType | nvarchar(40) | short code, for example `OrderReceived`, `StatusChanged`, `LookupFailed`, `LabelFetched`, `ResultReceived`, `ResultSent`, `ResultFailed`, `SuccessMarked`, `RetryRequested`, `CatchUpRecovered` |
| Detail | nvarchar(500) | plain-words what and why; never customer data (no names, addresses, phones) |
| FromValue / ToValue | nvarchar(60) null | for status changes |

Indexes: `(OrderCode, At)`, `(TrackingNumber, At)`, `(At)` (for retention).
Read-only SQL view `vw_OrderEvents` with a Sydney-time column, like the other views.

### 3.2 How events are written (so none can be missed)

Two mechanisms, because the web code uses both normal saves and bulk updates:

1. **Automatic for normal saves**: an EF Core `SaveChangesInterceptor` looks at changed `ShipmentOrder` / `ShipmentResult` rows and, when `Status`, `LogiwaStatus`, `SuccessMarkedAt`, `SuccessGaveUp` or `LastError` change, adds an `OrderEvents` row in the same transaction (so the event and the change are saved together or not at all). Who is taken from an ambient `ActorContext` (set at the start of each worker cycle or each API request).
2. **Explicit for bulk updates**: 21 places use `ExecuteUpdateAsync` (in 8 store classes), which bypass the interceptor. Each of these gets an explicit `history.Record(...)` call next to it. This is the bulk of the work and is listed in section 6.

Plus explicit events that are not state changes: webhook received (one line per notification, duplicates collapsed), operator "Push everything again" / "Fetch again" / "Retry SUCCESS mark", catch-up recovered an order.

### 3.3 Who is the actor?

- **Logiwa**: webhook receiver, source `Logiwa`.
- **Web VM workers**: each worker sets `ActorContext` to its own name.
- **Packing PC**: the API already authenticates the PC by API key. The PC will also send two headers on every call: `X-Cmc-Machine` (machine id) and `X-Cmc-User` (the logged-in user's e-mail). The API puts them in `ActorContext`: machine results are `PackingPC` / machine id; retry buttons are `Operator` / user.
- **System**: migrations, scripted changes.

### 3.4 Reading the history

- Web API: `GET /api/cmc/orders/history?orderCode=...` and `?tracking=...` (paged, newest or oldest first), same API key as the other endpoints.
- Packing PC: a "History of this order" panel (like the existing job steps panel in Errors) in the Errors, History and End of day tabs. It merges:
  - the web VM trail (above), and
  - the local trail from `PackJobEvent` (machine steps) plus PC operator actions (new, see 3.5),
  sorted by time, all dates dd/MM/yyyy.
- Web database: the `vw_OrderEvents` view for SQL.

### 3.5 Operator actions that happen only on the packing PC

Ignore, Put back, Clear errors, Release shipment, Reset, Reject, Wrong-scans release. Recommendation: record them in the local `PackJobEvent` table with a new event type `OPERATOR` and the user name (small change, no network). The PC panel then shows them in the trail. They are not uploaded to the web VM, so the web trail alone is not complete, but the PC (where the operators work) is. Upload is possible later if wanted (outbox pattern, as for results).

### 3.6 Retention and size

About 8,000 orders a day, roughly 8 events each, is about 64,000 rows a day. Each row is small (no payload), so 90 days is about 6 million rows, a few GB at most with the indexes. Recommendation: keep **90 days** and purge older rows nightly in the existing worker (set in `WebSettings`, so it can change without a new package). Duplicate webhook notifications are collapsed (counted in `Detail`), not stored one by one.

### 3.7 What it does not do

- It does not change how anything is processed; it only records.
- It is not a security audit log (it can be edited by anyone with database admin rights).
- Old orders (before the table exists) have no trail.
- No customer data is stored in `Detail`.

## 4. Decisions needed from the owner

1. **Retention**: 90 days OK? (Or 30 / 180.)
2. **Webhook noise**: store each Logiwa notification as an event, or only when the status changes? Recommendation: only when it changes the status, plus a count of duplicates.
3. **PC operator actions** (Ignore, Clear, Release ...): local only (recommended), or also uploaded to the web VM?
4. **Where to show it first on the PC**: Errors tab (recommended, that is where "why did this go wrong" is asked), History tab, or both together.
5. **Build order**: all at once, or phase 1 (web table + automatic events + endpoint + SQL view), then phase 2 (PC panel), then phase 3 (PC operator actions)?

## 5. Phases (recommended)

1. **Web side**: table, migration + idempotent SQL script, `ActorContext`, interceptor, explicit calls in the 21 bulk updates, retention purge, API endpoint, view, tests. New web package. Check with SQL first (view) before any PC work.
2. **PC side**: send the two headers, read the history endpoint, show the merged trail in Errors and History.
3. **PC operator actions**: record Ignore, Clear, Release, Reset, Reject locally as events.

Each phase is installed and tested on DEV before the next starts; PRO stays on hold.

## 6. Where the web code changes (from a search of the repository)

`ExecuteUpdateAsync` is used in: `EfCmcResultStore`, `EfCmcSyncStore`, `EfEndOfDayStore`, `EfLabelFetchStore`, `EfOrderLookupStore`, `EfOrderSuccessStore`, `EfRecoveryStore`, `EfUnsentResultsStore` (21 calls). Webhook handling is in `EfWebhookStore` and the status store in `EfOrderStatusStore`. The API entry points are in `CmcLogiwa.Api/Cmc/CmcEndpoint.cs`.

## 7. Risks

- Missing one of the 21 bulk updates leaves a gap in the trail: covered by a test that lists every store method that changes a status and checks it writes an event.
- Extra database writes on every change: small (one insert per change, same transaction); the nightly purge keeps the table bounded.
- A database migration on the web DB: idempotent script as with `AddLastAttemptAt`, run before the new package.

## 8. Owner decisions and changes (2026-12-08, after review)

These replace the recommendations in sections 3.5, 3.6 and 4 where they differ.

1. **Archive, not purge.** `OrderEvents` keeps the last **30 days** ("hot" table). A nightly job moves older rows, in small batches, to `OrderEventsArchive` (same columns, same database, so it is backed up with everything else). Nothing is deleted by the job. `vw_OrderEventsAll` shows both tables together, with Sydney time. How long the archive itself is kept is decided later (the database size is checked monthly; at roughly 2 million rows a month it stays small).
2. **Record every update to our data, and every message that should have updated it but did not.**
   - Every status or data change is an `OrderEvents` line (who, what, why).
   - Every message the web VM receives gets an outcome. Instead of a third table, the existing `WebhookEvents` table (it already keeps each Logiwa notification and its raw text) gets outcome columns: `Outcome` (`Applied`, `NoChange` = duplicate or older than what we hold, `Ignored` = not a CMC order type, `UnknownOrder`, `Rejected` = failed the signature check, `Failed` = error while applying), `OutcomeDetail` (plain words), `ProcessedAt`, and `OrderEventId` (the history line it produced, if any). It is archived with the same rule (30 days hot, then `WebhookEventsArchive`).
   - Messages from the packing PC (box results, label requests, retry requests) are already history lines (`ResultReceived`, `RetryRequested`) with the machine id and user.
   - The case the owner worries about (a message that should have changed our data but did not) is any message with `Outcome` of `UnknownOrder` or `Failed`, or a `NoChange` where the message status differs from what we hold and is newer. These are flagged, and the End of day screen can list the real failures later.
3. **Central log on the web VM, including PC operator actions.** The packing PC keeps its own local copy (so it works while the web VM is down) and uploads each operator action (Ignore, Put back, Clear errors, Release, Reset, Reject, Push again) to the web VM through an outbox with retry, keeping the time it really happened. The web database is the one complete, backed-up trail. New endpoint `POST /api/cmc/history`.
4. **Where it shows on the PC:** one reusable "History of this order" panel. It is the same control wherever an order is listed: Errors and History first (these have order lists where a row is clicked), then the Overview "Finished boxes" list and End of day lines. Overview itself has only counts and tiles, so the panel appears when an order row is selected, not on the tiles.
5. **Phases** (agreed): 1 web side; 2 PC panel; 3 PC operator actions with upload.

Size note: with a 30 day hot table, about 2 million rows stay in `OrderEvents` and about 240,000 notification rows in `WebhookEvents`.

### 8a. What the "History of this order" panel shows first (owner, 2026-12-08)

The panel has a short summary on top, then the full trail underneath:

- **Order in error:** the error comes first, in red: what failed, who (CMC or Logiwa), the reason, the time, and what can be done (for example "Push everything again" or "cleared by tarek on ..."). Then the trail, newest first, so the cause of the error is at the top.
- **Order with no error:** the progress and status come first: a simple row of steps with the current one marked (Received, Details fetched, Label ready, Packed, Weight and size in Logiwa, Marked SUCCESS) and the current Logiwa status (for example Ready to ship, Cancelled). Then the trail, oldest first, like a story.
- Same panel, same data; only the top card and the sort order change with the order's state.
