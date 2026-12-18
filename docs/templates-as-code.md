# Templates as code

Onboarding templates can be exported to one JSON file, reviewed, kept in source control and imported on another machine or in another tenant.

In the app: **Templates → Export…** writes every saved template. **Import…** shows what the file would add, update or skip before anything is saved.

## File format

```json
{
  "format": "winadm-templates",
  "version": 1,
  "exportedAt": "2026-12-18T12:00:00Z",
  "templates": [
    {
      "id": "sales",
      "name": "Sales staff",
      "home": "ActiveDirectory",
      "organizationalUnit": "OU=Sales,OU=Users,DC=contoso,DC=com",
      "naming": { "displayName": "{First} {Last}", "userPrincipalName": "{first}.{last}", "samAccountName": "{first:3}{last:3}", "mail": "{first}.{last}", "domain": "contoso.com" },
      "groups": [ { "id": "<group object id>", "displayName": "SG-Sales" } ],
      "licenses": [ { "skuId": "<sku id>", "name": "Microsoft 365 E3" } ],
      "mailbox": { "aliasFormats": [ "{f}{last}@contoso.com" ], "language": "sv-SE", "timeZone": "W. Europe Standard Time", "archiveEnabled": true },
      "department": "Sales",
      "usageLocation": "SE",
      "mustChangePassword": true
    }
  ]
}
```

- Templates are sorted by name and indented, so a diff shows only what changed.
- `id` decides whether an import adds a template or replaces the saved one with the same id.
- Comments (`//`) and trailing commas are allowed, and lists that are left out are read as empty.
- A single template file from `%LOCALAPPDATA%\WinAdm\Templates\<tenant>\` can be imported as it is.
- Templates with errors (no name, no domain, an AD template without an OU, bad naming tokens) are skipped.
- Groups and licenses are matched by id. Importing into another tenant warns about every group or license that does not exist there; fix them in the template editor after the import.
- A file with a higher `version` than the app knows is refused, so an old WinAdm never half-reads a newer file.
