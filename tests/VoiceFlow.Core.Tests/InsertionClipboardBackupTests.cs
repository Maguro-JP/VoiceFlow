using VoiceFlow.Insertion;

namespace VoiceFlow.Core.Tests;

public class InsertionClipboardBackupTests
{
    [Theory]
    // Plain text: the other text encodings and the locale are produced by Windows from Unicode text.
    [InlineData("UnicodeText,Text,OEMText,Locale", "UnicodeText", true)]
    [InlineData("unicodetext,TEXT,oemtext,LOCALE", "UnicodeText", true)]
    // A screenshot: the other bitmap kinds are produced from the device-independent bitmap.
    [InlineData("DeviceIndependentBitmap,Bitmap,Format17,Palette", "DeviceIndependentBitmap", true)]
    [InlineData("PNG,DeviceIndependentBitmap,Bitmap,Format17", "PNG,DeviceIndependentBitmap", true)]
    // Files copied in the file manager keep their list and the cut-or-copy flag.
    [InlineData("FileDrop,Preferred DropEffect", "FileDrop,Preferred DropEffect", true)]
    // History markers and bookkeeping entries hold no content of their own.
    [InlineData(
        "UnicodeText,ExcludeClipboardContentFromMonitorProcessing,CanIncludeInClipboardHistory,CanUploadToCloudClipboard,DataObject,Ole Private Data",
        "UnicodeText",
        true)]
    // Anything that was on the clipboard and is neither saved nor derivable makes the restore partial.
    [InlineData("UnicodeText,Text,HTML Format", "UnicodeText", false)]
    [InlineData("UnicodeText,Rich Text Format,HTML Format", "UnicodeText,HTML Format", false)]
    [InlineData("PNG,Bitmap", "PNG", false)]
    [InlineData("HTML Format,Text", "HTML Format", false)]
    [InlineData("FileDrop,Preferred DropEffect", "FileDrop", false)]
    [InlineData("FileDrop,FileNameW,Shell IDList Array", "FileDrop", false)]
    [InlineData("UnicodeText,Biff12", "UnicodeText", false)]
    [InlineData("UnicodeText", "", false)]
    [InlineData("", "", true)]
    public void A_restore_is_complete_only_when_every_format_is_saved_or_derivable(
        string onClipboard, string saved, bool expected)
    {
        Assert.Equal(expected, ClipboardBackupPolicy.CoversEverything(Split(onClipboard), Split(saved)));
    }

    [Theory]
    [InlineData("Version:0.9\r\n<html>東京</html>", "Version:0.9\r\n<html>東京</html>")]
    [InlineData("<html>a</html>\0", "<html>a</html>")]
    [InlineData("<html>a</html>\0\0\u00e3\ufffd", "<html>a</html>")]
    [InlineData("", "")]
    [InlineData("\0", "")]
    public void Html_is_saved_up_to_its_terminator(string html, string expected)
    {
        Assert.Equal(expected, ClipboardBackupPolicy.PrepareHtml(html));
    }

    [Theory]
    [InlineData("<html>\ufffd</html>")]
    [InlineData("\ufffd<html></html>\0")]
    public void Html_that_was_not_valid_utf8_is_not_saved(string html)
    {
        Assert.Null(ClipboardBackupPolicy.PrepareHtml(html));
    }

    [Theory]
    [InlineData(@"{\rtf1\ansi\deff0 {\fonttbl{\f0 Arial;}}\f0 plain\par}", true)]
    [InlineData(@"{\rtf1 \'93\'fa\'96\'7b}", true)]
    [InlineData("", true)]
    [InlineData("{\\rtf1 日本}", false)]
    [InlineData("{\\rtf1 caf\u00e9}", false)]
    [InlineData("{\\rtf1 \ufffd}", false)]
    public void Rich_text_is_saved_only_when_it_is_plain_ascii(string richText, bool expected)
    {
        Assert.Equal(expected, ClipboardBackupPolicy.IsRestorableRichText(richText));
    }

    [Fact]
    public void File_list_is_saved_only_when_every_path_was_read_completely()
    {
        var longestReadablePath = @"C:\" + new string('a', 256);
        var cutOffPath = @"C:\" + new string('a', 257);
        Assert.Equal(259, longestReadablePath.Length);
        Assert.Equal(260, cutOffPath.Length);

        Assert.True(ClipboardBackupPolicy.IsCompleteFileList([@"C:\a.txt"]));
        Assert.True(ClipboardBackupPolicy.IsCompleteFileList([@"C:\a.txt", @"\\server\share\報告書.docx", longestReadablePath]));

        Assert.False(ClipboardBackupPolicy.IsCompleteFileList([]));
        Assert.False(ClipboardBackupPolicy.IsCompleteFileList([@"C:\a.txt", cutOffPath]));
        Assert.False(ClipboardBackupPolicy.IsCompleteFileList([@"C:\a.txt", null]));
        Assert.False(ClipboardBackupPolicy.IsCompleteFileList([@"C:\a.txt", ""]));
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(2, true, true)]
    [InlineData(3, false, true)]
    [InlineData(4, false, false)]
    public void Only_the_keys_that_a_partial_shortcut_left_pressed_are_released(
        int acceptedEvents, bool releaseV, bool releaseControl)
    {
        Assert.Equal((releaseV, releaseControl), InsertionPolicy.KeysLeftPressedAfterPartialCtrlV(acceptedEvents));
    }

    [Fact]
    public void A_complete_shortcut_is_four_events()
    {
        Assert.Equal(4, InsertionPolicy.CtrlVEventCount);
    }

    private static string[] Split(string formats) =>
        formats.Split(',', StringSplitOptions.RemoveEmptyEntries);

    [Theory]
    [InlineData("UnicodeText,HTML Format", "UnicodeText", true)]
    [InlineData("UnicodeText,HTML Format", "HTML Format", false)]
    [InlineData("UnicodeText,DeviceIndependentBitmap", "UnicodeText", true)]
    [InlineData("HTML Format,DeviceIndependentBitmap", "HTML Format", false)]
    [InlineData("HTML Format,DeviceIndependentBitmap,PNG", "HTML Format,PNG", true)]
    [InlineData("FileDrop,UnicodeText", "UnicodeText", false)]
    [InlineData("HTML Format", "HTML Format", true)]
    [InlineData("Biff12", "", false)]
    public void The_clipboard_is_borrowed_only_when_its_main_content_was_saved(string present, string saved, bool expected) =>
        Assert.Equal(expected, ClipboardBackupPolicy.SavesMainContent(Split(present), Split(saved)));
}
