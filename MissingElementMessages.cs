using ExileCore2;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace AutoExpedition;

/// <summary>
/// How many times ExileCore2 has reported an interface element path that does not resolve, read from its own message
/// list, so Spent can name the stage that caused each report.
///
/// ExileCore2 finds every named interface element - a panel, the map, the cursor - by a fixed path of child indices.
/// When a step of a path is missing it does not throw: it adds "Element with index: N not found. Indices: [..]" (or
/// "... 0 address. Indices: ..") to the HUD's on-screen messages and counts repeats. Safe.Read never sees that, so a
/// client patch that moves an element shows up only as a white line with a climbing counter. Spent.Timer reads Total
/// at the start and end of every stage; a stage whose reading went up caused the message, or contains the stage that
/// did.
///
/// The list is DebugWindow.Messages, a private static dictionary keyed by message text whose values carry the repeat
/// count. It is read by reflection, so an ExileCore2 that renames it leaves Readable false and every count nought
/// rather than failing. Messages are matched on " Indices: ", which both of ExileCore2's path messages contain.
///
/// A message is tracked from the frame after it first appears, because Refresh runs once a frame: the first occurrence
/// of each message is not attributed to a stage, and every repeat after it is. A message logged by another thread
/// while a stage is open is attributed to that stage.
/// </summary>
internal static class MissingElementMessages
{
    private static readonly ConcurrentDictionary<string, DebugMsgDescription> Messages =
        Safe.Read(() => typeof(DebugWindow).GetField("Messages", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null)
            as ConcurrentDictionary<string, DebugMsgDescription>, null);

    /// <summary>The keys of the path messages present at the last Refresh.</summary>
    private static string[] _tracked = [];

    /// <summary>Whether ExileCore2's message list was found. False means every count here reads nought.</summary>
    public static bool Readable => Messages != null;

    /// <summary>
    /// The summed repeat count of the tracked messages, read by key so a message whose entry ExileCore2 replaces is
    /// still counted. Allocates nothing.
    /// </summary>
    public static long Total()
    {
        if (Messages == null)
            return 0L;

        var tracked = _tracked;
        var total = 0L;

        for (var i = 0; i < tracked.Length; i++)
            if (Messages.TryGetValue(tracked[i], out var message) && message != null)
                total += message.Count;

        return total;
    }

    /// <summary>
    /// Tracks the path messages present now and drops any that have gone. Once a frame, from Spent.Frame, which runs
    /// outside every stage, so no stage's reading changes underneath it.
    /// </summary>
    public static void Refresh()
    {
        if (Messages == null)
            return;

        List<string> found = null;

        foreach (var key in Messages.Keys)
        {
            if (key == null || !key.Contains(" Indices: ", StringComparison.Ordinal))
                continue;

            (found ??= []).Add(key);
        }

        _tracked = found?.ToArray() ?? [];
    }

    /// <summary>Each tracked message with its repeat count, for the dump.</summary>
    public static string Said()
    {
        if (Messages == null)
            return "  ExileCore2's message list (DebugWindow.Messages) could not be read, so these are not counted";

        var tracked = _tracked;

        if (tracked.Length == 0)
            return "  none present";

        var said = new StringBuilder();

        foreach (var key in tracked)
            said.AppendLine($"    x{(Messages.TryGetValue(key, out var message) && message != null ? message.Count : 0),-8} {key}");

        return said.ToString().TrimEnd();
    }
}
