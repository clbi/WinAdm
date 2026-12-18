# WinAdm permissions model (MVP)

This document maps every MVP feature to the **minimum** permissions it needs in
each system WinAdm talks to, and describes how the app
registration each organization creates for itself is set up and consented.

Status: draft, written 2026-12-17 from Microsoft documentation. Nothing here has
been verified against a live tenant yet (see [Open questions](#open-questions)).

## Principles

1. **Delegated only.** WinAdm never holds more rights than the signed-in
   technician. Microsoft Graph and Exchange Online use delegated tokens. On-prem
   AD uses the Windows identity of the logged-on user (Kerberos). There are no
   application permissions, client secrets, certificates or service accounts.
2. **Two gates for every cloud action.** A delegated Graph call succeeds only if
   the app has the *scope* **and** the user holds an Entra *role* (or object
   ownership) that allows the operation. Scopes say what the app may ask for;
   roles decide what the user may actually do. WinAdm's own UI roles (phase 2)
   only hide buttons and are not a security boundary.
3. **Least-privileged scopes.** Use the granular scopes Microsoft added in
   2024/2025 (`User.EnableDisableAccount.All`, `User.RevokeSessions.All`,
   `User-PasswordProfile.ReadWrite.All`, `LicenseAssignment.ReadWrite.All`,
   `GroupMember.ReadWrite.All`) instead of `User.ReadWrite.All` or
   `Directory.ReadWrite.All` wherever the API allows it.
4. **Source of authority decides where a write goes.** For a user with
   `onPremisesSyncEnabled = true`, synced attributes, password, enabled state
   and on-prem group membership are written in **AD**, not Graph. Graph is used
   for cloud-only users, cloud groups, licenses, sessions and MFA methods.
5. **Consent once, up front.** All MVP Graph scopes are admin-consented in one
   step by the setup script (see [Setting up an organization](#setting-up-an-organization)).
   Incremental consent is not useful here because almost every scope requires
   admin consent anyway.

## Summary: Microsoft Graph delegated scopes for the MVP

| Scope | Admin consent | Used by |
| --- | --- | --- |
| `openid`, `profile`, `offline_access` | No | Sign-in, token refresh |
| `User.Read` | No | Signed-in technician's own profile |
| `User.Read.All` | Yes | Search, user view |
| `Group.Read.All` | Yes | Search (groups), user view (group names), group picker |
| `GroupMember.Read.All` | Yes | User view (`memberOf`) — covered by `Group.Read.All`, listed for clarity, do not request both |
| `Device.Read.All` | Yes | Search (Entra devices) |
| `Organization.Read.All` | Yes | Tenant info, `subscribedSkus` (license names and free seats) |
| `AuditLog.Read.All` | Yes | User view: `signInActivity` (last sign-in) |
| `UserAuthenticationMethod.Read.All` | Yes | User view: MFA methods |
| `User-PasswordProfile.ReadWrite.All` | Yes | Quick action: reset password (cloud-only users) |
| `User.EnableDisableAccount.All` | Yes | Quick action / offboarding: disable or enable (cloud-only users) |
| `User.RevokeSessions.All` | Yes | Quick action / offboarding: revoke sessions |
| `GroupMember.ReadWrite.All` | Yes | Quick action / onboarding / offboarding: add or remove group members |
| `User.ReadWrite.All` | Yes | Onboarding: create cloud-only users, set manager, set `usageLocation`, edit attributes |
| `LicenseAssignment.ReadWrite.All` | Yes | Onboarding / offboarding: assign and remove licenses |
| `RoleManagement.Read.Directory` | Yes | Phase 2 security overview: privileged role assignments (active and PIM-eligible) |
| `IdentityRiskEvent.Read.All` | Yes | Phase 2 security overview: risky sign-ins (`riskDetections`) |

Final scope list (MVP: 12 scopes plus the four OIDC/basic ones; the last line is the phase 2 security overview, Intune scopes are listed below):

```
openid profile offline_access User.Read
User.Read.All Group.Read.All Device.Read.All Organization.Read.All
AuditLog.Read.All UserAuthenticationMethod.Read.All
User-PasswordProfile.ReadWrite.All User.EnableDisableAccount.All
User.RevokeSessions.All GroupMember.ReadWrite.All
User.ReadWrite.All LicenseAssignment.ReadWrite.All
RoleManagement.Read.Directory IdentityRiskEvent.Read.All
```

The last line was added in phase 2 for the security overview (see
[9. Security overview](#9-security-overview-phase-2)). Organizations that set
up WinAdm before that run the setup script again.

Deliberately **not** requested in the MVP: `Directory.ReadWrite.All`,
`Directory.AccessAsUser.All`, `RoleManagement.ReadWrite.*` (phase 2 only reads roles), `User.DeleteRestore.All`
(offboarding disables, it does not delete) and `UserAuthenticationMethod.ReadWrite.All`
(MFA reset is phase 2).

### Added in phase 2: Intune and devices

| Scope | Admin consent | Used by |
| --- | --- | --- |
| `DeviceManagementManagedDevices.Read.All` | Yes | Devices window: the user's Intune devices, compliance, model, serial, last sync |
| `DeviceManagementManagedDevices.PrivilegedOperations.All` | Yes | Devices window: sync, remote lock, retire, wipe |
| `BitlockerKey.Read.All` | Yes | Devices window: show a BitLocker recovery key (`BitlockerKey.ReadBasic.All` only lists key IDs, which is not enough) |
| `DeviceLocalCredential.Read.All` | Yes | Devices window: show the Windows LAPS password (`DeviceLocalCredential.ReadBasic.All` only shows metadata) |

The setup script requests these together with the MVP scopes. Details and
roles are in [8. Intune and devices](#8-intune-and-devices-phase-2).

`User.ReadWrite.All` is the one broad scope left. It is needed because Graph
has no narrower scope for creating users. If onboarding is later restricted to
hybrid tenants only (users created in AD), it can be dropped.

## Exchange Online

The MVP manages mailboxes through the ExchangeOnlineManagement module
(PowerShell SDK, module 3.x) using a delegated token that WinAdm acquires with
MSAL and passes in:

```powershell
Connect-ExchangeOnline -AccessToken $token -UserPrincipalName $upn -ShowBanner:$false
```

- **App registration permission:** API *Office 365 Exchange Online*, delegated
  permission `Exchange.Manage`. Token resource:
  `https://outlook.office365.com/.default`. Admin consent required.
- **Alternative to evaluate:** Microsoft's REST
  [Exchange Online Admin API](https://learn.microsoft.com/exchange/reference/admin-api-authentication)
  (GA in 2026) uses delegated `Exchange.AdminAPI.Manage` and covers a fixed set
  of endpoints (`/Mailbox`, `/MailboxFolderPermission`,
  `/DistributionGroupMember`, …). If it covers all MVP mailbox operations it
  would remove the PowerShell runtime dependency. To be checked in phase 0.
- **RBAC is the real gate.** The token only lets WinAdm connect. Which cmdlets
  run is decided by the user's Exchange role groups or Entra roles.

| MVP operation | Cmdlet | Minimum Exchange RBAC |
| --- | --- | --- |
| Read mailbox (type, size, aliases, forwarding) | `Get-EXOMailbox`, `Get-EXOMailboxStatistics` | View-Only Recipients (role group *View-Only Organization Management*) |
| Convert to shared mailbox | `Set-Mailbox -Type Shared` | Mail Recipients (role group *Recipient Management*) |
| Grant delegate access (Full Access / Send As) | `Add-MailboxPermission`, `Add-RecipientPermission` | Mail Recipients (*Recipient Management*) |
| Set auto-reply | `Set-MailboxAutoReplyConfiguration` | Mail Recipients (*Recipient Management*) |
| Set forwarding | `Set-Mailbox -ForwardingSmtpAddress` | Mail Recipients (*Recipient Management*) |
| Set aliases / mailbox settings from template | `Set-Mailbox` | Mail Recipients (*Recipient Management*) |

Entra equivalent: **Exchange Recipient Administrator** covers all of the above.
Exchange Administrator works but is broader than needed.

Hybrid note: for users whose mailbox is still on-prem (remote mailbox in EXO),
`proxyAddresses` and mailbox type are owned by on-prem Exchange. The MVP
targets cloud mailboxes only and shows a read-only warning for on-prem ones.

## On-premises Active Directory

WinAdm binds over LDAP (System.DirectoryServices.Protocols) with Kerberos as the
logged-on Windows user, with signing and sealing enabled (or LDAPS on 636).
Password resets **require** an encrypted connection; the app refuses to reset
over a plain bind.

Recommendation for organizations: do **not** use Domain Admins or Account
Operators. Delegate on the OUs that hold managed users and groups (Delegation
of Control wizard or `dsacls`) to a group such as `WinAdm-Operators`.

| MVP operation | Right needed (on the target OU, applies to descendant User or Group objects) |
| --- | --- |
| Search and user view | Authenticated Users default read is enough. `lastLogonTimestamp`, `lockoutTime`, `pwdLastSet` are readable by default |
| Reset password | Extended right *Reset Password* + Write `pwdLastSet` (for "must change at next logon") |
| Unlock | Write `lockoutTime` |
| Disable / enable | Write `userAccountControl` |
| Add / remove group member | Write `member` on the group objects |
| Create user (onboarding) | *Create User objects* on the target OU + the write rights above + Write on template attributes (`department`, `title`, `manager`, `company`, `proxyAddresses`, `homeDirectory`…) |
| Move to "leavers" OU (offboarding) | *Delete User objects* on the source OU + *Create User objects* on the leavers OU (a move is a rename across OUs) |
| Clear manager / description on offboarding | Write the respective attributes |

Protected accounts (`adminCount = 1`, members of AdminSDHolder-protected
groups) do not inherit OU delegation. WinAdm should show them as read-only and
explain why, rather than fail with access denied.

Triggering an Entra Connect delta sync is **not** in the MVP (it needs remoting
rights on the sync server). After AD writes the app shows "changes appear in
Entra after the next sync (normally within 30 min)".

## Per-feature mapping

Roles listed are the least-privileged built-in Entra roles that make the
feature work. An organization can use a custom role instead.

### 1. Sign-in and connection

| System | Needs |
| --- | --- |
| Graph | `openid profile offline_access User.Read` |
| Entra role | None |
| Exchange | Token for `https://outlook.office365.com/.default` (acquired silently after the Graph sign-in) |
| AD | Domain-joined machine or `runas /netonly` with a domain account; any authenticated user can bind |

### 2. Search (users, groups, devices in AD and Entra)

| System | Needs |
| --- | --- |
| Graph | `User.Read.All`, `Group.Read.All`, `Device.Read.All`. Uses `$search` with `ConsistencyLevel: eventual` |
| Entra role | None for basic reads if default user permissions are unrestricted. If the tenant has set *Restrict non-admin users from reading other users* or similar, **Directory Readers** or **Global Reader** |
| AD | Default read |

### 3. User view

| Data | Graph scope | Entra role |
| --- | --- | --- |
| Attributes, `onPremisesSyncEnabled`, `assignedLicenses` | `User.Read.All` | None (see search) |
| Groups (`memberOf`) | `Group.Read.All` | None |
| License names | `Organization.Read.All` (`subscribedSkus`) | None |
| Last sign-in (`signInActivity`) | `AuditLog.Read.All` + `User.Read.All` | **Reports Reader**, Security Reader or Global Reader. Tenant needs Entra ID P1 |
| MFA methods | `UserAuthenticationMethod.Read.All` | **Authentication Administrator** (masked phone numbers) or Global Reader |
| Mailbox | Exchange (see above) | View-Only Organization Management or Exchange Recipient Administrator |

The view must degrade gracefully: if a call returns 403 the field shows
"no permission" instead of failing the whole card.

### 4. Quick actions

| Action | Cloud-only user (Graph) | Synced user (AD) | Entra role for the Graph path |
| --- | --- | --- | --- |
| Reset password | `User-PasswordProfile.ReadWrite.All` | Reset Password right | **Helpdesk Administrator** (non-admin users only) / User Administrator |
| Unlock | n/a (Entra smart lockout cannot be cleared via Graph) | Write `lockoutTime` | — |
| Disable / enable | `User.EnableDisableAccount.All` | Write `userAccountControl` | **User Administrator** |
| Revoke sessions | `User.RevokeSessions.All` (always Graph, also for synced users) | — | **Helpdesk Administrator** / User Administrator |
| Add / remove group | `GroupMember.ReadWrite.All` (cloud groups) | Write `member` (synced groups) | **Groups Administrator**, or owner of the group |

Admin accounts: Helpdesk and User Administrators cannot reset passwords of
users who hold privileged roles. Expect 403 and show a clear message.

### 5. Onboarding templates

| Step | Graph scope | Entra role | AD / Exchange |
| --- | --- | --- | --- |
| Create user (hybrid tenant) | — | — | Create User objects in target OU, write template attributes |
| Create user (cloud-only tenant) | `User.ReadWrite.All` | **User Administrator** | — |
| Set `usageLocation` and manager | `User.ReadWrite.All` | User Administrator | AD: write `manager` |
| Assign licenses | `LicenseAssignment.ReadWrite.All` | **License Administrator** (or User Administrator) | — |
| Group memberships | `GroupMember.ReadWrite.All` | Groups Administrator | Write `member` |
| Mailbox settings (aliases, calendar rights) | — | Exchange Recipient Administrator | `Set-Mailbox`, `Add-MailboxFolderPermission` |

Hybrid flow: create in AD, wait for the object to appear in Entra (poll Graph by
`onPremisesImmutableId` / UPN), then set `usageLocation` and licenses. The
mailbox step runs after licensing has provisioned the mailbox, which can take
several minutes; the template run must support a "waiting" state.

### 6. Guided offboarding

| Step | Graph scope | Entra role | AD / Exchange |
| --- | --- | --- | --- |
| Disable account | `User.EnableDisableAccount.All` (cloud-only) | User Administrator | Write `userAccountControl` (synced) |
| Revoke sessions | `User.RevokeSessions.All` | Helpdesk Administrator | — |
| Remove licenses | `LicenseAssignment.ReadWrite.All` | License Administrator | — |
| Remove from groups | `GroupMember.ReadWrite.All` | Groups Administrator | Write `member` |
| Convert to shared mailbox | — | Exchange Recipient Administrator | `Set-Mailbox -Type Shared` |
| Set delegate, auto-reply, forwarding | — | Exchange Recipient Administrator | `Add-MailboxPermission`, `Set-MailboxAutoReplyConfiguration`, `Set-Mailbox` |
| Move to leavers OU | — | — | Delete child (source OU) + Create child (leavers OU) |

Order matters: convert to shared **before** removing the Exchange license,
otherwise the mailbox enters the 30-day soft-delete grace period.

### 7. Log

The audit log is written to the local SQLite database on the technician's
machine. It needs **no** Graph scope or role. (Reading Entra's own audit log,
`AuditLog.Read.All` on `directoryAudits`, is a phase 2 feature and already
covered by the MVP scope list.)

### 8. Intune and devices (phase 2)

The *Manage devices…* button on the user card opens the user's Intune devices.

| Feature | Graph call | Scope | Least-privileged role |
| --- | --- | --- | --- |
| List the user's devices, compliance and details | `GET /users/{id}/managedDevices` | `DeviceManagementManagedDevices.Read.All` | **Intune** role with *Managed devices: Read* (built-in *Help Desk Operator* or *Read Only Operator*) |
| Sync | `POST /deviceManagement/managedDevices/{id}/syncDevice` | `DeviceManagementManagedDevices.PrivilegedOperations.All` | Intune *Help Desk Operator* (remote task *Sync devices*) |
| Remote lock (iOS, iPadOS, Android, macOS) | `POST …/remoteLock` | same | Intune *Help Desk Operator* (remote task *Remote lock*) |
| Retire | `POST …/retire` | same | Intune *Help Desk Operator* (remote task *Retire*) |
| Wipe | `POST …/wipe` with `keepEnrollmentData`, `keepUserData` | same | Intune *Help Desk Operator* (remote task *Wipe*), or Intune Administrator |
| List BitLocker key IDs | `GET /informationProtection/bitlocker/recoveryKeys?$filter=deviceId eq '{entraDeviceId}'` | `BitlockerKey.Read.All` | **Helpdesk Administrator**, Cloud Device Administrator, Security Reader or Global Reader |
| Show a BitLocker recovery key | `GET /informationProtection/bitlocker/recoveryKeys/{id}?$select=key` | `BitlockerKey.Read.All` | **Helpdesk Administrator** or Cloud Device Administrator (readers see the ID, not the key) |
| Show the Windows LAPS password | `GET /directory/deviceLocalCredentials/{entraDeviceId}?$select=credentials` | `DeviceLocalCredential.Read.All` | **Cloud Device Administrator** or Intune Administrator |

Notes:

- BitLocker and LAPS reads must send the `ocp-client-name` and
  `ocp-client-version` headers. WinAdm sends `WinAdm` and its version, so the
  tenant's own audit log (*Read BitLocker key*, *Recover device local
  administrator password*) shows which app read the secret.
- WinAdm also writes every key or password view to its own change log
  (*View BitLocker recovery key*, *View local admin password (LAPS)*), with
  the device and key ID but never the secret.
- Retire and wipe ask the technician to type the device name. Wipe is
  refused on personal devices (Intune ownership *Personal*); use retire there.
- Intune cannot remote-lock Windows devices, so the Lock button is hidden for
  them.
- Intune role assignments are made in the Intune admin center under *Tenant
  administration > Roles*. An Entra role is not enough for the remote actions
  unless it is Intune Administrator or Global Administrator.
- Which buttons a technician sees also depends on their WinAdm role; see
  [roles.md](roles.md).
- Not yet verified against a live tenant, like the rest of this document.

### 9. Security overview (phase 2)

Read-only. Each section degrades on its own: if a call returns 403 (or 400 for
a premium-only endpoint in a tenant without the license), the window shows a
warning for that section and still shows the rest.

| Section | Graph call | Scope | Entra role | Tenant license |
| --- | --- | --- | --- | --- |
| Accounts without MFA | `GET /reports/authenticationMethods/userRegistrationDetails` | `AuditLog.Read.All` | **Reports Reader**, Security Reader or Global Reader | Entra ID P1 |
| Inactive accounts | `GET /users?$select=…,signInActivity` | `User.Read.All` + `AuditLog.Read.All` | Reports Reader, Security Reader or Global Reader | Entra ID P1 |
| Expired passwords | `GET /users?$select=…,lastPasswordChangeDateTime,passwordPolicies` | `User.Read.All` | None | — |
| Privileged roles (active) | `GET /roleManagement/directory/roleAssignments?$expand=principal`, `GET /roleManagement/directory/roleDefinitions` | `RoleManagement.Read.Directory` | **Directory Readers**, Security Reader or Global Reader | — |
| Privileged roles (PIM-eligible) | `GET /roleManagement/directory/roleEligibilitySchedules?$expand=principal` | `RoleManagement.Read.Directory` | Same as above | Entra ID P2 (left out without it) |
| Risky sign-ins | `GET /identityProtection/riskDetections` (last 90 days, `activity = signin`) | `IdentityRiskEvent.Read.All` | **Security Reader**, Security Operator or Global Reader | Entra ID P2 |

Notes:

- "Expired" means older than the maximum password age set in the window
  (default 90 days), not the tenant's own expiry policy. Most cloud tenants no
  longer expire passwords, and for synced users the AD domain policy decides.
  Accounts with `DisablePasswordExpiration` are never listed.
- A user missing from `userRegistrationDetails` counts as "no MFA registered".
- "Highly privileged" roles are a fixed list of built-in role template IDs in
  `SecurityOverviewAnalyzer`. A holder of such a role without MFA or without a
  sign-in in the inactivity window is marked "needs attention".
- On-prem only accounts (no Entra object) are not covered yet; the AD connector
  will add `lastLogonTimestamp` and `pwdLastSet`.

### 10. License optimization (phase 2)

Read-only. Licenses are removed through quick actions or offboarding, which
need `LicenseAssignment.ReadWrite.All` (see above).

| Data | Graph call | Scope | Entra role |
| --- | --- | --- | --- |
| Bought and assigned seats per SKU | `GET /subscribedSkus` | `Organization.Read.All` (already in the MVP list) | None (any member can read it; Global Reader for guests) |
| Who holds which license | `GET /users?$select=…,assignedLicenses` | `User.Read.All` | None |
| Inactive license holders | `signInActivity` as above | `AuditLog.Read.All` | Reports Reader. Without it only disabled holders are listed |

Microsoft Graph has no price data. Monthly prices per SKU part number start
from built-in US list prices (Microsoft's July 2026 price list, per user and
month, annual commitment) and are edited in the window. Edits are saved per
tenant in `%LOCALAPPDATA%\WinAdm\LicensePrices\<tenant>.json`. SKUs without
a price are left out of the totals and named in the window.

## Recommended role bundles for organizations

| Persona | Entra roles | Exchange | AD |
| --- | --- | --- | --- |
| Read-only / auditor (incl. security overview) | Global Reader | (Global Reader includes view-only Exchange) | Default read |
| Service desk (level 1) | Helpdesk Administrator, Authentication Administrator, Reports Reader | View-Only Organization Management | Reset Password, write `lockoutTime` on user OUs |
| IT admin (full MVP) | User Administrator, License Administrator, Groups Administrator, Authentication Administrator, Reports Reader, Exchange Recipient Administrator | Included via Exchange Recipient Administrator | Full delegation from the AD table on user and group OUs, plus leavers OU |

Customers using PIM should make these roles eligible and have technicians
activate them before a session. WinAdm reads the user's active roles via
`/me/memberOf` (covered by `User.Read`) only to grey out buttons.

## App registration (one per organization)

WinAdm is free and has no vendor-owned app registration. Each organization
creates **its own single-tenant registration** in its own tenant with
[`scripts/New-WinAdmAppRegistration.ps1`](../scripts/New-WinAdmAppRegistration.ps1).
This means:

- No publisher verification, no multi-tenant consent screen and no dependency
  on a vendor tenant that could disappear.
- The organization owns the registration and can see, restrict or delete it
  like any other enterprise app.
- WinAdm asks for the **client ID** and **tenant ID** on first run and stores
  them locally per connection profile. MSPs run the script once in each
  customer tenant and get one profile per customer.

What the script creates:

| Setting | Value |
| --- | --- |
| Display name | `WinAdm` (overridable with `-DisplayName`) |
| Supported account types | This organization only (`AzureADMyOrg`) |
| Platform | *Mobile and desktop applications* |
| Redirect URIs | `ms-appx-web://microsoft.aad.brokerplugin/{client-id}` (WAM broker), `http://localhost` (system browser fallback) |
| Allow public client flows | Yes (`isFallbackPublicClient = true`) |
| Client secrets / certificates | None. A public client cannot keep a secret |
| API permissions | The Graph delegated scopes above + Office 365 Exchange Online `Exchange.Manage` (delegated) |
| Admin consent | Granted by the script for all users of the tenant (`oauth2PermissionGrant`, `consentType = AllPrincipals`) |
| Assignment required | Yes. Only users or groups passed with `-AssignGroupId` (or assigned later in *Enterprise applications*) can sign in |

The script resolves permission IDs by name from the Graph and Exchange service
principals in the tenant, so it has no hard-coded GUIDs to go stale. It is
idempotent: running it again with the same display name updates the existing
registration (for example to add scopes in a new WinAdm version) instead of
creating a duplicate.

MSAL.NET client setup (for the app code):

```csharp
var app = PublicClientApplicationBuilder.Create(profile.ClientId)
    .WithAuthority(AzureCloudInstance.AzurePublic, profile.TenantId)
    .WithParentActivityOrWindow(() => windowHandle)
    .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows))
    .Build();
// Token cache persisted with Microsoft.Identity.Client.Extensions.Msal (DPAPI),
// one cache per connection profile.
```

Graph and Exchange are separate resources, so WinAdm holds two tokens:
`https://graph.microsoft.com/.default` and
`https://outlook.office365.com/.default`. Requesting `.default` returns exactly
the scopes that were consented, which keeps the code independent of the scope
list.

## Setting up an organization

1. An admin with **Cloud Application Administrator** or **Application
   Administrator** (both can create app registrations and grant admin consent
   for delegated Graph permissions; Privileged Role Administrator or Global
   Administrator also work) runs, in PowerShell 7 with the
   `Microsoft.Graph.Applications` and `Microsoft.Graph.Identity.SignIns`
   modules installed:

   ```powershell
   ./scripts/New-WinAdmAppRegistration.ps1 -TenantId contoso.onmicrosoft.com `
       -AssignGroupId <object id of WinAdm-Operators>
   ```

   The script signs in interactively with `Application.ReadWrite.All`,
   `DelegatedPermissionGrant.ReadWrite.All` and
   `AppRoleAssignment.ReadWrite.All`, and prints the client ID and tenant ID.
2. A technician starts WinAdm, enters the two IDs once, and signs in.
3. Recommended hardening, documented in the admin guide:
   - Keep *Assignment required* on and manage access through the
     `WinAdm-Operators` group.
   - Target the app with a Conditional Access policy (phishing-resistant MFA,
     compliant device).
   - Keep user consent disabled tenant-wide; it is not needed.

When a new WinAdm version needs a new scope (for example phase 2 Intune), the
release notes say so and the admin runs the new version of the script. WinAdm
checks the `scp` claim at start-up and shows "Your administrator needs to run
the setup script again" with the missing scopes, instead of failing on first
use.

## Open questions

These must be confirmed in a Microsoft 365 developer tenant and a lab AD before
release (no test environment exists yet):

1. Does `Connect-ExchangeOnline -AccessToken` with a token from the
   organization's own public client app and `Exchange.Manage` work for all MVP cmdlets? Microsoft
   documents the delegated custom-app path mainly for the Admin API.
2. Does the Exchange Online Admin API cover `Set-Mailbox -Type Shared`,
   mailbox permissions and auto-reply? If yes, prefer it over the PowerShell SDK.
3. Can a Helpdesk Administrator call `revokeSignInSessions` on non-admin users
   with only `User.RevokeSessions.All` (expected yes)?
4. Exact behaviour when restricted default user permissions are enabled in
   the tenant (search may need Directory Readers).
5. Whether MSP technicians can sign in through GDAP to a customer's own
   WinAdm registration (phase 2 concern; GDAP roles map to the same Entra
   roles listed here).
6. Run the setup script end to end in a developer tenant, including a tenant
   without Exchange Online (the script then skips the Exchange permission).

## Sources

- [Microsoft Graph permissions reference](https://learn.microsoft.com/graph/permissions-reference)
- [Get deviceLocalCredentialInfo](https://learn.microsoft.com/graph/api/devicelocalcredentialinfo-get) — `DeviceLocalCredential.Read.All`, `ocp-client-name` header
- [Get bitlockerRecoveryKey](https://learn.microsoft.com/graph/api/bitlockerrecoverykey-get) — `BitlockerKey.Read.All`, roles that can read the key
- [managedDevice: wipe](https://learn.microsoft.com/graph/api/intune-devices-manageddevice-wipe) — `DeviceManagementManagedDevices.PrivilegedOperations.All`
- [user: revokeSignInSessions](https://learn.microsoft.com/graph/api/user-revokesigninsessions) — least privileged `User.RevokeSessions.All`
- [List authentication methods](https://learn.microsoft.com/graph/api/authentication-list-methods) — roles Global Reader, Authentication Administrator, Privileged Authentication Administrator
- [New Graph permissions for user accounts (Office 365 IT Pros, Feb 2025)](https://office365itpros.com/2025/02/04/graph-permissions-for-user-accounts/)
- [Grant tenant-wide admin consent](https://learn.microsoft.com/entra/identity/enterprise-apps/grant-admin-consent)
- [Grant and revoke API permissions programmatically](https://learn.microsoft.com/powershell/microsoftgraph/how-to-grant-revoke-api-permissions)
- [Exchange Online Admin API authentication](https://learn.microsoft.com/exchange/reference/admin-api-authentication)
- [Connect-ExchangeOnline](https://learn.microsoft.com/powershell/module/exchangepowershell/connect-exchangeonline)
