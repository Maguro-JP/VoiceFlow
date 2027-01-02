namespace VoiceFlow.Insertion;

/// <summary>How recognized text is delivered to the control the user was typing in.</summary>
public enum InsertionMethod
{
    /// <summary>Do not insert. The text is offered for copying instead.</summary>
    None,

    /// <summary>
    /// Send the text straight to a standard edit control window. The clipboard is not used, the text lands
    /// at the caret (replacing a selection) and the user can undo it in one step.
    /// </summary>
    ReplaceSelection,

    /// <summary>Put the text on the clipboard and send one Ctrl+V to the focused control.</summary>
    CtrlV
}

/// <summary>Why a focused control is not inserted into.</summary>
public enum InsertionBlockReason
{
    /// <summary>Nothing blocks insertion.</summary>
    None,

    /// <summary>No control has the keyboard focus.</summary>
    NoFocusedElement,

    /// <summary>The focused control is not a text input.</summary>
    NotEditable,

    /// <summary>The focused control is a password field.</summary>
    Protected,

    /// <summary>The focused control does not accept changes.</summary>
    ReadOnly,

    /// <summary>The focused control is disabled.</summary>
    Disabled,

    /// <summary>The target runs with administrator rights that VoiceFlow does not have, or its rights could not be read.</summary>
    Elevated,

    /// <summary>The focus is inside VoiceFlow itself.</summary>
    OwnWindow,

    /// <summary>Something that identifies the control, or proves that it is safe, could not be read or did not agree.</summary>
    IdentityUncertain,

    /// <summary>The control takes text, but not in a way VoiceFlow can use safely yet.</summary>
    Unsupported
}
