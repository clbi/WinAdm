# WinAdm permissions model (MVP)

This document maps every MVP feature to the **minimum** permissions it needs in
each system WinAdm talks to, and describes how the multi-tenant app
registration is set up and consented in a customer tenant.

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
   step during tenant onboarding (see [Consent](#consent-and-tenant-onboarding)).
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

Final MVP scope list (12 scopes plus the four OIDC/basic ones):

```
openid profile offline_access User.Read
User.Read.All Group.Read.All Device.Read.All Organization.Read.All
AuditLog.Read.All UserAuthenticationMethod.Read.All
User-PasswordProfile.ReadWrite.All User.EnableDisableAccount.All
User.RevokeSessions.All GroupMember.ReadWrite.All
User.ReadWrite.All LicenseAssignment.ReadWrite.All
```

Deliberately **not** requested in the MVP: `Directory.ReadWrite.All`,
`Directory.AccessAsUser.All`, `RoleManagement.*`, `User.DeleteRestore.All`
(offboarding disables, it does not delete), `UserAuthenticationMethod.ReadWrite.All`
(MFA reset is phase 2), `DeviceManagement*` (Intune is phase 2),
`BitlockerKey.Read.All` and `DeviceLocalCredential.Read.All` (phase 2).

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

Recommendation for customers: do **not** use Domain Admins or Account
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
feature work. A customer can use a custom role instead.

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

## Recommended role bundles for customers

| Persona | Entra roles | Exchange | AD |
| --- | --- | --- | --- |
| Read-only / auditor | Global Reader | (Global Reader includes view-only Exchange) | Default read |
| Service desk (level 1) | Helpdesk Administrator, Authentication Administrator, Reports Reader | View-Only Organization Management | Reset Password, write `lockoutTime` on user OUs |
| IT admin (full MVP) | User Administrator, License Administrator, Groups Administrator, Authentication Administrator, Reports Reader, Exchange Recipient Administrator | Included via Exchange Recipient Administrator | Full delegation from the AD table on user and group OUs, plus leavers OU |

Customers using PIM should make these roles eligible and have technicians
activate them before a session. WinAdm reads the user's active roles via
`/me/memberOf` (covered by `User.Read`) only to grey out buttons.

## App registration (multi-tenant public client)

One registration, owned by the vendor in the vendor's own tenant. Customers
never create their own registration; they consent to ours, which creates an
enterprise application (service principal) in their tenant.

| Setting | Value |
| --- | --- |
| Supported account types | Accounts in any organizational directory (`AzureADMultipleOrgs`). No personal Microsoft accounts |
| Platform | *Mobile and desktop applications* |
| Redirect URIs | `ms-appx-web://microsoft.aad.brokerplugin/{client-id}` (WAM broker), `http://localhost` (system browser fallback), `https://login.microsoftonline.com/common/oauth2/nativeclient` (admin consent landing) |
| Allow public client flows | Yes |
| Client secrets / certificates | None. A public client cannot keep a secret |
| API permissions | The Graph delegated scopes above + Office 365 Exchange Online `Exchange.Manage` (delegated) |
| Publisher verification | **Required before selling.** Link the registration to the vendor's Microsoft AI Cloud Partner Program (MPN) ID so customers see a verified publisher. Unverified multi-tenant apps are blocked from user consent and look untrustworthy on the consent screen |
| Branding | Name "WinAdm", logo, homepage, privacy statement and terms of service URLs (needed for the consent screen and for publisher verification) |
| Optional claims | None required |

MSAL.NET client setup (for the scaffolding):

```csharp
var app = PublicClientApplicationBuilder.Create(ClientId)
    .WithAuthority(AzureCloudInstance.AzurePublic, "organizations")
    .WithParentActivityOrWindow(() => windowHandle)
    .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows))
    .Build();
// Token cache persisted with Microsoft.Identity.Client.Extensions.Msal (DPAPI).
```

After the first sign-in, switch the authority to the user's tenant ID
(`https://login.microsoftonline.com/{tenantId}`) so that MSP technicians
working across tenants get tokens for the right customer. Multi-tenant
switching (phase 2) keeps one MSAL account per tenant.

Graph and Exchange are separate resources, so WinAdm holds two tokens:
`https://graph.microsoft.com/.default` and
`https://outlook.office365.com/.default`. Requesting `.default` returns exactly
the scopes that were consented, which keeps the code independent of the scope
list.

## Consent and tenant onboarding

Almost every MVP scope requires admin consent, so a technician cannot just sign
in and go. Onboarding a customer tenant is one step done by an admin:

1. An admin with **Privileged Role Administrator**, **Cloud Application
   Administrator** or **Application Administrator** (all can grant consent for
   delegated Graph permissions; Global Administrator also works) opens the
   consent link from WinAdm's first-run screen:
   `https://login.microsoftonline.com/{tenant-id-or-domain}/adminconsent?client_id={client-id}&redirect_uri=https://login.microsoftonline.com/common/oauth2/nativeclient`
   This grants **all** permissions configured on the registration in one go.
2. WinAdm detects the landing (`admin_consent=True`) and continues to normal
   sign-in.
3. Recommended hardening, documented in the customer guide:
   - On the enterprise application, set **Assignment required = Yes** and
     assign only the `WinAdm-Operators` group, so other users cannot even get
     a token.
   - Target the app with a Conditional Access policy (MFA or phishing-resistant
     MFA, compliant device).
   - Keep user consent disabled tenant-wide; it is not needed.

When a new version adds a scope (for example phase 2 Intune), the admin must
consent again. WinAdm should check the consented scopes in the token (`scp`
claim) at start-up and show "An administrator needs to approve new
permissions" with the consent link, instead of failing on first use.

## Open questions

These must be confirmed in a Microsoft 365 developer tenant and a lab AD before
release (no test environment exists yet):

1. Does `Connect-ExchangeOnline -AccessToken` with a token from a third-party
   multi-tenant app and `Exchange.Manage` work for all MVP cmdlets? Microsoft
   documents the delegated custom-app path mainly for the Admin API.
2. Does the Exchange Online Admin API cover `Set-Mailbox -Type Shared`,
   mailbox permissions and auto-reply? If yes, prefer it over the PowerShell SDK.
3. Can a Helpdesk Administrator call `revokeSignInSessions` on non-admin users
   with only `User.RevokeSessions.All` (expected yes)?
4. Exact behaviour when restricted default user permissions are enabled in
   the customer tenant (search may need Directory Readers).
5. Whether WAM works for MSP technicians signing in with a guest or GDAP
   relationship into customer tenants (phase 2 concern; GDAP roles map to the
   same Entra roles listed here).

## Sources

- [Microsoft Graph permissions reference](https://learn.microsoft.com/graph/permissions-reference)
- [user: revokeSignInSessions](https://learn.microsoft.com/graph/api/user-revokesigninsessions) — least privileged `User.RevokeSessions.All`
- [List authentication methods](https://learn.microsoft.com/graph/api/authentication-list-methods) — roles Global Reader, Authentication Administrator, Privileged Authentication Administrator
- [New Graph permissions for user accounts (Office 365 IT Pros, Feb 2025)](https://office365itpros.com/2025/02/04/graph-permissions-for-user-accounts/)
- [Grant tenant-wide admin consent](https://learn.microsoft.com/entra/identity/enterprise-apps/grant-admin-consent)
- [Exchange Online Admin API authentication](https://learn.microsoft.com/exchange/reference/admin-api-authentication)
- [Connect-ExchangeOnline](https://learn.microsoft.com/powershell/module/exchangepowershell/connect-exchangeonline)
