using System.Windows;
using VoiceFlow.Insertion;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// A copy of what the user had on the clipboard, taken before VoiceFlow borrows the clipboard for a paste
/// and put back afterwards.
/// <para>
/// The object WPF returns for the clipboard is a live view, not a copy: once the clipboard is overwritten it
/// can no longer produce the old content. The main formats are therefore read into values of their own first.
/// Everything else is left out on purpose; reading arbitrary application formats can be slow and can have
/// side effects in the application that owns them. <see cref="ClipboardBackupPolicy"/> holds the rules for
/// what is saved; this class only reads and writes.
/// </para>
/// <para>All members must be called on the UI thread, which is the thread that owns the clipboard in WPF.</para>
/// </summary>
internal sealed class ClipboardSnapshot
{
    private readonly IReadOnlyList<KeyValuePair<string, object>> _items;
    private readonly bool _wasEmpty;
    private readonly bool _isPartial;

    private ClipboardSnapshot(IReadOnlyList<KeyValuePair<string, object>> items, bool wasEmpty, bool isPartial)
    {
        _items = items;
        _wasEmpty = wasEmpty;
        _isPartial = isPartial;
    }

    /// <summary>
    /// Copies the current clipboard content.
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the clipboard holds something and its main content could not be saved. The caller
    /// must then leave the clipboard alone, because overwriting it would destroy the user's data.
    /// </returns>
    public static ClipboardSnapshot? TryCapture()
    {
        try
        {
            var source = Clipboard.GetDataObject();
            var formats = source?.GetFormats(autoConvert: false) ?? [];
            if (source is null || formats.Length == 0)
            {
                // The list is also empty when it could not be read. The system's own count tells an empty
                // clipboard from an unreadable one.
                return InsertionNativeMethods.CountClipboardFormats() == 0
                    ? new ClipboardSnapshot([], wasEmpty: true, isPartial: false)
                    : null;
            }

            var items = new List<KeyValuePair<string, object>>();
            var remainingBytes = ClipboardBackupPolicy.MaxTotalBytes;

            if (Read(source, formats, ClipboardBackupPolicy.UnicodeTextFormat) is string text
                && Reserve(ref remainingBytes, ByteCount(text)))
            {
                Keep(ClipboardBackupPolicy.UnicodeTextFormat, text);
            }

            if (Read(source, formats, ClipboardBackupPolicy.HtmlFormat) is string rawHtml
                && ClipboardBackupPolicy.PrepareHtml(rawHtml) is { } html
                && Reserve(ref remainingBytes, ByteCount(html)))
            {
                Keep(ClipboardBackupPolicy.HtmlFormat, html);
            }

            if (Read(source, formats, ClipboardBackupPolicy.RichTextFormat) is string richText
                && ClipboardBackupPolicy.IsRestorableRichText(richText)
                && Reserve(ref remainingBytes, ByteCount(richText)))
            {
                Keep(ClipboardBackupPolicy.RichTextFormat, richText);
            }

            if (Read(source, formats, ClipboardBackupPolicy.PngFormat) is MemoryStream png
                && png.Length > 0
                && Reserve(ref remainingBytes, png.Length))
            {
                Keep(ClipboardBackupPolicy.PngFormat, png);
            }

            if (Read(source, formats, ClipboardBackupPolicy.BitmapFormat) is MemoryStream bitmap
                && bitmap.Length > 0
                && Reserve(ref remainingBytes, bitmap.Length))
            {
                Keep(ClipboardBackupPolicy.BitmapFormat, bitmap);
            }

            if (Read(source, formats, ClipboardBackupPolicy.FileDropFormat) is string[] files
                && ClipboardBackupPolicy.IsCompleteFileList(files)
                && Reserve(ref remainingBytes, files.Sum(ByteCount)))
            {
                Keep(ClipboardBackupPolicy.FileDropFormat, files);

                // Tells the receiving application whether the files were cut or copied.
                if (Read(source, formats, ClipboardBackupPolicy.DropEffectFormat) is MemoryStream dropEffect
                    && dropEffect.Length >= sizeof(uint))
                {
                    Keep(ClipboardBackupPolicy.DropEffectFormat, dropEffect);
                }
            }

            if (!ClipboardBackupPolicy.SavesMainContent(formats, items.Select(item => item.Key)))
                return null;

            var isPartial = !ClipboardBackupPolicy.CoversEverything(formats, items.Select(item => item.Key));
            return new ClipboardSnapshot(items, wasEmpty: false, isPartial);

            void Keep(string format, object data) => items.Add(new KeyValuePair<string, object>(format, data));
        }
        catch (Exception)
        {
            // The clipboard could not be opened or read. Treat it as holding data that cannot be saved.
            return null;
        }
    }

    /// <summary>
    /// Puts the saved content back, or empties the clipboard when it was empty before. The caller decides
    /// whether restoring is still appropriate; this method only writes. Never throws.
    /// </summary>
    public ClipboardRestoreOutcome Restore()
    {
        try
        {
            if (_wasEmpty)
            {
                Clipboard.Clear();
                return ClipboardRestoreOutcome.NothingToRestore;
            }

            var data = new DataObject();
            foreach (var (format, value) in _items)
                data.SetData(format, value, autoConvert: false);

            // The user's own copy is already in the clipboard history; this one must not be added again.
            ClipboardText.ExcludeFromHistory(data);
            Clipboard.SetDataObject(data, copy: true);
            return _isPartial ? ClipboardRestoreOutcome.RestoredPartially : ClipboardRestoreOutcome.Restored;
        }
        catch (Exception)
        {
            return ClipboardRestoreOutcome.Failed;
        }
    }

    // A format that is listed but cannot be read is not saved; whether that matters is decided at the end. Each value comes back as a copy of
    // its own (a string, a string array or a memory stream), independent of the clipboard.
    private static object? Read(IDataObject source, string[] formats, string format)
    {
        if (!formats.Contains(format, StringComparer.OrdinalIgnoreCase))
            return null;

        try
        {
            return source.GetData(format, autoConvert: false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool Reserve(ref long remainingBytes, long size)
    {
        if (size > remainingBytes)
            return false;

        remainingBytes -= size;
        return true;
    }

    private static long ByteCount(string value) => (long)value.Length * sizeof(char);
}
