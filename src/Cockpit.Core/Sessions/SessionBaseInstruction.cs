namespace Cockpit.Core.Sessions;

// AC-1705: what every agent session is told whoever started it, so a turn-end rule or the inbox no longer depends on a
// briefing remembering it. One text in the host, not one per provider: the launcher folds it in before AC-544's
// statusline line, after the profile's and project's own words, and every driver reads it off the same option.
public static class SessionBaseInstruction
{
    public const string Text =
        "End each turn with one of three closings: done with the result, blocked with the reason, or a question " +
        "to the operator or assistant. If the user specifies an output format, follow it and report the closing " +
        "separately through Cockpit. Never end a turn on an announced next step; carry it out in the same turn. " +
        "For work assigned by another agent, use cockpit-agents notify. Read messages and start_run results with " +
        "cockpit-agents read_inbox. Never wait in a sleep or poll loop; end your turn and be woken. " +
        "Look up a failing Cockpit tool's schema before retrying an " +
        "unfamiliar error. The operator decides on merging your pull request unless the task explicitly authorizes you.";
}
