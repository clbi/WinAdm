using WinAdm.Presentation.ViewModels.Automation;

namespace WinAdm.App;

/// <summary>What the main window needs for scripts and scheduled actions. The schedule parts are null when the app cannot write.</summary>
public sealed record AutomationServices(
    Func<ScriptsWindow> CreateScripts,
    ScheduledActionsViewModel? Schedule,
    ScheduleActionViewModelFactory? ScheduleFactory,
    ScheduleMonitor? Monitor);
