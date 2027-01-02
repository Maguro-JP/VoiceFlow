using System.Windows;
using VoiceFlow.Insertion;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Puts recognized text on the clipboard together with the marker formats Windows reads to decide whether a
/// clipboard item may enter the clipboard history (Win+V) or be synchronized to the user's other devices.
/// Recognized text must never leave the machine, so nothing is ever written without one of these markers.
/// <para>All members must be called on the UI thread, which is the thread that owns the clipboard in WPF.</para>
/// </summary>
public static class ClipboardText
{
    /// <summary>
    /// The user's own copy of a transcript, whether they pressed a copy button or VoiceFlow copied for them
    /// in place of inserting. The text stays available in the local clipboard history but is never uploaded
    /// to the cloud clipboard.
    /// </summary>
    /// <param name="text">The transcript, copied unchanged.</param>
    /// <param name="error">User-facing explanation when the copy failed; empty on success.</param>
    /// <returns><see langword="true"/> when the text is on the clipboard. Never throws.</returns>
    public static bool TrySetUserCopy(string text, out string error)
    {
        if (string.IsNullOrEmpty(text))
        {
            error = InsertionMessages.NothingToCopy;
            return false;
        }

        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.UnicodeText, text, autoConvert: false);
            data.SetData(ClipboardBackupPolicy.CanUploadToCloudFormat, ZeroValue(), autoConvert: false);

            // copy: true hands the data over to Windows, so it stays available after VoiceFlow exits.
            Clipboard.SetDataObject(data, copy: true);
            error = string.Empty;
            return true;
        }
        catch (Exception)
        {
            // Typically another application is holding the clipboard open.
            error = InsertionMessages.CopyFailed;
            return false;
        }
    }

    /// <summary>
    /// Puts text on the clipboard for the moment of a paste. It is kept out of both the clipboard history and
    /// the cloud clipboard.
    /// </summary>
    /// <param name="text">The text to paste.</param>
    /// <param name="sequenceNumber">
    /// The clipboard sequence number right after the write. While the number stays the same, the clipboard
    /// still holds this text.
    /// </param>
    /// <param name="leftOnClipboard">
    /// Set when the write failed half-way and the clipboard already points at this text, so the earlier
    /// content has to be put back.
    /// </param>
    internal static bool TryPlaceTemporary(string text, out uint sequenceNumber, out bool leftOnClipboard)
    {
        sequenceNumber = 0;
        leftOnClipboard = false;
        DataObject? data = null;
        try
        {
            data = new DataObject();
            data.SetData(DataFormats.UnicodeText, text, autoConvert: false);
            ExcludeFromHistory(data);
            Clipboard.SetDataObject(data, copy: true);
            sequenceNumber = InsertionNativeMethods.GetClipboardSequenceNumber();
            return true;
        }
        catch (Exception)
        {
            leftOnClipboard = data is not null && IsOnClipboard(data);
            return false;
        }
    }

    /// <summary>
    /// Marks clipboard data so that Windows neither records it in the clipboard history nor synchronizes it.
    /// Used for the text of a paste and for the content that is put back afterwards: the user's original copy
    /// is already in the history, and a second entry would only duplicate it.
    /// </summary>
    internal static void ExcludeFromHistory(DataObject data) =>
        data.SetData(ClipboardBackupPolicy.ExcludeFromHistoryFormat, ZeroValue(), autoConvert: false);

    // A 32-bit zero, which is the documented "no" for the upload marker. The exclusion marker accepts any
    // data, but it must not be empty: a zero-length block cannot be placed on the clipboard.
    private static MemoryStream ZeroValue() => new(new byte[sizeof(uint)]);

    private static bool IsOnClipboard(DataObject data)
    {
        try
        {
            return Clipboard.IsCurrent(data);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
