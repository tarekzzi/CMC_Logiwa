# AI question box ("Ask" tab): design (2026-12-09)

Branch: `ai-question-box` (git worktree `C:\Users\tarek\Desktop\Logiwa-CMC\CMC_Logiwa_AI`, from `ui-redesign` at 99d2b33). Nothing is built yet.

## 1. Goal

A person types a question in plain English on a new **Ask** tab of the packing PC app and gets a table (later a chart) of the answer. Typical questions (owner, 2026-12-09):

- How many orders did client X send this month / this year?
- How much packaging (how many boxes, which sizes) did client X use per month?
- How many orders did operator Y process (today, this week, this month)?
- Largest and smallest box size for client X. Largest and smallest order weight for client X.
- Have we processed order number N?
- Top clients, orders by status, cartons per client (the original list in the Task Tracker).

## 2. Owner decisions (2026-12-09)

1. **The AI writes SQL, read-only, with a limited number of rows.** A question that would return more rows than the limit is not run: an administrator authorises it, or the owner instructs the design to allow that query (for example a new approved view).
2. **No customer data, no labels, ever, to the AI or in an answer.** Client name and client code are allowed (for analysis). Never address, phone, e-mail, label text (ZPL), recipient name.
3. **The web VM calls the model** (the key stays on the web VM with the other secrets; the packing PC has no key).
4. **A new "Ask" tab.**

## 3. How it works (data never goes to the model)

```
Ask tab (PC)  --question text-->  web VM  --question + approved view list (names and columns only)-->  AI model
                                  web VM  <--one SELECT statement + a short explanation--------------  AI model
              <--the SELECT, checked--
PC checks it again, runs it on the LOCAL SQL with a read-only login, shows the rows. The rows never leave the PC.
```

- The operator, carton and box data (operator performance, cartons per client, box sizes) exist only on the packing PC's SQL, so the query runs there. The web VM never sees an answer.
- The model sees: the typed question, today's date, the list of approved views with their columns and a one-line meaning each. It does not see any row.
- The question text itself may contain a client name or an order number (the person typed it). That is accepted; it is not stored by the web VM beyond the audit line below.

## 3a. Safety (three independent layers)

1. **The database decides, not our code.** A new local SQL login `CMC_Logiwa_ai_dev` / `_pro` has `SELECT` on schema `ai` only (views that expose safe columns) and nothing else (no `dbo` tables, no procedures, no `xp_`/`OPENROWSET`, no write rights). Even a clever statement cannot read a label or an address because the views do not contain them.
2. **The approved views (schema `ai`) contain no personal data.** Planned (final column list agreed before building):
   - `ai.Boxes`: one row per box: order code, tracking number, client code, client name, machine, operator (user name), received, packed, status, box length/width/height mm, weight g, Logiwa status. No label, no address.
   - `ai.Orders`: one row per order: order code, client, number of boxes, first/last packed, finished in Logiwa yes/no.
   - `ai.Operators`: one row per operator per day: boxes packed (derived).
   - `ai.Clients`: client code and name.
   - `ai.OperatorActions`: who did what (Ignore, Clear, Release ...), no free text of customers.
3. **Text checks before running** (web VM when the SQL comes back, again on the PC before executing): exactly one `SELECT`, only `ai.*` views, no `INTO`, no comments, no `;`, no query hints, a `TOP`/row cap forced in by the runner, a 15 second timeout, read-only intent. A check failure shows "that question cannot be answered safely" and nothing runs.

**Row limit:** the runner wraps the statement and reads at most **200 rows** (setting, default 200). If there are more, the tab shows "More than 200 rows: showing the first 200. An administrator can run the full list" and an admin-only button runs up to **5,000** rows (never more) for that one question. Export to CSV only for what is on screen.

## 4. Audit

Every question is written to a new local table `AiQuestion` (and the web VM keeps one log line without the answer): who asked, when, the question, the SQL that ran, rows returned, how long, refused or failed and why. Reviewed from the Ask tab (admin sees everyone's).

## 5. Build plan (each step installed and checked on DEV before the next)

| # | What | Where |
|---|---|---|
| 1 | `db/025_ai_views_dev.sql`: schema `ai`, the views, read-only login `CMC_Logiwa_ai_dev`, `AiQuestion` audit table | packing PC SQL |
| 2 | Web VM: `POST /api/cmc/ask` (calls the model with the question + view list, returns one checked SELECT), SQL checker with tests (ScriptDom), key in the secrets store, model and cost limits (settings) | web repo |
| 3 | PC: Ask tab (question box, answer grid, row-limit message, admin "run full list", recent questions), runner with the second check, read-only connection string kept like the DB settings | PC app |
| 4 | Charts (bar/line) for questions that return a number per period; saved/favourite questions | PC app |

## 6. Open points (need the owner)

- **Which model and what monthly spend limit** (default: Claude Sonnet 5.5; one question costs a small fraction of a cent to a few cents). A hard daily/monthly cap on the web VM, switchable in Settings.
- **Read-only login password**: created by the install script, asked at run time like the app login (never written to disk).
- **Tracking numbers and order codes** are in `ai.Boxes` (needed for "have we processed order N"). Say if tracking numbers must be left out.
- **Who may use it**: every signed-in operator, or administrators only (recommendation: every operator may ask; only administrators may run the 5,000-row list and see everyone's questions).
- **Wrong or confusing answers**: the tab always shows the SQL it ran (collapsed) so any answer can be checked by someone who reads SQL.
- **Branch merge**: this branch does not contain the uncommitted history work (history phases 1 to 3); merge order to be decided after those are tested.

## 7. Answers to the open points (owner, 2026-12-09) and step 1 status

- Model and spend cap: approved (default Claude Sonnet 5.5, hard daily/monthly cap in web settings).
- **Tracking numbers are NOT exposed.** The order number (order code) is the identifier; `ai.Boxes` has no tracking number column.
- Every signed-in operator may ask; only administrators run the 5,000-row list and see everyone's questions.

**Step 1 written (not run anywhere yet):** `db/025_ai_login_dev.sql` (read-only login, no roles), `db/026_ai_views_dev.sql` (schema `ai`: Boxes, Orders, Clients with descriptions; rights: SELECT on `ai`, DENY on `dbo`; table `AiQuestion`; procedures `sp_Ai_Schema`, `sp_Ai_LogQuestion`, `sp_Ai_ListQuestions`), `Install-LocalDb.ps1` updated (asks a separate password for the AI login, checks that the AI login can read `ai` and nothing else). Run: `db\Install-LocalDb.ps1 -Environment DEV` or 025 (password replaced first) then 026 in SSMS. After 024 (operator actions, on the other branch).
Check after installing: `EXECUTE AS USER = 'CMC_Logiwa_ai_dev'; SELECT TOP 5 * FROM ai.Boxes; SELECT TOP 1 * FROM dbo.PackJob; REVERT;` must return rows for the first and an error "permission denied" for the second.
