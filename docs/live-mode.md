# Connecting WinAdm to your tenant (live mode)

WinAdm starts in **demo mode** with made-up data. To work against your own
Entra ID tenant you register WinAdm once in that tenant and tell the app the
registration's IDs. WinAdm is free and ships without a client ID of its own,
so every organization uses its own registration and stays in full control of
it.

Status: the Graph connector is covered by unit tests against a mocked Graph
API. It has not yet been run against a live tenant.

## 1. Register the app (once per tenant)

Run [`scripts/New-WinAdmAppRegistration.ps1`](../scripts/New-WinAdmAppRegistration.ps1)
as an Application Administrator, Cloud Application Administrator or Global
Administrator. It creates the single-tenant public client registration,
grants admin consent and prints the **TenantId** and **ClientId** to use
below. What it sets up, and why, is in
[permissions.md](permissions.md#app-registration-one-per-organization).

To do it by hand instead, in the [Entra admin center](https://entra.microsoft.com):

1. **App registrations → New registration**, name `WinAdm`, *Accounts in this
   organizational directory only*.
2. **Authentication → Add a platform → Mobile and desktop applications** with
   redirect URIs `ms-appx-web://microsoft.aad.brokerplugin/<client-id>` and
   `http://localhost`, and set **Allow public client flows** to *Yes*. No
   client secret or certificate.
3. **API permissions**: the Microsoft Graph delegated scopes from
   [permissions.md](permissions.md), then **Grant admin consent**.
4. Copy the **Application (client) ID** and **Directory (tenant) ID** from the
   overview page.

## 2. Point WinAdm at it

Create `%APPDATA%\WinAdm\settings.json`:

```json
{
  "Mode": "Live",
  "Entra": {
    "ClientId": "<application (client) id>",
    "TenantId": "<directory (tenant) id>"
  }
}
```

Settings are read in this order, later ones winning:

1. `appsettings.json` next to `WinAdm.exe` (ships with `"Mode": "Demo"`)
2. `%APPDATA%\WinAdm\settings.json`
3. Environment variables prefixed `WINADM_`, for example
   `WINADM_Mode=Live` and `WINADM_Entra__ClientId=...`

| Setting | Default | Meaning |
| --- | --- | --- |
| `Mode` | `Demo` | `Demo` or `Live` |
| `Entra:ClientId` | — | Application (client) ID. Required in live mode |
| `Entra:TenantId` | `organizations` | Tenant ID or verified domain. `organizations` lets any work account sign in, which only makes sense for a multi-tenant registration |
| `Entra:UseBroker` | `true` | Sign in through the Windows account broker (WAM). Set `false` to use the system browser instead |

If live mode is selected but the settings are incomplete, WinAdm shows what is
wrong and starts in demo mode.

## What live mode reads today

| Area | Source |
| --- | --- |
| Sign-in, tenant name | MSAL.NET (delegated), `GET /organization` |
| Search: users, groups, devices | `GET /users`, `/groups`, `/devices` (all pages) |
| User card: profile, manager, sync state, password last set | `GET /users/{id}` |
| User card: groups, licenses, MFA methods, devices | `memberOf`, `licenseDetails`, `authentication/methods`, `registeredDevices` |
| User card: last sign-in | `signInActivity` (needs Entra ID P1 and a reports role) |

Live mode is **read-only** for now: quick actions, offboarding and the
new-user wizard are hidden until a Graph/AD writer exists. Onboarding
templates can still be edited.

A field the signed-in technician may not read (HTTP 403) stays empty instead
of failing the card. On-premises AD (lockout, forest name) and Exchange Online
(mailbox) come from their own connectors and are empty in live mode until
those exist. Group member counts are not loaded in live mode.
