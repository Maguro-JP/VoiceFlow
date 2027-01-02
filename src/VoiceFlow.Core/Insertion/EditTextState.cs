namespace VoiceFlow.Insertion;

/// <summary>
/// How much text an edit control holds, never which text. A <see langword="null"/> value could not be read.
/// </summary>
/// <param name="Length">Number of characters in the control.</param>
/// <param name="SelectedLength">Number of selected characters, which an insertion replaces.</param>
/// <param name="Limit">Number of characters the control accepts.</param>
public readonly record struct EditTextState(int? Length, int? SelectedLength, int? Limit);
