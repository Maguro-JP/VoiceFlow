using VoiceFlow.Insertion;

namespace VoiceFlow.Core.Tests;

public class InsertionPolicyTests
{
    private const int TargetProcess = 4242;
    private const int OtherProcess = 5151;
    private const int OwnProcess = 1111;
    private const nint TopLevelWindow = 0x10010;
    private const nint EditWindow = 0x20020;
    private const nint OtherWindow = 0x30030;

    // WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL
    private const long PlainEditStyle = 0x50010080;
    private const long EditStylePassword = 0x0020;
    private const long EditStyleReadOnly = 0x0800;

    private const int ButtonControlTypeId = 50000;
    private const int TextControlTypeId = 50020;
    private const int CustomControlTypeId = 50025;
    private const int PaneControlTypeId = 50033;

    /// <summary>A focused standard edit control: the focused element is the keyboard focus window itself.</summary>
    private static TargetFacts NativeEdit(string windowClass = "Edit") => new(
        FocusedElementFound: true,
        HasKeyboardFocus: true,
        IsEnabled: true,
        IsPassword: false,
        ControlTypeId: InsertionPolicy.EditControlTypeId,
        ElementProcessId: TargetProcess,
        ElementWindow: EditWindow,
        RuntimeId: [42, 0x20020],
        HasValuePattern: true,
        ValueIsReadOnly: false,
        ForegroundWindow: TopLevelWindow,
        FocusWindow: EditWindow,
        FocusRootWindow: TopLevelWindow,
        FocusWindowProcessId: TargetProcess,
        FocusWindowClass: windowClass,
        FocusWindowRealClass: windowClass,
        FocusWindowStyle: PlainEditStyle,
        FocusWindowPasswordChar: 0,
        TargetIsElevated: false,
        OwnProcessId: OwnProcess,
        OwnProcessIsElevated: false);

    /// <summary>
    /// A text field inside a browser page: it has no window of its own, and the keyboard focus window is the
    /// browser's top-level window.
    /// </summary>
    private static TargetFacts BrowserEdit() => NativeEdit() with
    {
        ElementWindow = 0,
        RuntimeId = [42, 0x10010, 4, 77],
        FocusWindow = TopLevelWindow,
        FocusWindowClass = "Chrome_WidgetWin_1",
        FocusWindowRealClass = "Chrome_WidgetWin_1",
        FocusWindowStyle = null,
        FocusWindowPasswordChar = null
    };

    private static void AssertBlocked(TargetFacts facts, InsertionBlockReason expected, string description)
    {
        var (method, reason) = InsertionPolicy.Decide(facts);
        Assert.True(
            method == InsertionMethod.None && reason == expected,
            $"{description}: expected None/{expected}, got {method}/{reason}");
    }

    [Fact]
    public void Standard_edit_control_is_inserted_into_without_the_clipboard()
    {
        Assert.Equal((InsertionMethod.ReplaceSelection, InsertionBlockReason.None), InsertionPolicy.Decide(NativeEdit()));
    }

    [Fact]
    public void Browser_text_field_with_a_writable_value_is_pasted_into()
    {
        Assert.Equal((InsertionMethod.CtrlV, InsertionBlockReason.None), InsertionPolicy.Decide(BrowserEdit()));
    }

    public static TheoryData<string, Func<TargetFacts, TargetFacts>, InsertionBlockReason> CommonGates => new()
    {
        { "password field", f => f with { IsPassword = true }, InsertionBlockReason.Protected },
        { "unreadable password flag", f => f with { IsPassword = null }, InsertionBlockReason.IdentityUncertain },
        { "disabled", f => f with { IsEnabled = false }, InsertionBlockReason.Disabled },
        { "unreadable enabled state", f => f with { IsEnabled = null }, InsertionBlockReason.IdentityUncertain },
        { "element without keyboard focus", f => f with { HasKeyboardFocus = false }, InsertionBlockReason.IdentityUncertain },
        { "unreadable keyboard focus", f => f with { HasKeyboardFocus = null }, InsertionBlockReason.IdentityUncertain },
        { "elevated target", f => f with { TargetIsElevated = true }, InsertionBlockReason.Elevated },
        { "unreadable token", f => f with { TargetIsElevated = null }, InsertionBlockReason.Elevated },
        {
            "own window",
            f => f with { ElementProcessId = OwnProcess, FocusWindowProcessId = OwnProcess },
            InsertionBlockReason.OwnWindow
        },
        { "focus window owned by VoiceFlow", f => f with { FocusWindowProcessId = OwnProcess }, InsertionBlockReason.OwnWindow },
        { "foreground mismatch", f => f with { ForegroundWindow = OtherWindow }, InsertionBlockReason.IdentityUncertain },
        { "no foreground window", f => f with { ForegroundWindow = 0 }, InsertionBlockReason.IdentityUncertain },
        { "unreadable foreground window", f => f with { ForegroundWindow = null }, InsertionBlockReason.IdentityUncertain },
        { "process mismatch", f => f with { FocusWindowProcessId = OtherProcess }, InsertionBlockReason.IdentityUncertain },
        { "unreadable focus window owner", f => f with { FocusWindowProcessId = null }, InsertionBlockReason.IdentityUncertain },
        { "unreadable element process", f => f with { ElementProcessId = null }, InsertionBlockReason.IdentityUncertain },
        { "no focus window", f => f with { FocusWindow = 0 }, InsertionBlockReason.IdentityUncertain },
        { "unreadable focus window", f => f with { FocusWindow = null }, InsertionBlockReason.IdentityUncertain },
        { "focus window without a top-level window", f => f with { FocusRootWindow = 0 }, InsertionBlockReason.IdentityUncertain },
        { "unreadable top-level window", f => f with { FocusRootWindow = null }, InsertionBlockReason.IdentityUncertain },
        {
            "neither a foreground window nor a top-level window",
            f => f with { ForegroundWindow = 0, FocusRootWindow = 0 },
            InsertionBlockReason.IdentityUncertain
        },
        { "no focused element", f => f with { FocusedElementFound = false }, InsertionBlockReason.NoFocusedElement },
        { "focused element could not be queried", f => f with { FocusedElementFound = null }, InsertionBlockReason.IdentityUncertain },
        { "missing runtime id", f => f with { RuntimeId = null }, InsertionBlockReason.IdentityUncertain },
        { "empty runtime id", f => f with { RuntimeId = [] }, InsertionBlockReason.IdentityUncertain },
        { "unreadable element window", f => f with { ElementWindow = null }, InsertionBlockReason.IdentityUncertain },
        { "element in another window", f => f with { ElementWindow = OtherWindow }, InsertionBlockReason.IdentityUncertain }
    };

    [Theory]
    [MemberData(nameof(CommonGates))]
    public void Every_common_gate_blocks_both_methods(
        string gate, Func<TargetFacts, TargetFacts> change, InsertionBlockReason expected)
    {
        AssertBlocked(change(NativeEdit()), expected, $"{gate} (standard edit control)");
        AssertBlocked(change(BrowserEdit()), expected, $"{gate} (browser text field)");
    }

    [Fact]
    public void A_password_field_is_reported_as_protected_whatever_else_is_wrong()
    {
        var facts = BrowserEdit() with
        {
            IsPassword = true,
            TargetIsElevated = null,
            ForegroundWindow = OtherWindow,
            HasKeyboardFocus = null,
            ControlTypeId = null,
            RuntimeId = null
        };

        AssertBlocked(facts, InsertionBlockReason.Protected, "password field with other unreadable facts");
    }

    [Fact]
    public void Elevated_VoiceFlow_may_insert_into_an_elevated_target_but_not_into_an_unreadable_one()
    {
        var elevated = NativeEdit() with { TargetIsElevated = true, OwnProcessIsElevated = true };
        Assert.Equal(InsertionMethod.ReplaceSelection, InsertionPolicy.Decide(elevated).Method);

        var elevatedBrowser = BrowserEdit() with { TargetIsElevated = true, OwnProcessIsElevated = true };
        Assert.Equal(InsertionMethod.CtrlV, InsertionPolicy.Decide(elevatedBrowser).Method);

        var unreadable = NativeEdit() with { TargetIsElevated = null, OwnProcessIsElevated = true };
        AssertBlocked(unreadable, InsertionBlockReason.Elevated, "unreadable token while VoiceFlow is elevated");
    }

    [Fact]
    public void Unreadable_token_with_nothing_in_front_is_not_blamed_on_administrator_rights()
    {
        var facts = BrowserEdit() with { TargetIsElevated = null, ForegroundWindow = 0 };

        AssertBlocked(facts, InsertionBlockReason.IdentityUncertain, "unreadable token without a foreground window");
    }

    [Fact]
    public void Unreadable_token_never_allows_insertion_whatever_the_windows_look_like()
    {
        nint?[] windows = [null, 0, TopLevelWindow, OtherWindow];

        foreach (var target in new[] { NativeEdit(), BrowserEdit() })
        foreach (var foreground in windows)
        foreach (var root in windows)
        foreach (var ownIsElevated in new[] { false, true })
        {
            var facts = target with
            {
                TargetIsElevated = null,
                ForegroundWindow = foreground,
                FocusRootWindow = root,
                OwnProcessIsElevated = ownIsElevated
            };

            Assert.Equal(InsertionMethod.None, InsertionPolicy.Decide(facts).Method);
        }
    }

    [Fact]
    public void The_list_of_standard_edit_classes_is_exactly_the_agreed_one()
    {
        Assert.Equal(
            ["Edit", "RichEdit20W", "RICHEDIT50W", "RICHEDIT50WPT", "RichEditD2DPT"],
            InsertionPolicy.ReplaceSelectionClasses);
    }

    [Theory]
    [InlineData("Edit")]
    [InlineData("RichEdit20W")]
    [InlineData("RICHEDIT50W")]
    [InlineData("RICHEDIT50WPT")]
    [InlineData("RichEditD2DPT")]
    [InlineData("EDIT")]
    [InlineData("richeditd2dpt")]
    public void Each_standard_edit_class_uses_replace_selection(string windowClass)
    {
        Assert.True(InsertionPolicy.IsReplaceSelectionClass(windowClass));
        Assert.Equal(
            (InsertionMethod.ReplaceSelection, InsertionBlockReason.None),
            InsertionPolicy.Decide(NativeEdit(windowClass)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Edit2")]
    [InlineData("RichEdit")]
    [InlineData("Chrome_WidgetWin_1")]
    [InlineData("Scintilla")]
    public void Other_window_classes_are_not_standard_edit_controls(string? windowClass)
    {
        Assert.False(InsertionPolicy.IsReplaceSelectionClass(windowClass));
    }

    [Fact]
    public void Superclassed_edit_control_is_recognized_by_its_real_class()
    {
        var windowsFormsTextBox = NativeEdit() with
        {
            FocusWindowClass = "WindowsForms10.EDIT.app.0.141b42a_r6_ad1",
            FocusWindowRealClass = "Edit"
        };

        Assert.Equal(
            (InsertionMethod.ReplaceSelection, InsertionBlockReason.None),
            InsertionPolicy.Decide(windowsFormsTextBox));
    }

    [Fact]
    public void Rich_edit_control_does_not_need_an_edit_control_type_or_a_value_pattern()
    {
        var notepad = NativeEdit("RichEditD2DPT") with
        {
            ControlTypeId = InsertionPolicy.DocumentControlTypeId,
            HasValuePattern = false,
            ValueIsReadOnly = null
        };

        Assert.Equal((InsertionMethod.ReplaceSelection, InsertionBlockReason.None), InsertionPolicy.Decide(notepad));
    }

    public static TheoryData<string, Func<TargetFacts, TargetFacts>, InsertionBlockReason> NativeEditStates => new()
    {
        { "read-only style", f => f with { FocusWindowStyle = PlainEditStyle | EditStyleReadOnly }, InsertionBlockReason.ReadOnly },
        { "password style", f => f with { FocusWindowStyle = PlainEditStyle | EditStylePassword }, InsertionBlockReason.Protected },
        { "password character", f => f with { FocusWindowPasswordChar = '*' }, InsertionBlockReason.Protected },
        {
            "password style with an unreadable password character",
            f => f with { FocusWindowStyle = PlainEditStyle | EditStylePassword, FocusWindowPasswordChar = null },
            InsertionBlockReason.Protected
        },
        {
            "password character with an unreadable style",
            f => f with { FocusWindowStyle = null, FocusWindowPasswordChar = 0x25CF },
            InsertionBlockReason.Protected
        },
        {
            "read-only password box",
            f => f with { FocusWindowStyle = PlainEditStyle | EditStylePassword | EditStyleReadOnly },
            InsertionBlockReason.Protected
        },
        { "unreadable style", f => f with { FocusWindowStyle = null }, InsertionBlockReason.IdentityUncertain },
        { "unreadable password character", f => f with { FocusWindowPasswordChar = null }, InsertionBlockReason.IdentityUncertain }
    };

    [Theory]
    [MemberData(nameof(NativeEditStates))]
    public void Standard_edit_control_in_an_unsafe_state_is_refused_and_never_pasted_into(
        string state, Func<TargetFacts, TargetFacts> change, InsertionBlockReason expected)
    {
        // The baseline also looks like a writable text field to the Ctrl+V rule, so a refusal here proves
        // that the edit control's own state wins.
        AssertBlocked(change(NativeEdit()), expected, state);

        // The same holds when the focused element is only a part of the edit control's window.
        AssertBlocked(change(NativeEdit() with { ElementWindow = 0 }), expected, $"{state} (element without own window)");
    }

    [Fact]
    public void Element_inside_a_writable_edit_window_is_pasted_into()
    {
        var facts = NativeEdit() with { ElementWindow = 0 };

        Assert.Equal((InsertionMethod.CtrlV, InsertionBlockReason.None), InsertionPolicy.Decide(facts));
    }

    public static TheoryData<string, Func<TargetFacts, TargetFacts>, InsertionBlockReason> UnsupportedControls => new()
    {
        { "read-only text field", f => f with { ValueIsReadOnly = true }, InsertionBlockReason.ReadOnly },
        {
            "text field without a value pattern",
            f => f with { HasValuePattern = false, ValueIsReadOnly = null },
            InsertionBlockReason.Unsupported
        },
        {
            "text field with an unreadable value pattern",
            f => f with { HasValuePattern = null, ValueIsReadOnly = null },
            InsertionBlockReason.IdentityUncertain
        },
        { "text field with an unreadable read-only flag", f => f with { ValueIsReadOnly = null }, InsertionBlockReason.IdentityUncertain },
        {
            "text field that reports a writable value but no value pattern",
            f => f with { HasValuePattern = false },
            InsertionBlockReason.Unsupported
        },
        {
            "text field that reports a writable value but an unreadable value pattern",
            f => f with { HasValuePattern = null },
            InsertionBlockReason.IdentityUncertain
        },
        {
            "document with a writable value",
            f => f with { ControlTypeId = InsertionPolicy.DocumentControlTypeId },
            InsertionBlockReason.Unsupported
        },
        {
            "document without a value pattern",
            f => f with { ControlTypeId = InsertionPolicy.DocumentControlTypeId, HasValuePattern = false, ValueIsReadOnly = null },
            InsertionBlockReason.Unsupported
        },
        {
            "web page shown as a read-only document",
            f => f with { ControlTypeId = InsertionPolicy.DocumentControlTypeId, ValueIsReadOnly = true },
            InsertionBlockReason.NotEditable
        },
        { "combo box", f => f with { ControlTypeId = InsertionPolicy.ComboBoxControlTypeId }, InsertionBlockReason.Unsupported },
        { "custom control", f => f with { ControlTypeId = CustomControlTypeId }, InsertionBlockReason.NotEditable },
        {
            "terminal text area",
            f => f with { ControlTypeId = TextControlTypeId, HasValuePattern = false, ValueIsReadOnly = null },
            InsertionBlockReason.NotEditable
        },
        { "button", f => f with { ControlTypeId = ButtonControlTypeId, HasValuePattern = false }, InsertionBlockReason.NotEditable },
        { "pane", f => f with { ControlTypeId = PaneControlTypeId }, InsertionBlockReason.NotEditable },
        { "unknown control type", f => f with { ControlTypeId = 59999 }, InsertionBlockReason.NotEditable },
        { "unreadable control type", f => f with { ControlTypeId = null }, InsertionBlockReason.IdentityUncertain }
    };

    [Theory]
    [MemberData(nameof(UnsupportedControls))]
    public void Anything_but_a_writable_text_field_is_not_pasted_into(
        string control, Func<TargetFacts, TargetFacts> change, InsertionBlockReason expected)
    {
        AssertBlocked(change(BrowserEdit()), expected, control);
    }

    [Fact]
    public void A_control_that_is_plainly_not_a_text_input_is_reported_as_such_even_when_identity_is_doubtful()
    {
        var button = BrowserEdit() with
        {
            ControlTypeId = ButtonControlTypeId,
            HasValuePattern = false,
            ValueIsReadOnly = null,
            HasKeyboardFocus = null,
            RuntimeId = null,
            ForegroundWindow = OtherWindow
        };

        AssertBlocked(button, InsertionBlockReason.NotEditable, "button with doubtful identity");
    }

    [Fact]
    public void A_web_page_with_no_field_focused_is_not_a_text_input()
    {
        // The page itself is a read-only document hosted in a child window of the browser.
        var page = BrowserEdit() with
        {
            ControlTypeId = InsertionPolicy.DocumentControlTypeId,
            ValueIsReadOnly = true,
            ElementWindow = OtherWindow
        };

        AssertBlocked(page, InsertionBlockReason.NotEditable, "web page document");
    }

    [Fact]
    public void Standard_edit_window_is_recognized_by_its_class_whatever_control_type_it_reports()
    {
        var pane = NativeEdit() with { ControlTypeId = PaneControlTypeId, HasValuePattern = false, ValueIsReadOnly = null };
        Assert.Equal((InsertionMethod.ReplaceSelection, InsertionBlockReason.None), InsertionPolicy.Decide(pane));

        var unknown = NativeEdit() with { ControlTypeId = null, HasValuePattern = null, ValueIsReadOnly = null };
        Assert.Equal((InsertionMethod.ReplaceSelection, InsertionBlockReason.None), InsertionPolicy.Decide(unknown));
    }

    [Fact]
    public void Unknown_window_class_with_its_own_window_follows_the_paste_rule()
    {
        var customEditor = NativeEdit("Scintilla") with
        {
            ControlTypeId = InsertionPolicy.DocumentControlTypeId,
            HasValuePattern = false,
            ValueIsReadOnly = null
        };
        AssertBlocked(customEditor, InsertionBlockReason.Unsupported, "custom editor window exposed as a document");

        var customTextBox = NativeEdit("TEdit");
        Assert.Equal((InsertionMethod.CtrlV, InsertionBlockReason.None), InsertionPolicy.Decide(customTextBox));
    }

    [Theory]
    [InlineData(PlainEditStyle, 0, InsertionBlockReason.None)]
    [InlineData(PlainEditStyle | EditStyleReadOnly, 0, InsertionBlockReason.ReadOnly)]
    [InlineData(PlainEditStyle | EditStylePassword, 0, InsertionBlockReason.Protected)]
    [InlineData(PlainEditStyle, 0x2A, InsertionBlockReason.Protected)]
    [InlineData(PlainEditStyle | EditStylePassword, null, InsertionBlockReason.Protected)]
    [InlineData(null, 0x2A, InsertionBlockReason.Protected)]
    [InlineData(null, 0, InsertionBlockReason.IdentityUncertain)]
    [InlineData(PlainEditStyle, null, InsertionBlockReason.IdentityUncertain)]
    [InlineData(null, null, InsertionBlockReason.IdentityUncertain)]
    public void Native_edit_state_check(long? style, int? passwordChar, InsertionBlockReason expected)
    {
        Assert.Equal(expected, InsertionPolicy.CheckNativeEdit(style, passwordChar));
    }

    [Fact]
    public void The_same_control_observed_twice_is_the_same_target()
    {
        Assert.True(InsertionPolicy.IsSameTarget(NativeEdit(), NativeEdit()));
        Assert.True(InsertionPolicy.IsSameTarget(BrowserEdit(), BrowserEdit()));

        // State may change without the control becoming a different one; that is judged by Decide.
        Assert.True(InsertionPolicy.IsSameTarget(BrowserEdit(), BrowserEdit() with { IsPassword = true, IsEnabled = false }));
    }

    public static TheoryData<string, Func<TargetFacts, TargetFacts>> IdentityChanges => new()
    {
        { "another process", f => f with { ElementProcessId = OtherProcess } },
        { "unreadable process", f => f with { ElementProcessId = null } },
        { "another focus window", f => f with { FocusWindow = OtherWindow } },
        { "unreadable focus window", f => f with { FocusWindow = null } },
        { "another top-level window", f => f with { FocusRootWindow = OtherWindow } },
        { "unreadable top-level window", f => f with { FocusRootWindow = null } },
        { "another element window", f => f with { ElementWindow = OtherWindow } },
        { "unreadable element window", f => f with { ElementWindow = null } },
        { "another control type", f => f with { ControlTypeId = InsertionPolicy.DocumentControlTypeId } },
        { "unreadable control type", f => f with { ControlTypeId = null } },
        { "another window class", f => f with { FocusWindowClass = "Static" } },
        { "unreadable window class", f => f with { FocusWindowClass = null } },
        { "another runtime id", f => f with { RuntimeId = [42, 0x10010, 4, 78] } },
        { "longer runtime id", f => f with { RuntimeId = [.. f.RuntimeId!, 1] } },
        { "missing runtime id", f => f with { RuntimeId = null } }
    };

    [Theory]
    [MemberData(nameof(IdentityChanges))]
    public void A_change_of_identity_is_a_different_target(string change, Func<TargetFacts, TargetFacts> apply)
    {
        foreach (var captured in new[] { NativeEdit(), BrowserEdit() })
        {
            Assert.False(InsertionPolicy.IsSameTarget(captured, apply(captured)), change);
        }
    }

    [Fact]
    public void A_capture_that_could_not_be_identified_never_matches_again()
    {
        foreach (var incomplete in new[]
        {
            BrowserEdit() with { RuntimeId = null },
            BrowserEdit() with { RuntimeId = [] },
            BrowserEdit() with { ElementProcessId = null },
            BrowserEdit() with { FocusWindow = 0 },
            BrowserEdit() with { FocusRootWindow = 0 },
            BrowserEdit() with { ElementWindow = null }
        })
        {
            Assert.False(InsertionPolicy.IsSameTarget(incomplete, incomplete));
        }
    }

    [Theory]
    [InlineData("こんにちは。今日は晴れです。", "こんにちは。今日は晴れです。")]
    [InlineData("一行目\n二行目", "一行目 二行目")]
    [InlineData("first\r\nsecond", "first second")]
    [InlineData("first\r\n\r\n\tsecond", "first second")]
    [InlineData("tab\tseparated", "tab separated")]
    [InlineData("a \n b", "a  b")]
    [InlineData("全角\u3000\n空白", "全角\u3000空白")]
    [InlineData("\n先頭と末尾\r\n", "先頭と末尾")]
    [InlineData("nul\0inside", "nul inside")]
    [InlineData("escape\u001b[2Jsequence", "escape [2Jsequence")]
    [InlineData("line\u2028separator", "line separator")]
    [InlineData("paragraph\u2029separator", "paragraph separator")]
    [InlineData("next\u0085line", "next line")]
    [InlineData("  padded  ", "  padded  ")]
    [InlineData("\r\n", "")]
    [InlineData("", "")]
    public void Paste_text_keeps_words_apart_but_never_contains_a_line_break(string text, string expected)
    {
        Assert.Equal(expected, InsertionPolicy.SanitizeForPaste(text));
    }

    [Fact]
    public void Paste_text_never_contains_a_control_character()
    {
        var controls = Enumerable.Range(0, 0xA0).Select(code => (char)code).Where(char.IsControl)
            .Concat(['\u2028', '\u2029']);

        foreach (var control in controls)
        {
            var sanitized = InsertionPolicy.SanitizeForPaste($"前{control}後{control}");
            Assert.Equal("前 後", sanitized);
        }
    }

    [Fact]
    public void A_standard_edit_control_called_read_only_by_its_application_is_refused() =>
        AssertBlocked(NativeEdit() with { ValueIsReadOnly = true }, InsertionBlockReason.ReadOnly, "read-only value");

    [Theory]
    [InlineData(0, 0, 10, 10, true)]
    [InlineData(1, 0, 10, 10, false)]
    [InlineData(10, 10, 10, 10, true)]
    [InlineData(5, 2, 10, 8, false)]
    [InlineData(null, 0, 10, 99, true)]
    [InlineData(0, null, 10, 99, true)]
    [InlineData(0, 0, null, 99, true)]
    [InlineData(0, 0, 0, 99, true)]
    public void Text_must_fit_into_the_edit_control(int? length, int? selected, int? limit, int inserted, bool fits) =>
        Assert.Equal(fits, InsertionPolicy.FitsIntoEdit(new EditTextState(length, selected, limit), inserted));

    [Theory]
    [InlineData(5, 0, 15, 10, true, true)]
    [InlineData(5, 0, 14, 10, true, false)]
    [InlineData(5, 0, 5, 10, false, false)]
    [InlineData(5, 0, 17, 10, true, true)]
    [InlineData(5, 3, 12, 10, true, true)]
    [InlineData(5, 3, 11, 10, true, false)]
    [InlineData(5, 3, 11, 10, false, true)]
    [InlineData(5, 0, null, 10, true, true)]
    [InlineData(null, 0, 3, 10, true, true)]
    public void A_shortfall_in_length_means_an_incomplete_insertion(
        int? before, int? selected, int? after, int inserted, bool isClassicEdit, bool complete) =>
        Assert.Equal(
            complete,
            InsertionPolicy.WasInsertedCompletely(new EditTextState(before, selected, null), after, inserted, isClassicEdit));
}
