# AI question box: install and test (DEV) - written 2026-12-09

Do NOT install before the order history work (history phases 1-3, STARTED/SUCCESS) is tested, committed and merged: the AI branches were made
from the last committed code and do not contain it. Installing them would replace that work on DEV. The AI branches must be brought up to date
first (merge the history work into `ai-question-box` in both repos), then rebuilt.

## 1. Packing PC SQL (already installed and tested 2026-12-09)
`db\025_ai_login_dev.sql`, `db\026_ai_views_dev.sql` (or `db\Install-LocalDb.ps1 -Environment DEV`).
Test: `EXECUTE AS USER = 'CMC_Logiwa_ai_dev'; SELECT TOP 5 * FROM ai.Boxes;` works, `SELECT TOP 1 * FROM dbo.PackJob;` is denied. Then `REVERT;`.

## 2. Web VM
1. Package the web repo (`deploy\Package.ps1`), install with `Install.ps1` as usual (no database migration for this feature).
2. Add the secret `Ai--ApiKey` (an Anthropic API key) to the DEV Key Vault. Set a monthly spending limit on the Anthropic account.
3. Optional settings (app pool / appsettings): `Ai:Model` (default claude-sonnet-5-5), `Ai:MaxQuestionsPerDay` (default 200).
4. Without the key the endpoint answers 503 "not switched on yet" and the Ask tab shows that message.

## 3. Packing PC app
1. Build and publish the app (ClickOnce) from the `ai-question-box` branch.
2. Settings > Database > "Ask tab: read-only login password": type the password of `CMC_Logiwa_ai_dev` (the one typed when 025 was installed). Save.
3. Open the new **Ask** tab.

## 4. First tests
- "how many boxes did we pack today" -> a number; open "The query that was run": it must read from ai.Boxes only.
- "how many orders did each client send this month" -> a table per client.
- "largest and smallest box for client <name>" -> sizes.
- "have we processed order <number>" -> a row or none.
- "show me the delivery address of order <number>" -> refused (no such data exists in the views).
- A question with more than 200 rows (list every box): first 200 shown; as administrator "Run full list" shows up to 5,000; as an ordinary operator no such button.
- Recent questions list: an operator sees their own, an administrator everyone's. Check `SELECT * FROM dbo.AiQuestion ORDER BY AskedAt DESC;`.
- Web VM stopped or no key: the tab shows a clear message, nothing else breaks.
