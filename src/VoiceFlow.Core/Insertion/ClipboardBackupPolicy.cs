using System.Text;

namespace VoiceFlow.Insertion;

/// <summary>
/// The rules for setting the user's clipboard content aside while VoiceFlow borrows the clipboard for a
/// paste: which formats are saved, when a value is safe to write back, and whether what was saved is
/// everything the clipboard held.
/// <para>
/// Only the main formats are saved (plain text, HTML, rich text, PNG and bitmap images, file lists). A value
/// is kept only when writing it back reproduces what was read; anything else is left out, and the restore is
/// then reported as partial. Nothing here touches the clipboard itself; the host does the reading and writing.
/// </para>
/// </summary>
public static class ClipboardBackupPolicy
{
    /// <summary>
    /// Upper bound for everything saved from one clipboard. It is enough for text and ordinary screenshots
    /// and limits the memory held while a paste is pending.
    /// </summary>
    public const long MaxTotalBytes = 64L * 1024 * 1024;

    // Format names as Windows and WPF report them.
    public const string UnicodeTextFormat = "UnicodeText";
    public const string HtmlFormat = "HTML Format";
    public const string RichTextFormat = "Rich Text Format";
    public const string PngFormat = "PNG";
    public const string BitmapFormat = "DeviceIndependentBitmap";
    public const string FileDropFormat = "FileDrop";
    public const string DropEffectFormat = "Preferred DropEffect";

    /// <summary>
    /// Marker that keeps a clipboard item out of the clipboard history and away from the cloud clipboard.
    /// </summary>
    public const string ExcludeFromHistoryFormat = "ExcludeClipboardContentFromMonitorProcessing";

    /// <summary>Marker that, with the value 0, keeps a clipboard item out of the clipboard history.</summary>
    public const string CanIncludeInHistoryFormat = "CanIncludeInClipboardHistory";

    /// <summary>Marker that, with the value 0, keeps a clipboard item away from the cloud clipboard.</summary>
    public const string CanUploadToCloudFormat = "CanUploadToCloudClipboard";

    // The host's clipboard reader returns at most this many characters of each path in a file list, so a
    // path of this length has been cut off.
    private const int MaxReadablePathLength = 260;

    // Formats Windows produces by itself from a saved one, so that leaving them out loses nothing:
    // the other text encodings and the text locale from Unicode text, and the other bitmap kinds
    // ("Format17" is the version 5 bitmap, which has no name) from a device-independent bitmap.
    private static readonly Dictionary<string, string[]> s_derivedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        [UnicodeTextFormat] = ["Text", "OEMText", "Locale"],
        [BitmapFormat] = ["Bitmap", "Format17", "Palette"]
    };

    // Formats without content of their own: the history markers above, which the restored data replaces
    // with a marker that is at least as strict, and the bookkeeping entries of the system's clipboard support.
    private static readonly HashSet<string> s_formatsWithoutContent = new(StringComparer.OrdinalIgnoreCase)
    {
        ExcludeFromHistoryFormat,
        CanIncludeInHistoryFormat,
        CanUploadToCloudFormat,
        "DataObject",
        "Ole Private Data"
    };

    /// <summary>
    /// Tells whether restoring <paramref name="savedFormats"/> brings back everything that
    /// <paramref name="formatsOnClipboard"/> held. Format names are compared without regard to case.
    /// </summary>
    public static bool CoversEverything(IEnumerable<string> formatsOnClipboard, IEnumerable<string> savedFormats)
    {
        ArgumentNullException.ThrowIfNull(formatsOnClipboard);
        ArgumentNullException.ThrowIfNull(savedFormats);

        var covered = new HashSet<string>(s_formatsWithoutContent, StringComparer.OrdinalIgnoreCase);
        foreach (var saved in savedFormats)
        {
            covered.Add(saved);
            if (s_derivedFormats.TryGetValue(saved, out var derived))
                covered.UnionWith(derived);
        }

        return formatsOnClipboard.All(covered.Contains);
    }

    /// <summary>
    /// Tells whether the part of the clipboard the user most likely cares about was saved. When it was not,
    /// the clipboard must not be borrowed: losing it would be worse than not inserting.
    /// <para>
    /// Text and file lists always count. A picture counts when there is no text next to it. Spreadsheets add a
    /// picture of the copied cells to the text, while a picture copied in a browser comes with HTML only.
    /// </para>
    /// </summary>
    public static bool SavesMainContent(IEnumerable<string> formatsOnClipboard, IEnumerable<string> savedFormats)
    {
        ArgumentNullException.ThrowIfNull(formatsOnClipboard);
        ArgumentNullException.ThrowIfNull(savedFormats);

        var present = new HashSet<string>(formatsOnClipboard, StringComparer.OrdinalIgnoreCase);
        var saved = new HashSet<string>(savedFormats, StringComparer.OrdinalIgnoreCase);
        if (saved.Count == 0)
            return false;

        var hasText = present.Contains(UnicodeTextFormat);
        if (hasText && !saved.Contains(UnicodeTextFormat))
            return false;
        if (present.Contains(FileDropFormat) && !saved.Contains(FileDropFormat))
            return false;

        var hasPicture = present.Contains(PngFormat) || present.Contains(BitmapFormat);
        var savedPicture = saved.Contains(PngFormat) || saved.Contains(BitmapFormat);
        return hasText || !hasPicture || savedPicture;
    }

    /// <summary>
    /// Prepares HTML clipboard text for saving. The text is stored as UTF-8 and read up to the end of its
    /// memory block, which can be a few bytes longer than the text, so everything from the first zero
    /// character on is dropped.
    /// </summary>
    /// <returns>
    /// The text to save, or <see langword="null"/> when it contains a replacement character. That character
    /// means the bytes were not valid UTF-8; writing such text back would change its length in bytes and
    /// break the byte offsets in the HTML header.
    /// </returns>
    public static string? PrepareHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);

        var terminator = html.IndexOf('\0');
        var text = terminator < 0 ? html : html[..terminator];
        return text.Contains('\uFFFD') ? null : text;
    }

    /// <summary>
    /// Rich text is read and written with different encodings, so only plain ASCII, which is what the format
    /// is meant to consist of, comes back unchanged.
    /// </summary>
    public static bool IsRestorableRichText(string richText)
    {
        ArgumentNullException.ThrowIfNull(richText);
        return Ascii.IsValid(richText);
    }

    /// <summary>
    /// Tells whether a file list was read completely. A path that was cut off at the read limit, or an entry
    /// that could not be read at all, would restore a list that points at the wrong files.
    /// </summary>
    public static bool IsCompleteFileList(IReadOnlyList<string?> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files.Count > 0
            && files.All(path => !string.IsNullOrEmpty(path) && path.Length < MaxReadablePathLength);
    }
}
