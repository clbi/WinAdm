# Connecting WinAdm to your tenant (live mode)

WinAdm starts in **demo mode** with made-up data. To work against your own
Entra ID tenant you register WinAdm once in that tenant and tell the app the
registration's IDs. WinAdm is free and ships without a client ID of its own,
so every organization uses its own registration and stays in full control of
it.

Status: the Graph and AD connectors are covered by unit tests against a
mocked Graph API and an in-memory LDAP directory. Neither has been run against
a live tenant or domain controller yet.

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

The easiest way is **Customers… → New** in the top bar, which also lets you
keep several tenants side by side. See [customers.md](customers.md).

On a fresh install you can instead preconfigure one tenant in a settings file.
WinAdm reads it the first time it starts and turns it into the first customer:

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
| `ActiveDirectory:Enabled` | `true` | Write users and groups synced from AD in AD. When `false`, changes to synced objects are refused with an explanation |
| `ActiveDirectory:Server` | — | Domain controller or DNS domain. Empty uses the logged-on user's domain |
| `ActiveDirectory:UseLdaps` | `false` | LDAPS on port 636 instead of LDAP on 389 with Kerberos signing and sealing |
| `ActiveDirectory:LeaversOu` | — | DN of the OU offboarding moves leavers to, for example `OU=Leavers,DC=corp,DC=example`. Empty skips the step |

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

## What live mode writes

Every change goes to the system that owns the object. A user or group with
`onPremisesSyncEnabled = true` is written in **on-premises AD**, because Entra
Connect would overwrite a change made in the cloud. Everything else goes
through **Microsoft Graph**.

| Change | Cloud-only user or group (Graph) | Synced from AD (LDAP) |
| --- | --- | --- |
| Create user | `POST /users`, manager via `manager/$ref` | New user in the template's OU, created disabled, then password set and enabled |
| Edit attributes | `PATCH /users/{id}` | `department`, `title`, `physicalDeliveryOfficeName`, `mobile`, `manager` |
| Disable / enable | `accountEnabled` | `userAccountControl` (only the disable bit) |
| Reset password | `passwordProfile` | `unicodePwd` + `pwdLastSet`, only over a signed and sealed or TLS connection |
| Unlock | not possible (Entra smart lockout clears by itself) | `lockoutTime = 0` |
| Sign out everywhere | `revokeSignInSessions` (also for synced users) | — |
| Group membership | `members/$ref` (dynamic groups are refused) | `member` on the group |
| Licenses | `assignLicense` (also for synced users) | — |
| Mail aliases (template) | needs Exchange, refused for now | added to `proxyAddresses` as `smtp:` |
| Move to leavers OU | not possible | LDAP modify DN, keeping the name |

WinAdm finds AD objects by the SID Entra ID reports
(`onPremisesSecurityIdentifier`), so a user moved since the last sync is still
found. It binds as the logged-on Windows user, so it needs a domain-joined PC
(or `runas /netonly`) and the AD rights in
[permissions.md](permissions.md#on-premises-active-directory). AD is only
contacted when a change touches a synced object, and the user card reads the
AD lockout state of synced users from there.

A user created in AD does not exist in Entra ID until Entra Connect has synced
it (normally within 30 minutes). Licenses and cloud groups in the template
therefore fail with "has not synced yet"; the new-user wizard shows what was
done so they can be added after the sync. AD groups and aliases work straight
away.

Not yet possible in live mode, since the Exchange Online connector is not
built: mailbox type, automatic reply, forwarding, mailbox delegates, and the
template's mailbox language, time zone and archive. These are refused with a
message pointing to the Exchange admin center, and offboarding skips the
mailbox steps because live user cards have no mailbox yet.

Errors are translated into something an admin can act on: a 403 from Graph
names the missing Entra role, and "access denied" from AD points to OU
delegation and AdminSDHolder-protected accounts.

On-premises Exchange (mailbox) comes from its own connector and is empty in
live mode until it exists. Group member counts are not loaded in live mode.
