namespace Cockpit.Core.Sessions;

// AC-1705: what every agent session is told whoever started it, so a turn-end rule or the inbox no longer depends on a
// briefing remembering it. One text in the host, not one per provider: the launcher folds it in before AC-544's
// statusline line, after the profile's and project's own words, and every driver reads it off the same option.
public static class SessionBaseInstruction
{
    public const string Text =
        "Finish the work you can do this turn. Report the result, blocker, or question. If the user specifies an " +
        "output format, follow it and report status separately through Cockpit. For work assigned by another " +
        "agent, use cockpit-agents notify. Read messages and start_run results with cockpit-agents read_inbox. " +
        "End the turn to be woken when they arrive. Look up a failing Cockpit tool's schema before retrying an " +
        "unfamiliar error. The operator decides on merging your pull request unless the task explicitly authorizes you.";
}
