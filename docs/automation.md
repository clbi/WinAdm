# Scheduled actions and custom scripts

Both features keep everything on the admin's computer. There is no server or service. With several customers (see [customers.md](customers.md)), each customer has its own scripts and schedule, and every customer window that is signed in runs its own due actions.

## Custom PowerShell scripts

**Scripts** in the main window holds the script library. A script can run as:

- a step in an onboarding template (ticked under *Scripts* in the template editor; runs after the account is created),
- a step in offboarding (ticked on the first page of the wizard; runs after every other step),
- a scheduled action (see below).

The script reads the user it runs for from `$WinAdm`:

| Variable | Value |
| --- | --- |
| `$WinAdm.UserPrincipalName` | `anna.berg@contoso.com` |
| `$WinAdm.DisplayName` | `Anna Berg` |
| `$WinAdm.Mail` | primary address, may be empty |
| `$WinAdm.SamAccountName` | AD logon name, empty for cloud-only users |
| `$WinAdm.UserId` | the object id WinAdm uses |
| `$WinAdm.Trigger` | `Onboarding`, `Offboarding` or `Scheduled` |

The values are passed as `WINADM_*` environment variables and copied into `$WinAdm` by a short preamble, so a name with quotes or `$(...)` in it is never run as code.

`Write-Output` is shown to the admin as the result. `throw`, an unhandled error (`$ErrorActionPreference` is `Stop`) or `exit` with a non-zero code fails the step. A script that runs longer than its timeout (300 seconds by default) is stopped.

Scripts run in a new PowerShell process (PowerShell 7 if installed, otherwise Windows PowerShell 5.1) as the Windows user running WinAdm, with `-NoProfile -NonInteractive -ExecutionPolicy Bypass`. They can do anything that user can, so only add scripts you trust. The change log records that a script ran, for whom and whether it worked, but not its output.

In demo mode scripts are never run. The demo host reports what would have run, and a script with a line starting with `throw` fails so failures can be tried out.

Scripts are JSON files in `%LOCALAPPDATA%\WinAdm\Scripts\<tenant>\`, one per script.

## Scheduled actions

**Schedule…** on the user card puts an action on the schedule for a date and time (the admin's local time):

- disable or enable the account,
- sign out everywhere,
- remove all licenses,
- remove from all groups,
- run a custom script.

The offboarding wizard can also keep the licenses and schedule their removal a number of days later (30 by default), for example to give the manager time to copy files from OneDrive.

**Scheduled** in the main window lists pending actions, with **Run now** and **Cancel**, and the history of finished ones.

How they run:

- WinAdm checks once at sign-in and then every minute while it is open and signed in to that tenant. An action whose time passed while WinAdm was closed runs at the next sign-in, so the date is "on or after", not exact.
- The change is worked out from the user's state when it runs, not when it was scheduled. Removing licenses from a user who has none succeeds with "Nothing to change".
- Each run is an ordinary operation in the change log, named `Scheduled: …` and logged under the admin who is signed in when it runs. Scheduling and cancelling are logged too.
- Only the Admin role (see [roles.md](roles.md)) sees scripts and scheduling, and due actions only run while an Admin is signed in.

The schedule is one JSON file per tenant: `%LOCALAPPDATA%\WinAdm\Schedules\<tenant>.json`. Finished and cancelled actions stay in it as history.
