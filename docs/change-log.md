# Change log: search and export

Every change WinAdm makes is written to a local, append-only SQLite log
(`%LOCALAPPDATA%\WinAdm\audit.db`, `audit-demo.db` in demo mode). Open it with
**Change log** in the main window.

## Search and filters

- **Search box**: every word must match somewhere in the entry (admin, tenant,
  operation, error, or a change's target, attribute, before or after value),
  ignoring case. Put a phrase in double quotes to match it as a whole:
  `"reset password" anna`.
- **Admin** and **Operation** lists hold every value found in the log.
- **From / To** are whole days in local time. **Outcome** shows only succeeded
  or failed changes.

The window shows the newest 500 matches. Export is not limited.

## Export

Pick a format next to **Export…**. The export holds every entry that matches
the current filters, newest first.

| Format | File | Shape | Use |
| --- | --- | --- | --- |
| CSV (Excel) | `.csv` | One row per change, UTF-8 with BOM | Auditors, Excel. Values that start with `=`, `+`, `-` or `@` get a leading `'` so Excel does not run them as formulas. |
| JSON | `.json` | One array of entries, each with its `changes` | Scripts, archiving |
| JSON Lines (SIEM) | `.jsonl` | One entry per line | Microsoft Sentinel (custom logs via the Azure Monitor Agent), Splunk, Elastic |
| CEF (SIEM) | `.cef` | One ArcSight CEF event per change | Sentinel (CEF via AMA), QRadar, ArcSight, Splunk |

Times are ISO 8601 with the offset they were logged in (CEF `rt` is epoch milliseconds).

### CEF fields

`CEF:0|WinAdm|WinAdm|<version>|<operation-id>|<operation>|<severity>|…`
Severity is 3 for a succeeded change and 7 for a failed one.

| Key | Value |
| --- | --- |
| `rt` | Time, epoch milliseconds |
| `suser` | Admin who made the change |
| `act` | Operation |
| `outcome` | `success` or `failure` |
| `duser` | Target of the change |
| `cs1` | Tenant (`cs1Label=Tenant`) |
| `cs2` | Attribute (`cs2Label=Attribute`) |
| `cs3` / `cs4` | Before / after value |
| `reason` | Error, for failed changes |

Exports are copies. Only the SQLite file is covered by **Check integrity**.
