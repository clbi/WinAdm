# WinAdm

A Windows desktop app for managing users, groups and devices across on-premises Active Directory, Entra ID and Exchange Online from one window.

## Status

Phase 0: sign-in, quick search and a read-only user card. Runs against built-in demo data by default; live mode reads Entra ID through Microsoft Graph and writes through Graph or, for objects synced from AD, through LDAP to on-prem AD (see [docs/live-mode.md](docs/live-mode.md)). The Exchange Online connector comes next. See [docs/test-environment.md](docs/test-environment.md) for setting up a real tenant and AD lab.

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
| `src/WinAdm.Graph` | Live Entra ID connector: MSAL.NET sign-in (`MsalTokenSource`), `LiveAuthenticator`, `GraphDirectoryProvider`. |
| `src/WinAdm.Storage` | Local storage. `SqliteAuditLog` keeps the change log in `%LOCALAPPDATA%\WinAdm\` (`audit-demo.db` in demo mode). |
| `src/WinAdm.Composition` | Dependency injection for both modes (`AddWinAdm`), minus WPF windows. Tested in `CompositionTests`. |
| `src/WinAdm.Presentation` | View models (CommunityToolkit.Mvvm). Testable without Windows. |
| `src/WinAdm.App` | WPF shell: windows, XAML, dependency injection. |
| `tests/WinAdm.Core.Tests` | xUnit tests for core, demo data and view models. |
| `tests/WinAdm.Graph.Tests` | Graph connector tests against a fake HTTP handler (no tenant needed). |

## Onboarding templates

**Templates** in the main window edits onboarding templates; **New user** runs the wizard (template → person → review → create).

- A template sets where the account goes (AD OU or cloud-only), the naming rules for display name, UPN, SAM and mail, default attributes, groups, licenses and mailbox settings (aliases, language, time zone, archive).
- Naming tokens: `{first}`, `{last}`, `{f}`, `{l}`, `{first:3}`, `{last:5}`. In UPN, SAM and mail, names are lower-cased and accents removed (`Åsa Öberg` → `asa.oberg`). If a name is taken, the same number is added to UPN, SAM and mail (`anna.berg2`, `annber2`).
- Templates are JSON files in `%LOCALAPPDATA%\WinAdm\Templates\<tenant>\`, one per template, so they can be backed up or copied between machines. Demo mode starts with three examples.
- The initial password is generated, shown once in the wizard and never written to the change log.

## How to add a feature

- Reads go through `IDirectoryProvider`. Add to it, implement in `WinAdm.Demo`, then in the live provider.
- Every change to the directory is an `IOperation`: `PreviewAsync` returns the planned changes shown to the admin, `ExecuteAsync` applies them. Run it through `OperationRunner`, which writes the audit entry.
- The change log is append-only. Triggers in the SQLite file refuse UPDATE and DELETE, and each entry is hash-chained to the one before it, so **Check integrity** in the Change log window shows if the file was edited with another tool. Do not add code that edits or removes entries.
- Put logic in Core or Presentation, not in XAML code-behind, so it can be tested.
- UI text is English only.
