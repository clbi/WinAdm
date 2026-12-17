namespace WinAdm.Graph;

public static class GraphScopes
{
    /// <summary>
    /// Everything the admin consented to on the app registration. Using .default keeps the code independent
    /// of the scope list in docs/permissions.md.
    /// </summary>
    public const string Default = "https://graph.microsoft.com/.default";

    public const string Host = "graph.microsoft.com";
}
