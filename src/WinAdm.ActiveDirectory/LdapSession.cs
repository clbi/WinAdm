using System.DirectoryServices.Protocols;

namespace WinAdm.ActiveDirectory;

/// <summary>
/// <see cref="ILdapSession"/> over System.DirectoryServices.Protocols. Binds with Negotiate (Kerberos) as the
/// logged-on Windows user. On port 389 it requires signing and sealing; with LDAPS it uses TLS on 636.
/// </summary>
public sealed class LdapSession : ILdapSession
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly LdapConnection _connection;

    private LdapSession(LdapConnection connection, string server, bool encrypted)
    {
        _connection = connection;
        Server = server;
        IsEncrypted = encrypted;
    }

    public string Server { get; }

    public bool IsEncrypted { get; }

    /// <summary>Connects and binds. <paramref name="server"/> null or empty means the logged-on user's domain.</summary>
    public static LdapSession Connect(string? server, bool useLdaps)
    {
        var target = string.IsNullOrWhiteSpace(server) ? null : server.Trim();
        var shown = target ?? "the current domain";
        var identifier = new LdapDirectoryIdentifier(target, useLdaps ? 636 : 389, fullyQualifiedDnsHostName: false, connectionless: false);
        var connection = new LdapConnection(identifier) { AuthType = AuthType.Negotiate, Timeout = Timeout };
        try
        {
            var options = connection.SessionOptions;
            options.ProtocolVersion = 3;
            options.ReferralChasing = ReferralChasingOptions.None;
            if (useLdaps)
            {
                options.SecureSocketLayer = true;
            }
            else
            {
                options.Signing = true;
                options.Sealing = true;
            }

            connection.Bind();
            return new LdapSession(connection, shown, encrypted: useLdaps || options.Sealing);
        }
        catch (Exception ex) when (ex is LdapException or DirectoryException or PlatformNotSupportedException or DllNotFoundException)
        {
            connection.Dispose();
            throw new LdapUnavailableException(
                $"Cannot connect to Active Directory ({shown}): {ex.Message}. WinAdm must run as a domain user on a computer that can reach a domain controller.", ex);
        }
    }

    public LdapEntry? Get(string dn, params string[] attributes)
    {
        var request = new SearchRequest(dn, "(objectClass=*)", SearchScope.Base, attributes.Length == 0 ? null : attributes);
        SearchResponse response;
        try
        {
            response = (SearchResponse)Send(request);
        }
        catch (LdapOperationException e) when (e.Code == LdapResultCode.NoSuchObject)
        {
            return null;
        }

        if (response.Entries.Count == 0)
        {
            return null;
        }

        var entry = response.Entries[0];
        var values = new Dictionary<string, IReadOnlyList<object>>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in entry.Attributes.AttributeNames)
        {
            var attribute = entry.Attributes[name];
            var isBinary = name.Equals("objectSid", StringComparison.OrdinalIgnoreCase) || name.Equals("objectGUID", StringComparison.OrdinalIgnoreCase);
            values[name] = isBinary
                ? [.. attribute.GetValues(typeof(byte[])).Cast<object>()]
                : [.. attribute.GetValues(typeof(string)).Cast<object>()];
        }

        return new LdapEntry(entry.DistinguishedName, values);
    }

    public void Add(string dn, IReadOnlyList<LdapModification> attributes)
    {
        var request = new AddRequest(dn);
        foreach (var a in attributes)
        {
            request.Attributes.Add(new DirectoryAttribute(a.Attribute, [.. a.Values]));
        }

        Send(request);
    }

    public void Modify(string dn, IReadOnlyList<LdapModification> changes)
    {
        var request = new ModifyRequest(dn);
        foreach (var c in changes)
        {
            var modification = new DirectoryAttributeModification
            {
                Name = c.Attribute,
                Operation = c.Kind switch
                {
                    LdapModificationKind.Add => DirectoryAttributeOperation.Add,
                    LdapModificationKind.Delete => DirectoryAttributeOperation.Delete,
                    _ => DirectoryAttributeOperation.Replace,
                },
            };
            foreach (var value in c.Values)
            {
                switch (value)
                {
                    case byte[] bytes:
                        modification.Add(bytes);
                        break;
                    default:
                        modification.Add(value.ToString()!);
                        break;
                }
            }

            request.Modifications.Add(modification);
        }

        Send(request);
    }

    public void Move(string dn, string newParentDn)
    {
        var rdn = LdapText.FirstRdn(dn);
        Send(new ModifyDNRequest(dn, newParentDn, rdn) { DeleteOldRdn = true });
    }

    public void Delete(string dn) => Send(new DeleteRequest(dn));

    public void Dispose() => _connection.Dispose();

    private DirectoryResponse Send(DirectoryRequest request)
    {
        try
        {
            return _connection.SendRequest(request, Timeout);
        }
        catch (DirectoryOperationException e)
        {
            var code = e.Response?.ResultCode ?? ResultCode.Other;
            var detail = string.IsNullOrWhiteSpace(e.Response?.ErrorMessage) ? e.Message : e.Response!.ErrorMessage.Trim('\0', ' ', '\r', '\n');
            throw new LdapOperationException(Map(code), detail);
        }
        catch (LdapException e)
        {
            throw new LdapUnavailableException($"The connection to Active Directory ({Server}) failed: {e.Message}", e);
        }
    }

    private static LdapResultCode Map(ResultCode code) => code switch
    {
        ResultCode.NoSuchAttribute => LdapResultCode.NoSuchAttribute,
        ResultCode.ConstraintViolation => LdapResultCode.ConstraintViolation,
        ResultCode.AttributeOrValueExists => LdapResultCode.AttributeOrValueExists,
        ResultCode.NoSuchObject => LdapResultCode.NoSuchObject,
        ResultCode.InsufficientAccessRights => LdapResultCode.InsufficientAccessRights,
        ResultCode.UnwillingToPerform => LdapResultCode.UnwillingToPerform,
        ResultCode.EntryAlreadyExists => LdapResultCode.EntryAlreadyExists,
        _ => LdapResultCode.Other,
    };
}
