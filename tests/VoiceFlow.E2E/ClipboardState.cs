namespace VoiceFlow.E2E;

/// <summary>What the driver put on the clipboard before a dictation, to compare with what is there afterwards.</summary>
internal sealed record ClipboardState(string? Sentinel, byte[]? Picture, uint Sequence)
{
    /// <summary>How every text placed by <see cref="WithSentinel"/> begins.</summary>
    public const string SentinelPrefix = "voiceflow-e2e-clipboard-";

    /// <summary>Places a text that occurs nowhere else. Call on the thread that owns <paramref name="owner"/>.</summary>
    public static ClipboardState WithSentinel(IntPtr owner)
    {
        var sentinel = $"{SentinelPrefix}{Guid.NewGuid():N}";
        ClipboardProbe.SetText(owner, sentinel);
        if (ClipboardProbe.ReadText() != sentinel)
            throw new ScenarioFailure("The clipboard did not keep the text the driver placed on it.");
        return new ClipboardState(sentinel, null, ClipboardProbe.SequenceNumber);
    }

    /// <summary>Places a small picture and no text. Call on the thread that owns <paramref name="owner"/>.</summary>
    public static ClipboardState WithPicture(IntPtr owner)
    {
        var picture = ClipboardProbe.SetSmallBitmap(owner);
        if (ClipboardProbe.AvailableImageFormats().Count == 0)
            throw new ScenarioFailure("The clipboard did not keep the picture the driver placed on it.");
        return new ClipboardState(null, picture, ClipboardProbe.SequenceNumber);
    }

    /// <summary>
    /// The same content with the sequence number of this moment. Taken right before the dictation starts,
    /// so that only changes made during the dictation count.
    /// </summary>
    public ClipboardState AtThisMoment() => this with { Sequence = ClipboardProbe.SequenceNumber };
}
