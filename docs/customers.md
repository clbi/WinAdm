# Several customers (tenants and forests)

WinAdm can keep several customers side by side, which is what a consultant or
an MSP needs. A **customer** is one Entra ID tenant and, optionally, the
on-premises AD forest that syncs to it. Pick the customer in the menu at the
top of the main window; WinAdm opens that customer's window in the same place.

- **No new sign-in when switching back.** Each customer you have opened keeps
  its own session, search and selected user while WinAdm runs, and MSAL keeps
  each customer's tokens in its own cache, so the next start can usually sign
  in silently too.
- **Nothing is shared between customers.** Each one has its own change log,
  onboarding templates and sign-in cache.
- **Nothing leaves the PC.** The customer list is a local file. There is no
  central server.

## Adding a customer

Click **Customers…** next to the menu, then **New**:

| Field | Meaning |
| --- | --- |
| Name | What you call the customer in the menu |
| Connection | `Live` for a real tenant, `Demo` for built-in data |
| Tenant ID or domain | The customer's directory (tenant) ID or a verified domain |
| Application (client) ID | From the WinAdm app registration in *that* tenant, see [live-mode.md](live-mode.md#1-register-the-app-once-per-tenant) |
| Sign in with the Windows account broker | Clear it to use the system browser instead |
| AD forest or domain controller (optional) | Where WinAdm binds over LDAP when a change touches a synced object, such as `corp.contoso.com`. Empty uses the domain you are logged on to (`ActiveDirectory:Server`) |
| Use LDAPS | Port 636 instead of signed and sealed LDAP on 389 (`ActiveDirectory:UseLdaps`) |
| Leavers OU (optional) | Where offboarding moves this customer's leavers. Empty skips the step (`ActiveDirectory:LeaversOu`) |

Every customer needs its own app registration, since WinAdm registrations are
single-tenant. Editing the customer that is open reopens it with the new
settings. Removing a customer only removes it from this PC; nothing changes in
its tenant, and its change log stays on disk.

## Demo customers

WinAdm comes with two made-up customers, **Fabrikam (demo)** and
**Northwind Traders (demo)**, each with its own users, domain and forest, so
switching can be tried without a tenant. They can be removed like any other
customer.

## Where it is stored

| What | Where |
| --- | --- |
| Customer list and the one used last | `%APPDATA%\WinAdm\profiles.json` |
| Change log, templates | `%LOCALAPPDATA%\WinAdm\Profiles\<id>\` |
| Sign-in cache | `%APPDATA%\WinAdm\Profiles\<id>\cache` |

The first time WinAdm runs with customers, it creates the list from
`settings.json`: a valid live configuration becomes the first customer
(id `default`) and keeps using the folders it used before, as does the
Fabrikam demo. After that, the tenant and AD settings in `settings.json` are no
longer read; manage customers in the app or edit `profiles.json` while WinAdm
is closed. `Roles` is still read from `settings.json` on every start and
applies to every customer.
