using System.ComponentModel;
using System.Runtime.InteropServices;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E;

/// <summary>
/// Puts known content on the clipboard and reads back what is there afterwards. It talks to the Win32
/// clipboard directly, so what it writes and sees is exactly what other programs write and see.
/// </summary>
internal static class ClipboardProbe
{
    private static readonly (uint Format, string Name)[] ImageFormats =
    [
        (CF_DIB, "DIB"),
        (CF_DIBV5, "DIBV5"),
        (CF_BITMAP, "Bitmap"),
        (RegisterClipboardFormatW("PNG"), "PNG")
    ];

    /// <summary>Changes with every modification of the clipboard, whoever makes it.</summary>
    public static uint SequenceNumber => GetClipboardSequenceNumber();

    /// <summary>Replaces the clipboard content with plain text. Call on the thread that owns <paramref name="owner"/>.</summary>
    public static void SetText(IntPtr owner, string text)
    {
        var bytes = new byte[(text.Length + 1) * sizeof(char)];
        System.Text.Encoding.Unicode.GetBytes(text, bytes);
        Replace(owner, CF_UNICODETEXT, bytes);
    }

    /// <summary>
    /// Replaces the clipboard content with a small picture and returns the bytes that were placed.
    /// Call on the thread that owns <paramref name="owner"/>.
    /// </summary>
    public static byte[] SetSmallBitmap(IntPtr owner)
    {
        const int size = 16;
        const int headerSize = 40;
        var dib = new byte[headerSize + size * size * 4];
        using (var writer = new BinaryWriter(new MemoryStream(dib)))
        {
            // BITMAPINFOHEADER for an uncompressed 32-bit bitmap, followed by the pixels.
            writer.Write(headerSize);
            writer.Write(size);
            writer.Write(size);
            writer.Write((short)1);
            writer.Write((short)32);
            writer.Write(0);
            writer.Write(size * size * 4);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            for (var pixel = 0; pixel < size * size; pixel++)
            {
                writer.Write((byte)(pixel * 3));
                writer.Write((byte)(255 - pixel));
                writer.Write((byte)0x80);
                writer.Write((byte)0xFF);
            }
        }

        Replace(owner, CF_DIB, dib);
        return dib;
    }

    /// <summary>The text on the clipboard, or null when it holds no text.</summary>
    public static string? ReadText()
    {
        Open(IntPtr.Zero);
        try
        {
            if (!IsClipboardFormatAvailable(CF_UNICODETEXT))
                return null;

            var memory = GetClipboardData(CF_UNICODETEXT);
            if (memory == IntPtr.Zero)
                return null;

            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero)
                return null;

            try
            {
                return Marshal.PtrToStringUni(pointer);
            }
            finally
            {
                GlobalUnlock(memory);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>The names of the picture formats the clipboard currently offers, converted ones included.</summary>
    public static IReadOnlyList<string> AvailableImageFormats() =>
        ImageFormats.Where(format => format.Format != 0 && IsClipboardFormatAvailable(format.Format))
            .Select(format => format.Name)
            .ToList();

    /// <summary>The device-independent bitmap on the clipboard, or null when there is none.</summary>
    public static byte[]? ReadDib()
    {
        Open(IntPtr.Zero);
        try
        {
            if (!IsClipboardFormatAvailable(CF_DIB))
                return null;

            var memory = GetClipboardData(CF_DIB);
            if (memory == IntPtr.Zero)
                return null;

            var length = (int)GlobalSize(memory).ToUInt64();
            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero || length <= 0)
                return null;

            try
            {
                var bytes = new byte[length];
                Marshal.Copy(pointer, bytes, 0, length);
                return bytes;
            }
            finally
            {
                GlobalUnlock(memory);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static void Replace(IntPtr owner, uint format, byte[] content)
    {
        var memory = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)content.Length);
        if (memory == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Memory for the clipboard could not be allocated.");

        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Memory for the clipboard could not be locked.");
            Marshal.Copy(content, 0, pointer, content.Length);
            GlobalUnlock(memory);

            // The clipboard needs an owner window: data cannot be set after emptying a clipboard opened without one.
            Open(owner);
            try
            {
                if (!EmptyClipboard())
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The clipboard could not be emptied.");
                if (SetClipboardData(format, memory) == IntPtr.Zero)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "The clipboard did not accept the data.");

                // From here on the memory belongs to the clipboard.
                memory = IntPtr.Zero;
            }
            finally
            {
                CloseClipboard();
            }
        }
        finally
        {
            if (memory != IntPtr.Zero)
                GlobalFree(memory);
        }
    }

    // Another program may hold the clipboard for a moment, so opening is retried for a short while.
    private static void Open(IntPtr owner)
    {
        if (Wait.Until(() => OpenClipboard(owner), Timeouts.ClipboardOpen, pollMilliseconds: 20))
            return;

        throw new ScenarioFailure(
            $"The clipboard could not be opened within {Timeouts.ClipboardOpen.TotalSeconds:0} s; another program keeps it open.");
    }
}
