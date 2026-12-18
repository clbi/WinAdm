namespace WinAdm.ActiveDirectory;

/// <summary>One LDAP entry. Attribute names are case-insensitive; values are strings or byte arrays.</summary>
public sealed class LdapEntry(string distinguishedName, IReadOnlyDictionary<string, IReadOnlyList<object>> attributes)
{
    public string DistinguishedName { get; } = distinguishedName;

    public IReadOnlyDictionary<string, IReadOnlyList<object>> Attributes { get; } =
        new Dictionary<string, IReadOnlyList<object>>(attributes, StringComparer.OrdinalIgnoreCase);

    public string? GetString(string attribute) =>
        Attributes.TryGetValue(attribute, out var values) && values.Count > 0
            ? values[0] as string ?? (values[0] is byte[] b ? System.Text.Encoding.UTF8.GetString(b) : values[0].ToString())
            : null;

    public byte[]? GetBytes(string attribute) =>
        Attributes.TryGetValue(attribute, out var values) && values.Count > 0 ? values[0] as byte[] : null;

    public IReadOnlyList<string> GetStrings(string attribute) =>
        Attributes.TryGetValue(attribute, out var values) ? [.. values.OfType<string>()] : [];
}

public enum LdapModificationKind
{
    Add,
    Delete,
    Replace,
}

/// <summary>One attribute change. An empty <see cref="Values"/> with Replace or Delete clears the attribute.</summary>
public sealed record LdapModification(LdapModificationKind Kind, string Attribute, IReadOnlyList<object> Values)
{
    public static LdapModification Replace(string attribute, params object[] values) => new(LdapModificationKind.Replace, attribute, values);

    public static LdapModification Add(string attribute, params object[] values) => new(LdapModificationKind.Add, attribute, values);

    public static LdapModification Delete(string attribute, params object[] values) => new(LdapModificationKind.Delete, attribute, values);
}

/// <summary>The LDAP result codes WinAdm reacts to (RFC 4511). Anything else is <see cref="Other"/>.</summary>
public enum LdapResultCode
{
    Other = -1,
    NoSuchAttribute = 16,
    ConstraintViolation = 19,
    AttributeOrValueExists = 20,
    NoSuchObject = 32,
    InsufficientAccessRights = 50,
    UnwillingToPerform = 53,
    EntryAlreadyExists = 68,
}

/// <summary>The directory answered with an error.</summary>
public sealed class LdapOperationException(LdapResultCode code, string message) : Exception(message)
{
    public LdapResultCode Code { get; } = code;
}

/// <summary>No domain controller could be reached or the bind failed.</summary>
public sealed class LdapUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// A bound LDAP connection, kept small so <see cref="ActiveDirectoryWriter"/> can be tested without a domain controller.
/// Calls are synchronous, like System.DirectoryServices.Protocols.
/// </summary>
public interface ILdapSession : IDisposable
{
    /// <summary>The server or domain the session is bound to, for messages.</summary>
    string Server { get; }

    /// <summary>True when traffic is signed and sealed (Kerberos) or sent over TLS. AD refuses password writes otherwise.</summary>
    bool IsEncrypted { get; }

    /// <summary>Reads one object with a base-scope search. <paramref name="dn"/> may be <c>&lt;SID=S-1-5-...&gt;</c>. Null when it does not exist.</summary>
    LdapEntry? Get(string dn, params string[] attributes);

    void Add(string dn, IReadOnlyList<LdapModification> attributes);

    void Modify(string dn, IReadOnlyList<LdapModification> changes);

    /// <summary>Moves the object under <paramref name="newParentDn"/>, keeping its RDN.</summary>
    void Move(string dn, string newParentDn);

    void Delete(string dn);
}
