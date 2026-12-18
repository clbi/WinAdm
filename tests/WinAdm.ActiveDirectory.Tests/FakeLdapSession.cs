namespace WinAdm.ActiveDirectory.Tests;

/// <summary>A tiny in-memory directory that behaves like AD for the operations WinAdm uses.</summary>
internal sealed class FakeLdapSession : ILdapSession
{
    private readonly Dictionary<string, Dictionary<string, List<object>>> _objects = new(StringComparer.OrdinalIgnoreCase);
    private int _nextRid = 5000;

    public string Server => "dc01.corp.contoso.com";

    public bool IsEncrypted { get; set; } = true;

    public List<string> Log { get; } = [];

    /// <summary>Makes the next call with this verb on this DN (or any DN when null) fail.</summary>
    public Dictionary<string, Exception> FailOn { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Disposed { get; private set; }

    public string AddObject(string dn, string sid, params (string Name, object Value)[] attributes)
    {
        var values = new Dictionary<string, List<object>>(StringComparer.OrdinalIgnoreCase)
        {
            ["objectSid"] = [LdapText.SidToBytes(sid)],
        };
        foreach (var (name, value) in attributes)
        {
            if (!values.TryGetValue(name, out var list))
            {
                values[name] = list = [];
            }

            list.Add(value);
        }

        _objects[dn] = values;
        return dn;
    }

    public bool Exists(string dn) => _objects.ContainsKey(dn);

    public IReadOnlyList<object> Values(string dn, string attribute) =>
        _objects[dn].TryGetValue(attribute, out var v) ? v : [];

    public string? Value(string dn, string attribute) => Values(dn, attribute).FirstOrDefault()?.ToString();

    public LdapEntry? Get(string dn, params string[] attributes)
    {
        Log.Add($"Get {dn}");
        var resolved = Resolve(dn);
        if (resolved is null)
        {
            return null;
        }

        var all = _objects[resolved];
        var picked = attributes.Length == 0 ? all : all.Where(a => attributes.Contains(a.Key, StringComparer.OrdinalIgnoreCase));
        return new LdapEntry(resolved, picked.ToDictionary(a => a.Key, a => (IReadOnlyList<object>)a.Value.ToList()));
    }

    public void Add(string dn, IReadOnlyList<LdapModification> attributes)
    {
        Log.Add($"Add {dn}");
        Fail("Add", dn);
        if (_objects.ContainsKey(dn))
        {
            throw new LdapOperationException(LdapResultCode.EntryAlreadyExists, "00002071: object exists");
        }

        if (!_objects.ContainsKey(LdapText.Parent(dn)))
        {
            throw new LdapOperationException(LdapResultCode.NoSuchObject, "0000208D: no such object");
        }

        var values = attributes.ToDictionary(a => a.Attribute, a => a.Values.ToList(), StringComparer.OrdinalIgnoreCase);
        values["objectSid"] = [LdapText.SidToBytes($"S-1-5-21-1-2-3-{_nextRid++}")];
        _objects[dn] = values;
    }

    public void Modify(string dn, IReadOnlyList<LdapModification> changes)
    {
        Log.Add($"Modify {dn} {string.Join(";", changes.Select(c => $"{c.Kind}:{c.Attribute}"))}");
        foreach (var c in changes)
        {
            Fail("Modify:" + c.Attribute, dn);
        }

        var values = _objects[dn];
        foreach (var c in changes)
        {
            switch (c.Kind)
            {
                case LdapModificationKind.Replace:
                    values[c.Attribute] = [.. c.Values];
                    break;
                case LdapModificationKind.Add:
                    if (!values.TryGetValue(c.Attribute, out var list))
                    {
                        values[c.Attribute] = list = [];
                    }

                    foreach (var v in c.Values)
                    {
                        if (list.Any(e => Equals(e.ToString(), v.ToString())))
                        {
                            throw new LdapOperationException(LdapResultCode.AttributeOrValueExists, "00000562: value exists");
                        }

                        list.Add(v);
                    }

                    break;
                case LdapModificationKind.Delete:
                    if (!values.TryGetValue(c.Attribute, out var existing) || c.Values.Any(v => !existing.Any(e => Equals(e.ToString(), v.ToString()))))
                    {
                        throw new LdapOperationException(LdapResultCode.NoSuchAttribute, "00002077: no such attribute");
                    }

                    existing.RemoveAll(e => c.Values.Any(v => Equals(e.ToString(), v.ToString())));
                    break;
            }
        }
    }

    public void Move(string dn, string newParentDn)
    {
        Log.Add($"Move {dn} -> {newParentDn}");
        var target = $"{LdapText.FirstRdn(dn)},{newParentDn}";
        _objects[target] = _objects[dn];
        _objects.Remove(dn);
    }

    public void Delete(string dn)
    {
        Log.Add($"Delete {dn}");
        _objects.Remove(dn);
    }

    public void Dispose() => Disposed = true;

    private string? Resolve(string dn)
    {
        if (dn.StartsWith("<SID=", StringComparison.Ordinal))
        {
            var sid = dn[5..^1];
            return _objects.FirstOrDefault(o => o.Value.TryGetValue("objectSid", out var s) && LdapText.SidToString((byte[])s[0]) == sid).Key;
        }

        return _objects.ContainsKey(dn) ? dn : null;
    }

    private void Fail(string verb, string dn)
    {
        if (FailOn.Remove($"{verb} {dn}", out var e) || FailOn.Remove(verb, out e))
        {
            throw e;
        }
    }
}
