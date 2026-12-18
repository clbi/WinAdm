# WinAdm

**Every user task across Active Directory, Entra ID and Exchange Online, in one fast Windows app.**

Stop jumping between Active Directory Users and Computers, the Entra admin center, the Exchange admin center and a folder of half-remembered PowerShell scripts. WinAdm puts the whole person on one screen: their AD account, their cloud identity, their mailbox, licenses, groups, MFA and devices. And it turns the jobs you do every week, like new starters, leavers and password resets, into guided flows that show you exactly what will change before anything does.

WinAdm is **free**, runs on your own PC and talks straight to your own tenant. No cloud service in the middle, no subscription, no data leaving your organization.

![WinAdm main window: instant search on the left, the full user card with quick actions on the right](docs/images/main.png)

## Why admins like it

- **Find anyone in a keystroke.** Search users, groups and devices as you type, by name, UPN, department or OS. Hundreds of objects are filtered instantly, with no waiting on a portal blade to load.
- **The whole person on one card.** Identity, AD distinguished name, sync state, last sign-in, password age, MFA methods, mailbox, licenses, groups and devices side by side. Warning badges flag what needs attention: *Disabled*, *Locked out*, *No MFA*, *Sync error*.
- **One-click fixes.** Reset a password, unlock, disable or enable, sign the user out everywhere, add or remove a group, right from the card.
- **Devices and Intune.** Open *Manage devices…* on the card to see the user's PCs and phones with compliance, model, serial and last check-in. Sync, lock a lost phone, retire or wipe, and read a BitLocker recovery key or the Windows LAPS password. Every look at a key or password lands in the change log.
- **Nothing happens by surprise.** Every change is previewed first, attribute by attribute, before and after. You confirm, then it runs.
- **A change log you can trust.** Everything WinAdm does is recorded, and the log is tamper-evident: entries are hash-chained, so you can prove nobody edited the history afterwards.
- **Hybrid done right.** WinAdm knows which accounts live in AD and sync to Entra ID, and which are cloud-only, and does each change in the right place.

## Onboarding in under a minute

![New-user wizard: type a name and WinAdm works out display name, UPN, SAM and mail](docs/images/new-user.png)

Build a template once per role, then hire people with four steps: **template → person → review → create**.

- A template decides where the account goes (an AD OU or cloud-only), the naming rules, default attributes, groups, licenses and mailbox settings such as aliases, language, time zone and archive.
- Names just work. `Åsa Öberg` becomes `asa.oberg@…` and `asaobe`, accents removed. If a name is taken, the same number is added to UPN, SAM and mail so they stay consistent.
- A strong initial password is generated, shown once and never written to the log.
- Hiring a team? **Create another** starts over with the same template, or use **HR import** to create everyone in a CSV or Excel file at once, with a preview of every account first ([details](docs/hr-import.md)).
- Templates as code: export them to one JSON file, keep it in Git and import it on another PC or tenant, with a preview of what changes ([format](docs/templates-as-code.md)).

## Offboarding without the checklist on a sticky note

![Guided offboarding: every step and every change listed for review before anything runs](docs/images/offboarding.png)

Click **Offboard…** on a user, tick what should happen and review the full plan before you run it:

1. Disable the account, first, so access ends immediately.
2. Sign the user out of every session.
3. Convert the mailbox to shared, so no mail is lost.
4. Give a colleague full access to the mailbox.
5. Turn on an automatic reply, with the leaver's and the colleague's names filled in for you.
6. Remove all group memberships and licenses.
7. Move the AD account to your leavers OU.

The order is deliberate: the mailbox is converted *before* licenses are removed, so it is never deleted by accident. WinAdm also warns you about the traps, such as a shared mailbox over 50 GB that still needs a license, or a leavers OU outside the Entra Connect sync scope.

## A change log built for audits

![Change log: filter by text, date and outcome, see every attribute before and after, and check integrity](docs/images/change-log.png)

Every operation is written to a local, append-only log: who did it, when, to whom, and each attribute's value before and after. Search with several words or a "quoted phrase", and filter by admin, operation, date range and outcome. **Export** every matching entry to CSV for Excel, JSON, or JSON Lines and CEF for a SIEM such as Microsoft Sentinel, Splunk or QRadar ([details](docs/change-log.md)). **Check integrity** verifies the hash chain, so if anyone edits or deletes an entry with another tool, you will know.

## Safe by design

- **Your tenant, your app registration.** Each organization registers WinAdm in its own Entra ID with one script ([`scripts/New-WinAdmAppRegistration.ps1`](scripts/New-WinAdmAppRegistration.ps1)). WinAdm ships with no client ID of its own and no back end.
- **Least privilege.** WinAdm signs in as the admin using it, with delegated permissions, so it can never do more than that admin's own roles allow. See [docs/permissions.md](docs/permissions.md) for every scope and role, and why.
- **Roles for the service desk.** Admin, Service desk and Reader decide which actions each technician sees, so first-line support can reset passwords and unlock accounts without the buttons for licenses, groups or offboarding. Set them by group in [docs/roles.md](docs/roles.md); demo mode has a role picker to try each one.
- **Modern sign-in.** Microsoft's MSAL library with the Windows account broker, so MFA and Conditional Access work as usual.
- **Local only.** Templates and the change log stay on your PC under `%LOCALAPPDATA%\WinAdm\`. No telemetry.

## Try it in two minutes

Download the latest zip from [Releases](https://github.com/clbi/WinAdm/releases), unzip it and run `WinAdm.exe`. No installer or .NET runtime needed. Builds are not code-signed yet, so Windows SmartScreen asks you to confirm the first time.

WinAdm starts in **demo mode** with a made-up company, Fabrikam: 240 users, groups and devices. Everything above works there, including onboarding, offboarding and the change log, so you can try every feature without touching a real tenant.

When you are ready, connect it to your own tenant with [docs/live-mode.md](docs/live-mode.md).

## Where it is today

| Area | Demo mode | Your tenant |
| --- | --- | --- |
| Search, user card | ✅ | ✅ Entra ID through Microsoft Graph |
| Quick actions, onboarding, offboarding | ✅ | ✅ Graph for cloud objects, on-prem AD (LDAP) for synced ones. Mailbox steps wait for Exchange |
| On-premises AD connector | ✅ (simulated) | ✅ |
| Exchange Online connector | ✅ (simulated) | Coming next |
| Onboarding templates, JSON export/import | ✅ | ✅ |
| HR import (CSV, Excel) | ✅ | ✅ |
| Intune devices, BitLocker keys, LAPS passwords | ✅ | ✅ Microsoft Graph (new scopes: run the setup script again) |
| Change log with integrity check, search and export | ✅ | ✅ |
| Custom PowerShell steps, scheduled actions | ✅ (scripts simulated) | ✅ Scripts run in PowerShell on your PC |
| Security overview (no MFA, inactive, privileged roles, expired passwords, risky sign-ins) | ✅ | ✅ Graph; sections that need a role or Entra ID P1/P2 show a warning instead |
| License optimization (unused seats, cost per month, CSV export) | ✅ | ✅ Graph; prices are editable estimates |

The live Entra ID and AD connectors are covered by tests against a simulated Graph API and LDAP directory and have not yet been run against a production tenant or domain controller.

<sub>Images show WinAdm's screens with the built-in Fabrikam demo data.</sub>

---

# For developers

## Build and run

Requires the .NET 10 SDK.

```
dotnet build WinAdm.slnx
dotnet test WinAdm.slnx
dotnet run --project src/WinAdm.App      # Windows only
```

The core, demo and presentation projects target plain `net10.0`, so they build and test on Linux and macOS too. Only `WinAdm.App` needs Windows to run.

## Projects

| Project | What it holds |
| --- | --- |
| `src/WinAdm.Core` | Models, interfaces (`IDirectoryProvider`, `IAuthenticator`, `IOperation`, `IAuditLog`) and the search index. No UI, no Microsoft SDKs. |
| `src/WinAdm.Demo` | Made-up Fabrikam directory and in-memory implementations of the core interfaces. Used in demo mode and tests. |
| `src/WinAdm.Graph` | Live Entra ID connector: MSAL.NET sign-in (`MsalTokenSource`), `LiveAuthenticator`, `GraphDirectoryProvider`, `GraphDirectoryWriter`, which routes each write to Graph or AD, and `GraphDeviceManagement` for Intune, BitLocker and LAPS. |
| `src/WinAdm.ActiveDirectory` | On-prem AD writer over LDAP (`ActiveDirectoryWriter`, `LdapSession`), Kerberos as the logged-on user. |
| `src/WinAdm.Storage` | Local storage. `SqliteAuditLog` keeps the change log in `%LOCALAPPDATA%\WinAdm\` (`audit-demo.db` in demo mode). |
| `src/WinAdm.Composition` | Dependency injection for both modes (`AddWinAdm`), minus WPF windows. Tested in `CompositionTests`. |
| `src/WinAdm.Presentation` | View models (CommunityToolkit.Mvvm). Testable without Windows. |
| `src/WinAdm.App` | WPF shell: windows, XAML, dependency injection. |
| `tests/WinAdm.Core.Tests` | xUnit tests for core, demo data and view models. |
| `tests/WinAdm.Graph.Tests` | Graph connector tests against a fake HTTP handler (no tenant needed). |
| `tests/WinAdm.ActiveDirectory.Tests` | AD writer tests against an in-memory LDAP fake (no domain controller needed). |

## Onboarding templates: details

- A template sets where the account goes (AD OU or cloud-only), the naming rules for display name, UPN, SAM and mail, default attributes, groups, licenses and mailbox settings (aliases, language, time zone, archive).
- Naming tokens: `{first}`, `{last}`, `{f}`, `{l}`, `{first:3}`, `{last:5}`. In UPN, SAM and mail, names are lower-cased and accents removed (`Åsa Öberg` → `asa.oberg`). If a name is taken, the same number is added to UPN, SAM and mail (`anna.berg2`, `annber2`).
- Templates are JSON files in `%LOCALAPPDATA%\WinAdm\Templates\<tenant>\`, one per template, so they can be backed up or copied between machines. Demo mode starts with three examples.
- The initial password is generated, shown once in the wizard and never written to the change log.

## Scripts and scheduled actions

**Scripts** keeps custom PowerShell scripts that run as a step in an onboarding template, in offboarding or on a schedule. **Schedule…** on the user card runs an action (disable, remove licenses, run a script, …) on a later date, and **Scheduled** lists what is waiting. Everything is stored locally. See [docs/automation.md](docs/automation.md).

## How to add a feature

- Reads go through `IDirectoryProvider`. Add to it, implement in `WinAdm.Demo`, then in the live provider.
- Every change to the directory is an `IOperation`: `PreviewAsync` returns the planned changes shown to the admin, `ExecuteAsync` applies them. Run it through `OperationRunner`, which writes the audit entry.
- The change log is append-only. Triggers in the SQLite file refuse UPDATE and DELETE, and each entry is hash-chained to the one before it, so **Check integrity** in the Change log window shows if the file was edited with another tool. Do not add code that edits or removes entries. Search and export (CSV, JSON, JSON Lines, CEF) are described in [docs/change-log.md](docs/change-log.md).
- Put logic in Core or Presentation, not in XAML code-behind, so it can be tested.
- UI text is English only.

## Releases

Merge a new `docs/releases/<tag>.md` (for example `docs/releases/v0.2.0.md`) to main, push a tag such as `v0.2.0`, or run the **Release** workflow from the Actions tab with the tag name, and [`.github/workflows/release.yml`](.github/workflows/release.yml) runs the tests, publishes self-contained single-file builds for win-x64 and win-arm64 and creates a GitHub Release with the notes in `docs/releases/<tag>.md`. Tags below `v1` or with a suffix such as `-beta.1` become pre-releases.

## License

MIT. See [LICENSE](LICENSE).
