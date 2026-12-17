# Test environment for WinAdm

WinAdm manages hybrid identities: on-prem Active Directory synced to Microsoft Entra ID, with mailboxes in Exchange Online. To develop and test it you need two things:

1. **A Microsoft 365 / Entra tenant** with Exchange Online and at least Entra ID P1.
2. **An on-prem AD lab**: a domain controller plus a server running Microsoft Entra Connect Sync, synced to that tenant.

Everything below was checked against Microsoft's public pages in December 2026. Prices change often, so confirm them before you pay.

---

## 1. Choose a tenant

| Option | Cost | What you get | Good for |
|---|---|---|---|
| **A. Microsoft 365 Developer Program (E5 sandbox)** | Free | M365 E5 sandbox, 25 licences, renews every 90 days while in use | Ideal, but only if you qualify (see below) |
| **B. Microsoft 365 Business Premium trial** | Free for 1 month, then about $24.50 per user per month | Exchange Online, Entra ID P1, Intune; up to 25 trial licences | Getting started today |
| **C. Microsoft AI Cloud Partner Program, "Partner Launch" package** | $350 per year | 5 × M365 Business Premium (no Teams), 5 × Entra ID P2, 1 × Visual Studio Enterprise IDE, $700 Azure credits | Long-term internal test tenant for a commercial product |

### A. Developer Program

The free E5 sandbox is no longer given to everyone. Microsoft lists these ways to qualify:

- a **Visual Studio Professional or Enterprise** subscription (standard, not monthly),
- membership of eligible **Microsoft AI Cloud Partner Program** tiers or the ISV programmes,
- a Premier / Unified Support contract.

Qualification is automatic and cannot be appealed. Sign up at <https://developer.microsoft.com/microsoft-365/dev-program>. If the page says "You don't currently qualify for a Microsoft 365 E5 developer subscription", use option B or C.

### B. Business Premium trial

1. Open <https://www.microsoft.com/microsoft-365/business/microsoft-365-business-premium> and choose **Try free for one month**.
2. Sign up with a **new** work account (it creates `yourname.onmicrosoft.com`). A credit card is required.
3. In the Microsoft 365 admin center, set a reminder to **cancel or extend** before day 30 (Billing › Your products; one 30-day extension is usually offered). Otherwise it converts to a paid subscription.

Business Premium includes Entra ID P1, which covers everything WinAdm needs for the MVP (group-based licensing, dynamic groups, Conditional Access for testing admin sign-in).

### C. Partner Launch (recommended once you start building in earnest)

WinAdm is a product to sell, so joining the **Microsoft AI Cloud Partner Program** makes sense anyway (it is also the path to Microsoft Marketplace and Publisher Verification for the app registration).

1. Enrol at <https://partner.microsoft.com/partnership> with your company's Entra tenant (create it with option B first, then keep it).
2. Buy **Partner Launch** ($350 per year). Benefits are activated in Partner Center › Benefits.
3. The included Business Premium and Entra ID P2 licences become your permanent test licences. The $700 Azure credit pays for an Azure-hosted lab (section 2B) for several months.

> Tip for later: an ISV app should also be tested against a *second*, foreign tenant (multi-tenant consent, a customer's admin signing in). A Business Premium trial tenant is fine for that.

### Optional: a custom domain

Synced users get `@yourtenant.onmicrosoft.com` sign-in names unless you verify a domain. Buying a cheap domain (about 100–200 SEK per year), adding it under **Settings › Domains** in the admin center and using it as the AD UPN suffix gives a more realistic lab. It is not required.

---

## 2. Build the on-prem AD lab

Target layout (one forest, one domain, `lab.winadm.test` as example):

| VM | Role | vCPU | RAM | Disk |
|---|---|---|---|---|
| `DC01` | Domain controller + DNS | 2 | 4 GB | 60 GB |
| `SYNC01` | Member server, Entra Connect Sync | 2 | 6 GB | 80 GB |
| `CL01` (optional) | Windows 11 client, domain-joined, runs WinAdm | 2 | 4–8 GB | 80 GB |

Software (all free evaluations):

- **Windows Server 2025 evaluation** (180 days, desktop experience; Server Core is not supported for Entra Connect): <https://www.microsoft.com/evalcenter/evaluate-windows-server-2025>
- **Windows 11 Enterprise evaluation** (90 days) for `CL01`: <https://www.microsoft.com/evalcenter>
- **Microsoft Entra Connect Sync**: download the `.msi` from the Entra admin center (Identity › Hybrid management › Microsoft Entra Connect). Use **version 2.6.92.0 or later**. Microsoft requires 2.6.84.0+ with application-based authentication by **7 April 2027**, after which older installs stop syncing.

When the evaluations expire, rebuild with the scripts below instead of reactivating. It takes about an hour.

### 2A. Local Hyper-V (cheapest)

Requirements: Windows 11 **Pro, Enterprise or Education** (Home has no Hyper-V), virtualisation enabled in BIOS, **16 GB RAM minimum, 32 GB recommended**, about 250 GB free SSD.

1. Enable Hyper-V (admin PowerShell, then reboot):
   ```powershell
   Enable-WindowsOptionalFeature -Online -FeatureName Microsoft-Hyper-V -All
   ```
2. Create a NAT switch so the VMs reach the internet (Entra Connect needs it):
   ```powershell
   New-VMSwitch -Name LabNAT -SwitchType Internal
   New-NetIPAddress -IPAddress 10.10.0.1 -PrefixLength 24 -InterfaceAlias "vEthernet (LabNAT)"
   New-NetNat -Name LabNAT -InternalIPInterfaceAddressPrefix 10.10.0.0/24
   ```
3. Create the VMs (repeat for `SYNC01` and `CL01`, adjusting name, memory and ISO):
   ```powershell
   $iso = "C:\ISO\WindowsServer2025.iso"
   New-VM -Name DC01 -Generation 2 -MemoryStartupBytes 4GB -SwitchName LabNAT `
          -NewVHDPath "C:\Hyper-V\DC01.vhdx" -NewVHDSizeBytes 60GB
   Set-VMProcessor DC01 -Count 2
   Add-VMDvdDrive DC01 -Path $iso
   Set-VMFirmware DC01 -FirstBootDevice (Get-VMDvdDrive DC01)
   Start-VM DC01
   ```
   Windows 11 VMs also need a virtual TPM: `Set-VMKeyProtector CL01 -NewLocalKeyProtector; Enable-VMTPM CL01`.
4. Static IPs: `DC01` = 10.10.0.10, `SYNC01` = 10.10.0.11, `CL01` = 10.10.0.20; gateway 10.10.0.1; DNS = 10.10.0.10 on all VMs.

Take a Hyper-V **checkpoint** after each step below so you can roll back a broken test.

### 2B. Azure VMs (no powerful PC needed)

Use the same layout in one resource group and one virtual network, with the VNet's DNS server set to `DC01`'s private IP.

- Size: `B2s` (2 vCPU, 4 GB) for `DC01`, `B2ms` (2 vCPU, 8 GB) for `SYNC01`.
- Rough cost: a Windows `B2ms` running 24/7 is around $60–70 per month including the Windows licence; with **auto-shutdown** and about 40 hours a week of use, the whole lab is roughly $20–30 per month plus a few dollars of disk. Check <https://azure.microsoft.com/pricing/calculator/> for your region.
- Do not expose RDP to the internet; use **Azure Bastion (Developer SKU, free)** or just-in-time access.
- Running WinAdm from your own PC against an Azure DC needs a VPN; it is simpler to run it on `CL01` in Azure.

### 3. Promote the domain controller (on DC01)

```powershell
Rename-Computer DC01 -Restart
# after reboot
Install-WindowsFeature AD-Domain-Services -IncludeManagementTools
Install-ADDSForest -DomainName "lab.winadm.test" -DomainNetbiosName "LAB" -InstallDns
```

If you verified a custom domain, add it as a UPN suffix:
```powershell
Get-ADForest | Set-ADForest -UPNSuffixes @{Add="yourdomain.se"}
```

### 4. Seed test data (on DC01)

Creates an OU structure, groups and 50 test users that look like a small company.

```powershell
$root = (Get-ADDomain).DistinguishedName
$suffix = "lab.winadm.test"       # or your verified domain
$pw = Read-Host "Initial password for test users" -AsSecureString

"Lab","Lab/Users","Lab/Groups","Lab/Disabled","Lab/Service" | ForEach-Object {
    $parts = $_.Split("/"); $name = $parts[-1]
    $path = if ($parts.Count -gt 1) { "OU=$($parts[0]),$root" } else { $root }
    New-ADOrganizationalUnit -Name $name -Path $path -ProtectedFromAccidentalDeletion $false
}

$depts = "Sales","Finance","IT","HR","Support"
foreach ($d in $depts) {
    New-ADGroup -Name "GRP-$d" -GroupScope Global -Path "OU=Groups,OU=Lab,$root"
}

1..50 | ForEach-Object {
    $dept = $depts[$_ % $depts.Count]
    $sam  = "test.user$_"
    New-ADUser -Name "Test User $_" -GivenName "Test" -Surname "User$_" `
        -SamAccountName $sam -UserPrincipalName "$sam@$suffix" `
        -EmailAddress "$sam@$suffix" -Department $dept -Title "Employee" `
        -Path "OU=Users,OU=Lab,$root" -AccountPassword $pw -Enabled $true
    Add-ADGroupMember "GRP-$dept" -Members $sam
}
```

### 5. Install Entra Connect Sync (on SYNC01)

1. Join `SYNC01` to the domain (`Add-Computer -DomainName lab.winadm.test -Restart`).
2. Run the Entra Connect `.msi` and choose **Customize** (not Express) so you can limit the scope:
   - Sign-in method: **Password Hash Synchronization**.
   - Domain/OU filtering: sync only `OU=Lab`.
   - Optional features: enable **Exchange hybrid deployment** only if you add Exchange attributes (see section 6); enable **Password writeback** if you want to test self-service reset (needs Entra ID P1).
3. Sign in with a **Global Administrator** of the test tenant when asked; let the wizard create the application-based authentication.
4. Check that the 50 users appear in the Entra admin center with **On-premises sync enabled = Yes**.

Useful commands on `SYNC01` (WinAdm will call similar ones to trigger a sync):
```powershell
Import-Module ADSync
Start-ADSyncSyncCycle -PolicyType Delta
Get-ADSyncScheduler
```

### 6. Exchange Online with synced users

- Assign a **Business Premium** (or E5) licence to a few synced users; Exchange Online creates their mailboxes automatically.
- In a hybrid org, many mail attributes (`proxyAddresses`, `mail`, `targetAddress`) are mastered on-prem. The AD schema only has the full Exchange attribute set after running Exchange Server setup with `/PrepareSchema` (Exchange Server Subscription Edition). For the MVP you can skip this and test with `mail` and `proxyAddresses`, which exist in the default schema. Add the Exchange schema later when WinAdm starts editing hybrid mail attributes.
- Microsoft is moving towards letting synced users' Exchange attributes be managed in the cloud. Check the current status before designing WinAdm's Exchange features around either model.

---

## 7. Connect WinAdm to the lab

- **AD:** run WinAdm on `CL01` signed in as a lab admin, or on your host with the VMs' DC as DNS server and explicit credentials.
- **Entra / Graph:** register a public client app in the test tenant (Entra admin center › App registrations) with the delegated Graph permissions WinAdm requests, and grant admin consent. The app's own docs describe the exact permission list.
- **Exchange Online:** the signed-in admin needs the Exchange Administrator role (or Global Administrator in the lab).

## 8. Checklist

- [ ] Tenant created (option A, B or C) and calendar reminder set for trial expiry
- [ ] Global Admin account with MFA, plus one break-glass account
- [ ] Hyper-V or Azure lab with `DC01`, `SYNC01` (and `CL01`)
- [ ] Domain promoted, test data seeded, checkpoint taken
- [ ] Entra Connect Sync 2.6.92.0+ installed, `OU=Lab` syncing
- [ ] A few synced users licensed and with mailboxes
- [ ] WinAdm app registration created in the test tenant

## Sources

- Developer Program via Visual Studio: <https://learn.microsoft.com/office/developer-program/join-with-visual-studio>
- Partner Launch benefits: <https://learn.microsoft.com/partner-center/membership/partner-launch-benefits>
- Partner benefit packages: <https://partner.microsoft.com/partnership/partner-benefits-packages>
- Business Premium trial: <https://www.microsoft.com/microsoft-365/business/microsoft-365-business-premium>
- 2026 M365 price changes: <https://www.microsoft.com/licensing/news/2026-m365-packaging-pricing-updates>
- Entra Connect prerequisites: <https://learn.microsoft.com/entra/identity/hybrid/connect/how-to-connect-install-prerequisites>
- Entra Connect version history: <https://learn.microsoft.com/entra/identity/hybrid/connect/reference-connect-version-history>
- Windows Server 2025 evaluation: <https://www.microsoft.com/evalcenter/evaluate-windows-server-2025>
