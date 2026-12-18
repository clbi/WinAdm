# Roles in WinAdm

WinAdm has three roles. The role decides which buttons the app shows. It is **not** a security boundary:
what really protects the directory is the technician's own Entra roles and AD permissions, because WinAdm
always acts as the signed-in person (delegated permissions). Give service desk staff matching Entra roles
(for example Helpdesk Administrator or Authentication Administrator) and AD delegation as well.

| Action | Admin | Service desk | Reader |
|---|:-:|:-:|:-:|
| Search, user card, change log | ✓ | ✓ | ✓ |
| Security overview, license optimization (read-only) | ✓ | ✓ | ✓ |
| Reset password | ✓ | ✓ | |
| Unlock account | ✓ | ✓ | |
| Sign out everywhere (revoke sessions) | ✓ | ✓ | |
| Enable or disable account | ✓ | | |
| Add to or remove from group | ✓ | | |
| New user (onboarding) | ✓ | | |
| Offboarding | ✓ | | |
| Edit onboarding templates | ✓ | | |
| Edit custom scripts | ✓ | | |
| Schedule actions, and run them when they come due | ✓ | | |
| Devices: list, compliance and details | ✓ | ✓ | ✓ |
| Devices: sync, remote lock | ✓ | ✓ | |
| Devices: show BitLocker recovery key | ✓ | ✓ | |
| Devices: show local admin password (LAPS) | ✓ | | |
| Devices: retire, wipe | ✓ | | |

The table lives in code in `src/WinAdm.Core/Roles/AppRole.cs` (`RolePolicy`).

## Choosing the role

Add a `Roles` section to `appsettings.json` or `%APPDATA%\WinAdm\settings.json`:

```json
"Roles": {
  "Default": "Admin",
  "AdminGroups": ["IT Admins"],
  "ServiceDeskGroups": ["Helpdesk", "0f1e2d3c-0000-0000-0000-000000000001"],
  "ReaderGroups": ["Auditors"]
}
```

- Without any group lists, everyone gets `Default` (Admin unless changed). This keeps a one-person install simple.
- With group lists, WinAdm looks up the signed-in technician's groups after sign-in (by display name or object ID)
  and picks the highest matching role. Someone in none of the listed groups gets **Reader**.
- The role is shown in the top bar.

## Demo mode

In demo mode the top bar has a role picker, so you can see what each role looks like.
Live mode has no picker; the role comes only from the settings above.
