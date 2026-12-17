using WinAdm.Core.Model;

namespace WinAdm.Presentation;

public static class Formatting
{
    public static string Source(DirectorySource source) => source switch
    {
        DirectorySource.Hybrid => "Hybrid",
        DirectorySource.ActiveDirectory => "AD",
        DirectorySource.EntraId => "Entra",
        _ => "—",
    };

    public static string Ago(DateTimeOffset? when, TimeProvider clock)
    {
        if (when is null)
        {
            return "Never";
        }

        var span = clock.GetUtcNow() - when.Value;
        return span switch
        {
            { TotalMinutes: < 1 } => "Just now",
            { TotalHours: < 1 } => $"{(int)span.TotalMinutes} min ago",
            { TotalDays: < 1 } => $"{(int)span.TotalHours} h ago",
            { TotalDays: < 60 } => $"{(int)span.TotalDays} days ago",
            _ => when.Value.ToString("yyyy-MM-dd"),
        };
    }
}
