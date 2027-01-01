using System.Windows.Automation;

namespace VoiceFlow.E2E;

/// <summary>
/// UI Automation queries against other processes. Each one runs on a worker thread with a time limit,
/// because an application that is busy can hold such a call for a long time.
/// </summary>
internal static class Uia
{
    /// <summary>Process and control type of the element that has the keyboard focus.</summary>
    public sealed record FocusInfo(int ProcessId, string ControlType)
    {
        public bool IsTextEditor => ControlType is "ControlType.Edit" or "ControlType.Document";
    }

    /// <summary>The focused element, or null when it cannot be read at the moment.</summary>
    public static FocusInfo? TryGetFocus()
    {
        try
        {
            return Run("reading the focused element", () =>
            {
                var element = AutomationElement.FocusedElement;
                if (element is null)
                    return null;

                var current = element.Current;
                return new FocusInfo(current.ProcessId, current.ControlType.ProgrammaticName);
            });
        }
        catch (ScenarioFailure)
        {
            return null;
        }
    }

    /// <summary>
    /// The text of the text area the user is typing in: the focused element when it belongs to the window's
    /// process, otherwise the first editable text element of the window. Null when there is none.
    /// </summary>
    public static string? ReadEditorText(IntPtr window, int processId) =>
        Run("reading the text of the application's text area", () =>
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is not null && focused.Current.ProcessId == processId && ReadText(focused) is { } focusedText)
                return focusedText;

            var editor = AutomationElement.FromHandle(window).FindFirst(
                TreeScope.Descendants,
                new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)));
            return editor is null ? null : ReadText(editor);
        });

    /// <summary>Presses the button with the given AutomationId inside the window.</summary>
    public static void InvokeButton(IntPtr window, string automationId) =>
        Run<object?>($"pressing the button '{automationId}'", () =>
        {
            var button = AutomationElement.FromHandle(window).FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, automationId))
                ?? throw new InvalidOperationException($"No element has the AutomationId '{automationId}'.");
            ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            return null;
        });

    private static string? ReadText(AutomationElement element)
    {
        if (element.TryGetCurrentPattern(TextPattern.Pattern, out var text))
            return ((TextPattern)text).DocumentRange.GetText(-1);
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
            return ((ValuePattern)value).Current.Value;
        return null;
    }

    private static T Run<T>(string what, Func<T> query)
    {
        var task = Task.Run(query);
        try
        {
            if (!task.Wait(Timeouts.UiAutomation))
                throw new ScenarioFailure(
                    $"UI Automation did not answer within {Timeouts.UiAutomation.TotalSeconds:0} s while {what}.");
            return task.Result;
        }
        catch (AggregateException ex)
        {
            var cause = ex.InnerException ?? ex;
            throw new ScenarioFailure($"UI Automation failed while {what}: {cause.GetType().Name}: {cause.Message}");
        }
    }
}
