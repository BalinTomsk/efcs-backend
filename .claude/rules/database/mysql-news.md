---
paths:
  - "mysql/**"
---

## MySQL `news`: hazards and cached flags

### ⚠️ `news_photo0`/`news_photo1`/`news_photo2` (LONGBLOB) are dangerous at scale on live Winhost

**Never reference a `news` photo BLOB column in any query whose execution plan must materialize
more than one row** — a temp table (`CREATE TEMPORARY TABLE` + `INSERT ... SELECT`), a window
function, or anything else that buffers multiple rows. Confirmed live 2026-08-31: a bare
`news_photo0 IS NOT NULL` (no `LENGTH()`, no base64) in such a query hangs indefinitely on the live
Winhost host — reproduced identically across an `INSERT INTO temp_table SELECT` rewrite, a
temp-table-free window-function rewrite, and a plain multi-row `UPDATE ... WHERE news_photo0 IS
NOT NULL` (even with a `LIMIT`, once matching rows become sparse enough that the scan has to check
many candidates). Isolated via `SHOW FULL PROCESSLIST` to the exact statement (`State: executing`,
not a lock wait), so it's a genuine execution-time pathology on this host, not contention. **A
single-row lookup by primary key is unaffected** — `sp_news_doc_get` and `sp_news_default`'s final
per-item join read `news_photo0` directly and are fast, because they only ever touch one row.

### Cached flags on `news` (`has_photo0`)

`news.has_photo0` is a **derived cache** of `news_photo0 IS NOT NULL`, added 2026-08-31 for exactly
the reason above — the list/home-page queries need to know "does this row have a photo" across
*every* row, and touching the real column at that scale hangs. Same pattern as
[`dbo.lake.isFish`](mssql-lake-flags.md#cached-flags-on-dbolake-isfish--nofish) (MSSQL), adapted for MySQL:

- **Only two `BEFORE INSERT`/`BEFORE UPDATE` triggers on `news` itself may write it**
  (`TR_news_has_photo0_ins`/`TR_news_has_photo0_upd`, `script01_createTable.sql`) — each sets
  `NEW.has_photo0` from `NEW.news_photo0` for the one row being written, the proven-safe single-row
  case. Never set it from a proc or app code.
- Added via `ALGORITHM=INSTANT` (MySQL 8.0.12+, InnoDB) — metadata-only, no table rebuild, no
  per-row blob read during the `ALTER` itself. Deliberately **not** a
  `GENERATED ALWAYS AS (news_photo0 IS NOT NULL) STORED` column: a stored generated column forces
  `ALGORITHM=COPY` (a full table rebuild reading every row's blob) for the `ALTER`, and a `VIRTUAL`
  one is computed at read time — still touching the blob per row on every list query, defeating the
  point.
- **Backfilling or re-deriving this at scale must go row-by-row by primary key**, never via a bulk
  `UPDATE ... WHERE news_photo0 IS NOT NULL` (see the warning above — confirmed to hang once the
  match set is large/sparse). The one-time 2026-08-31 backfill used a transient cursor-based
  procedure that iterated by `id` range (not by the flag, which never changes for a genuinely
  photo-less row and would loop forever re-selecting it) and issued one single-row
  `UPDATE news SET has_photo0 = (news_photo0 IS NOT NULL) WHERE news_id = ...` per row; it was
  dropped from both databases once the backfill was confirmed complete (transient tooling doesn't
  stay in the repo, same rule as `script20_Migration.sql` one-off backfills).
- `sp_news_list_json` and `sp_news_default`'s group-selection queries (`envfish-db/mysql/script02_Proc.sql`)
  read `has_photo0`, never `news_photo0`, for anything that scans more than one row.

### News list order and `news.edit_stamp` (2026-09-18)

`sp_news_list_json(p_country, p_offset, p_limit, p_sort)` (docapi's `GET /news/list`) is ordered by the
**caller's role**, which docapi passes down as `p_sort`: `'edited'` (admin) — most recently *edited* first,
`v_news_list_rows.last_edit`; anything else, including NULL (registered user, guest) — newest article
*date* first, `news_stamp`. Both break ties on `id DESC`, and the CA padding block is ordered the same way.
The guest cap (first 100 rows) is **not** here — docapi applies it. This replaces the insertion-order
(`id DESC`) sort applied earlier the same day.

- **`news.edit_stamp DATETIME(6) NULL`** is "when an editor last changed this article". NULL means never
  edited since the column existed; readers use `COALESCE(edit_stamp, stamp)` — that is `last_edit`. **No
  backfill**, deliberately. It is written **explicitly** by the five write procedures
  (`sp_news_admin_draft_create`, `_publish`, `_photo_update`, `sp_news_doc_insert`, `sp_news_doc_update`)
  and **not** by a trigger or `ON UPDATE CURRENT_TIMESTAMP`: the `has_photo0` backfill and any other
  maintenance `UPDATE` must not count as an edit. A new write path that changes an article must stamp it.
  `stamp` is a different thing — when the row was *created*.
- The schema script only *describes* the column. Getting it onto the live table was a one-off `ALTER TABLE … ADD COLUMN … ALGORITHM=INSTANT` (metadata only, no blob read), applied from the control panel (that script has since been deleted, per the rule for applied one-off files); it is deliberately not in `script01_createTable.sql` — see ["Where each kind of change goes"](mssql-schema-scripts.md#where-each-kind-of-change-goes): schema scripts describe the final shape, migrations are one-off and transient.
- **`sp_news_list_json` changed signature (3 → 4 parameters) and MySQL has no overloading.** The docapi
  that calls it must be deployed in lock-step — the one-off control-panel script (deleted once applied), then docapi 1.18.1
  straight after, then cproxy 0.17.1 (which supplies the role). Rollback is the
  mirror image — the previous definitions from git (`89ac50e`) together with docapi 1.16.0; `edit_stamp` stays in place.
- Tests: `mysql/UNIT_TESTS/unit_test@NewsListSort.sql` (8): the column, the view's `last_edit` fallback,
  the stamp on each write path, and the procedure's definition. **The ordering itself is not asserted by a
  test** — a procedure's result set cannot be captured from SQL (see ["Testing MySQL procedures"](mysql-unit-tests.md#testing-mysql-procedures--put-the-query-in-a-view)) — so it
  was verified by `CALL`ing the procedure against a real MySQL 8.0.46, from the mysql CLI *and* through
  Connector/J (`date` → newest article date first; `edited` → last edit first; CA padding follows each).
  Also proven: both control-panel scripts apply cleanly and idempotently, the upgraded schema is
  byte-identical to a fresh build from the sources, and the rollback restores the previous definitions exactly.
