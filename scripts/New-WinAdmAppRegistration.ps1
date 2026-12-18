<#
.SYNOPSIS
    Creates (or updates) the WinAdm app registration in your own Entra tenant.

.DESCRIPTION
    WinAdm has no vendor-owned app registration. Each organization runs this
    script once to create a single-tenant public client registration with the
    delegated permissions WinAdm needs, grants tenant-wide admin consent for
    them, and turns on "Assignment required" so only assigned users or groups
    can sign in.

    Running the script again with the same display name updates the existing
    registration (redirect URIs, permissions, consent) instead of creating a
    duplicate. Use this after upgrading WinAdm to a version that needs new
    permissions.

    See docs/permissions.md for what each permission is used for.

    Requires PowerShell 7 and the Microsoft Graph PowerShell SDK modules
    Microsoft.Graph.Authentication, Microsoft.Graph.Applications and
    Microsoft.Graph.Identity.SignIns:

        Install-Module Microsoft.Graph.Applications, Microsoft.Graph.Identity.SignIns -Scope CurrentUser

    The signed-in admin needs Cloud Application Administrator, Application
    Administrator, Privileged Role Administrator or Global Administrator.

.PARAMETER TenantId
    Tenant ID or a verified domain of the tenant to configure.

.PARAMETER DisplayName
    Display name of the app registration. Default: WinAdm.

.PARAMETER AssignGroupId
    Object ID of a security group whose members may use WinAdm (for example
    WinAdm-Operators). Optional; you can assign users and groups later under
    Enterprise applications > WinAdm > Users and groups.

.PARAMETER SkipExchange
    Do not add the Exchange Online permission. Use for tenants without
    Exchange Online. The script also skips it automatically if the Exchange
    Online service principal does not exist in the tenant.

.EXAMPLE
    ./New-WinAdmAppRegistration.ps1 -TenantId contoso.onmicrosoft.com -AssignGroupId 2f1c...e9
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $TenantId,

    [string] $DisplayName = 'WinAdm',

    [string] $AssignGroupId,

    [switch] $SkipExchange
)

#Requires -Version 7.0
#Requires -Modules Microsoft.Graph.Authentication, Microsoft.Graph.Applications, Microsoft.Graph.Identity.SignIns

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Keep in sync with "Final MVP scope list" in docs/permissions.md.
$GraphScopes = @(
    'openid', 'profile', 'offline_access', 'User.Read',
    'User.Read.All', 'Group.Read.All', 'Device.Read.All', 'Organization.Read.All',
    'AuditLog.Read.All', 'UserAuthenticationMethod.Read.All',
    'User-PasswordProfile.ReadWrite.All', 'User.EnableDisableAccount.All',
    'User.RevokeSessions.All', 'GroupMember.ReadWrite.All',
    'User.ReadWrite.All', 'LicenseAssignment.ReadWrite.All',
    # Phase 2: Intune and devices
    'DeviceManagementManagedDevices.Read.All', 'DeviceManagementManagedDevices.PrivilegedOperations.All',
    'BitlockerKey.Read.All', 'DeviceLocalCredential.Read.All',
    # Phase 2: security overview (privileged roles, risky sign-ins).
    'RoleManagement.Read.Directory', 'IdentityRiskEvent.Read.All'
)
$ExchangeScopes = @('Exchange.Manage')

$GraphAppId    = '00000003-0000-0000-c000-000000000000' # Microsoft Graph
$ExchangeAppId = '00000002-0000-0ff1-ce00-000000000000' # Office 365 Exchange Online

function Get-ResourceAccess {
    param(
        [Parameter(Mandatory)] $ServicePrincipal,
        [Parameter(Mandatory)] [string[]] $Scopes
    )
    foreach ($scope in $Scopes) {
        $permission = $ServicePrincipal.Oauth2PermissionScopes | Where-Object Value -eq $scope
        if (-not $permission) {
            throw "Delegated permission '$scope' was not found on '$($ServicePrincipal.DisplayName)'."
        }
        @{ Id = $permission.Id; Type = 'Scope' }
    }
}

function Set-AdminConsent {
    param(
        [Parameter(Mandatory)] [string] $ClientObjectId,
        [Parameter(Mandatory)] $ResourceServicePrincipal,
        [Parameter(Mandatory)] [string[]] $Scopes
    )
    $scopeString = $Scopes -join ' '
    $existing = Get-MgOauth2PermissionGrant -Filter "clientId eq '$ClientObjectId' and resourceId eq '$($ResourceServicePrincipal.Id)' and consentType eq 'AllPrincipals'"
    if ($existing) {
        if ($PSCmdlet.ShouldProcess($ResourceServicePrincipal.DisplayName, 'Update admin consent')) {
            Update-MgOauth2PermissionGrant -OAuth2PermissionGrantId $existing.Id -Scope $scopeString
        }
    }
    elseif ($PSCmdlet.ShouldProcess($ResourceServicePrincipal.DisplayName, 'Grant admin consent')) {
        New-MgOauth2PermissionGrant -BodyParameter @{
            ClientId    = $ClientObjectId
            ConsentType = 'AllPrincipals'
            ResourceId  = $ResourceServicePrincipal.Id
            Scope       = $scopeString
        } | Out-Null
    }
}

Connect-MgGraph -TenantId $TenantId -NoWelcome -Scopes @(
    'Application.ReadWrite.All',
    'DelegatedPermissionGrant.ReadWrite.All',
    'AppRoleAssignment.ReadWrite.All'
)
$context = Get-MgContext
Write-Host "Connected to tenant $($context.TenantId) as $($context.Account)."

# Resolve permission IDs from the tenant's own service principals.
$graphSp = Get-MgServicePrincipal -Filter "appId eq '$GraphAppId'"
$requiredResourceAccess = @(
    @{ ResourceAppId = $GraphAppId; ResourceAccess = @(Get-ResourceAccess $graphSp $GraphScopes) }
)

$exchangeSp = $null
if (-not $SkipExchange) {
    $exchangeSp = Get-MgServicePrincipal -Filter "appId eq '$ExchangeAppId'"
    if ($exchangeSp) {
        $requiredResourceAccess += @{
            ResourceAppId  = $ExchangeAppId
            ResourceAccess = @(Get-ResourceAccess $exchangeSp $ExchangeScopes)
        }
    }
    else {
        Write-Warning 'Exchange Online is not present in this tenant. Skipping the Exchange permission; mailbox features will be unavailable.'
    }
}

# Create or update the application.
$app = @(Get-MgApplication -Filter "displayName eq '$($DisplayName.Replace("'", "''"))'")
if ($app.Count -gt 1) {
    throw "More than one app registration is named '$DisplayName'. Remove the extras or pass -DisplayName."
}
$app = $app | Select-Object -First 1

$appBody = @{
    DisplayName            = $DisplayName
    SignInAudience         = 'AzureADMyOrg'
    IsFallbackPublicClient = $true
    RequiredResourceAccess = $requiredResourceAccess
}

if ($app) {
    Write-Host "Updating existing app registration '$DisplayName' ($($app.AppId))."
    if ($PSCmdlet.ShouldProcess($DisplayName, 'Update app registration')) {
        Update-MgApplication -ApplicationId $app.Id -BodyParameter $appBody
    }
}
elseif ($PSCmdlet.ShouldProcess($DisplayName, 'Create app registration')) {
    $app = New-MgApplication -BodyParameter $appBody
    Write-Host "Created app registration '$DisplayName' ($($app.AppId))."
}

if (-not $app) {
    Write-Host 'WhatIf: stopping before redirect URIs, consent and assignment.'
    return
}

# The WAM redirect URI contains the client ID, so it is set after creation.
$redirectUris = @(
    "ms-appx-web://microsoft.aad.brokerplugin/$($app.AppId)",
    'http://localhost'
)
if ($PSCmdlet.ShouldProcess($DisplayName, 'Set public client redirect URIs')) {
    Update-MgApplication -ApplicationId $app.Id -PublicClient @{ RedirectUris = $redirectUris }
}

# Create or update the service principal (enterprise application).
$sp = Get-MgServicePrincipal -Filter "appId eq '$($app.AppId)'"
if (-not $sp -and $PSCmdlet.ShouldProcess($DisplayName, 'Create enterprise application')) {
    $sp = New-MgServicePrincipal -AppId $app.AppId -Tags @('WindowsAzureActiveDirectoryIntegratedApp')
}
if (-not $sp) {
    Write-Host 'WhatIf: stopping before assignment and consent.'
    return
}
if ($PSCmdlet.ShouldProcess($DisplayName, 'Require user assignment')) {
    Update-MgServicePrincipal -ServicePrincipalId $sp.Id -AppRoleAssignmentRequired:$true
}

# Tenant-wide admin consent for the delegated permissions.
Set-AdminConsent -ClientObjectId $sp.Id -ResourceServicePrincipal $graphSp -Scopes $GraphScopes
if ($exchangeSp) {
    Set-AdminConsent -ClientObjectId $sp.Id -ResourceServicePrincipal $exchangeSp -Scopes $ExchangeScopes
}

# Optionally assign a group (default access, no app roles).
if ($AssignGroupId) {
    $assigned = Get-MgServicePrincipalAppRoleAssignedTo -ServicePrincipalId $sp.Id -All |
        Where-Object PrincipalId -eq $AssignGroupId
    if (-not $assigned -and $PSCmdlet.ShouldProcess($AssignGroupId, 'Assign group to WinAdm')) {
        New-MgServicePrincipalAppRoleAssignedTo -ServicePrincipalId $sp.Id -BodyParameter @{
            PrincipalId = $AssignGroupId
            ResourceId  = $sp.Id
            AppRoleId   = [Guid]::Empty
        } | Out-Null
        Write-Host "Assigned group $AssignGroupId."
    }
}
else {
    Write-Warning 'No group assigned. Assign users or groups under Enterprise applications > WinAdm > Users and groups, otherwise nobody can sign in.'
}

Write-Host ''
Write-Host 'WinAdm is ready. Enter these values in WinAdm on first start:' -ForegroundColor Green
[pscustomobject]@{
    TenantId = $context.TenantId
    ClientId = $app.AppId
}
