# HR import

Create many new employees at once from a CSV or Excel file, using the onboarding templates.

In the app: **HR import → Open file…**. Every row is planned and shown with its final UPN, SAM account name, template and any problems. Untick rows you do not want, then **Create**. Nothing is written before that. **Save sample file…** gives a CSV with the expected columns.

## Columns

The first row must hold column names. Case, spaces and punctuation are ignored, and Swedish names work too.

| Field | Headers understood |
| --- | --- |
| First name (required) | First name, Given name, Förnamn |
| Last name (required) | Last name, Surname, Efternamn |
| Department | Department, Avdelning |
| Job title | Job title, Title, Position, Titel, Befattning, Roll |
| Office | Office, Location, Site, Kontor, Ort |
| Mobile phone | Mobile phone, Mobile, Phone, Mobil, Telefon |
| Manager | Manager, Manager email, Manager UPN, Chef, Närmaste chef |
| Template | Template, Mall (template name or id) |
| UPN, SAM, mail override | UPN, SAM account name, Mail |

Other columns are listed as "not used" and ignored. A column called "Email" is deliberately not read, since HR files often hold a private address there.

## Rules

- Files: `.csv` or `.txt` separated by semicolon, comma or tab (UTF-8 or Excel's Windows-1252), and `.xlsx` (first sheet). Old `.xls` must be saved as `.xlsx` or CSV first.
- A row without a template uses the template chosen in the window.
- Values in the file replace the template's defaults for department, job title and office.
- Managers are matched by UPN, mail, SAM account name or, if unique, display name.
- Names stay unique across the whole file and the directory: two Anna Bergs become `anna.berg` and `anna.berg2`. Fixed aliases in a template do not get numbers, so a clash there is an error to fix by hand.
- Rows whose name matches an existing account, or another row, get a warning to check it is a new person.
- Each person is a separate operation in the change log. If one fails, the rest carry on.
- After the run, **Save results…** writes a CSV with the new accounts and their initial passwords for hand-over. The passwords are never written to the change log; treat the results file as secret.

HR import works in demo mode and in live mode (Graph for cloud accounts, LDAP for AD accounts). It needs the same role as creating one user (Admin, see [roles](roles.md)).
