using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace WinAdm.ActiveDirectory;

/// <summary>Distinguished-name and SID helpers (RFC 4514, MS-DTYP 2.4.2).</summary>
public static class LdapText
{
    /// <summary>Escapes a value for use in an RDN such as <c>CN=value</c>.</summary>
    public static string EscapeRdnValue(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            var leading = i == 0 && (c == ' ' || c == '#');
            var trailing = i == value.Length - 1 && c == ' ';
            if (c is ',' or '+' or '"' or '\\' or '<' or '>' or ';' or '=' || leading || trailing)
            {
                sb.Append('\\').Append(c);
            }
            else if (c < 0x20)
            {
                sb.Append('\\').Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>The first RDN of a DN, such as <c>CN=Anna Andersson</c>, with escapes kept.</summary>
    public static string FirstRdn(string dn)
    {
        var comma = FirstUnescapedComma(dn);
        return comma < 0 ? dn : dn[..comma];
    }

    /// <summary>Everything after the first RDN: the container or OU the object is in.</summary>
    public static string Parent(string dn)
    {
        var comma = FirstUnescapedComma(dn);
        return comma < 0 ? string.Empty : dn[(comma + 1)..].TrimStart();
    }

    /// <summary>The DN syntax AD accepts as a search base to find an object by SID.</summary>
    public static string SidDn(string sid) => $"<SID={sid}>";

    /// <summary>Converts a binary <c>objectSid</c> to its S-1-5-... form.</summary>
    public static string SidToString(byte[] sid)
    {
        if (sid.Length < 8 || sid.Length != 8 + (sid[1] * 4))
        {
            throw new ArgumentException("Not a valid binary SID.", nameof(sid));
        }

        long authority = 0;
        for (var i = 2; i < 8; i++)
        {
            authority = (authority << 8) | sid[i];
        }

        var sb = new StringBuilder("S-").Append(sid[0]).Append('-').Append(authority);
        for (var i = 0; i < sid[1]; i++)
        {
            sb.Append('-').Append(BinaryPrimitives.ReadUInt32LittleEndian(sid.AsSpan(8 + (i * 4))));
        }

        return sb.ToString();
    }

    /// <summary>Converts S-1-5-... to the binary form, for tests and fakes.</summary>
    public static byte[] SidToBytes(string sid)
    {
        var parts = sid.Split('-');
        if (parts.Length < 3 || parts[0] != "S")
        {
            throw new ArgumentException("Not a valid SID.", nameof(sid));
        }

        var subs = parts.Skip(3).Select(p => uint.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        var bytes = new byte[8 + (subs.Length * 4)];
        bytes[0] = byte.Parse(parts[1], CultureInfo.InvariantCulture);
        bytes[1] = (byte)subs.Length;
        var authority = long.Parse(parts[2], CultureInfo.InvariantCulture);
        for (var i = 7; i >= 2; i--)
        {
            bytes[i] = (byte)(authority & 0xFF);
            authority >>= 8;
        }

        for (var i = 0; i < subs.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8 + (i * 4)), subs[i]);
        }

        return bytes;
    }

    private static int FirstUnescapedComma(string dn)
    {
        for (var i = 0; i < dn.Length; i++)
        {
            if (dn[i] == '\\')
            {
                i++;
            }
            else if (dn[i] == ',')
            {
                return i;
            }
        }

        return -1;
    }
}
