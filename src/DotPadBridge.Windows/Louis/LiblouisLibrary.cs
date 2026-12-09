using System.Runtime.InteropServices;
using System.Text;
using DotPadBridge.Core.Localization;
using DotPadBridge.Windows.Sdk;

namespace DotPadBridge.Windows.Louis;

/// <summary>
/// Binding of the liblouis.dll shipped unmodified in DotPad Windows SDK 3.0.2
/// (liblouis 3.31.0 per the SDK's THIRD-PARTY-NOTICES, LGPL-2.1-or-later).
/// <para>
/// liblouis keeps global state (compiled-table cache, data path, log callback) and is
/// not thread-safe. The SDK's TTBEngine may use the same in-process copy, so every call
/// into liblouis or into SDK translation must happen on one thread (the native worker).
/// This wrapper never calls lou_setDataPath or lou_free, so the SDK's own use is not
/// disturbed. Tables are passed as absolute paths.
/// </para>
/// </summary>
public sealed unsafe class LiblouisLibrary
{
    public const string DllFileName = "liblouis.dll";

    // liblouis translationModes (liblouis.h, 3.x).
    public const int ModeNoContractions = 1;
    public const int ModeDotsIO = 4;
    public const int ModeUcBrl = 64;

    private readonly nint _module;
    private readonly delegate* unmanaged[Cdecl]<byte*> _version;
    private readonly delegate* unmanaged[Cdecl]<int> _charSize;
    private readonly delegate* unmanaged[Cdecl]<byte*, int> _checkTable;
    private readonly delegate* unmanaged[Cdecl]<byte*, void*, int*, void*, int*, ushort*, byte*, int, int> _translateString;

    private LiblouisLibrary(nint module)
    {
        _module = module;
        _version = (delegate* unmanaged[Cdecl]<byte*>)Export("lou_version");
        _charSize = (delegate* unmanaged[Cdecl]<int>)Export("lou_charSize");
        _checkTable = (delegate* unmanaged[Cdecl]<byte*, int>)Export("lou_checkTable");
        _translateString = (delegate* unmanaged[Cdecl]<byte*, void*, int*, void*, int*, ushort*, byte*, int, int>)Export("lou_translateString");
        Version = Marshal.PtrToStringAnsi((nint)_version()) ?? "unknown";
        CharSize = _charSize();
        if (CharSize is not (2 or 4))
        {
            throw new DotPadSdkLoadException(new UiMessage(TextId.NativeWidechar, CharSize));
        }
    }

    public string Version { get; }

    /// <summary>Size of liblouis widechar: 2 (UTF-16 code units) or 4 (UTF-32).</summary>
    public int CharSize { get; }

    public static LiblouisLibrary Load(string directory)
    {
        string path = Path.GetFullPath(Path.Combine(directory, DllFileName));
        if (!File.Exists(path))
        {
            throw new DotPadSdkLoadException(new UiMessage(TextId.NativeFileMissing, DllFileName, path));
        }

        nint module;
        try
        {
            module = NativeLibrary.Load(path);
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
        {
            throw new DotPadSdkLoadException(NativeRuntimeCheck.DescribeLoadFailure(DllFileName, ex), ex);
        }

        return new LiblouisLibrary(module);
    }

    private nint Export(string name)
    {
        if (!NativeLibrary.TryGetExport(_module, name, out nint address) || address == 0)
        {
            throw new DotPadSdkLoadException(new UiMessage(TextId.NativeExportMissing, DllFileName, name));
        }

        return address;
    }

    /// <summary>
    /// Encodes a table list for liblouis (char*, opened with the ANSI code page by the
    /// MinGW C runtime). Falls back to 8.3 short paths if a path is not representable.
    /// Commas separate tables in liblouis, so a path containing a comma is rejected.
    /// </summary>
    public static byte[] EncodeTableList(IEnumerable<string> tablePaths)
    {
        var parts = new List<string>();
        foreach (string path in tablePaths)
        {
            string full = Path.GetFullPath(path);
            if (!File.Exists(full))
            {
                throw new BrailleTablePathException(new UiMessage(TextId.TableFileMissing, full));
            }

            string candidate = full;
            if (!AnsiRoundTrips(candidate))
            {
                candidate = ShortPath(full) ?? candidate;
            }

            if (!AnsiRoundTrips(candidate))
            {
                throw new BrailleTablePathException(new UiMessage(TextId.TablePathCodePage, full));
            }

            if (candidate.Contains(','))
            {
                throw new BrailleTablePathException(new UiMessage(TextId.TablePathComma, full));
            }

            parts.Add(candidate);
        }

        string list = string.Join(",", parts);
        byte[] ansi = AnsiBytes(list);
        byte[] terminated = new byte[ansi.Length + 1];
        ansi.CopyTo(terminated, 0);
        return terminated;
    }

    private static byte[] AnsiBytes(string value)
    {
        nint p = Marshal.StringToHGlobalAnsi(value);
        try
        {
            int length = 0;
            while (((byte*)p)[length] != 0)
            {
                length++;
            }

            return new ReadOnlySpan<byte>((void*)p, length).ToArray();
        }
        finally
        {
            Marshal.FreeHGlobal(p);
        }
    }

    private static bool AnsiRoundTrips(string value)
    {
        nint p = Marshal.StringToHGlobalAnsi(value);
        try
        {
            return string.Equals(Marshal.PtrToStringAnsi(p), value, StringComparison.Ordinal);
        }
        finally
        {
            Marshal.FreeHGlobal(p);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetShortPathNameW")]
    private static extern uint GetShortPathName(string longPath, char[] shortPath, uint bufferLength);

    private static string? ShortPath(string path)
    {
        var buffer = new char[1024];
        uint length = GetShortPathName(path, buffer, (uint)buffer.Length);
        return length == 0 || length >= buffer.Length ? null : new string(buffer, 0, (int)length);
    }

    public bool CheckTable(byte[] encodedTableList)
    {
        fixed (byte* table = encodedTableList)
        {
            return _checkTable(table) != 0;
        }
    }

    /// <summary>
    /// Translates <paramref name="text"/> and returns braille cells in standard dot order
    /// (bit 0 = dot 1 … bit 7 = dot 8). Uses dotsIO|ucBrl output (U+2800 + dots).
    /// </summary>
    public byte[] Translate(byte[] encodedTableList, string text, bool noContractions = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return [];
        }

        int mode = ModeDotsIO | ModeUcBrl | (noContractions ? ModeNoContractions : 0);
        int[] input32 = CharSize == 4 ? ToUtf32(text) : [];
        int inputLength = CharSize == 4 ? input32.Length : text.Length;
        int capacity = Math.Max(64, inputLength * 6 + 16);
        for (int attempt = 0; attempt < 6; attempt++, capacity *= 2)
        {
            int consumed = inputLength;
            int produced = capacity;
            int ok;
            byte[] output = new byte[capacity * CharSize];
            fixed (byte* table = encodedTableList)
            fixed (char* in16 = text)
            fixed (int* in32 = input32)
            fixed (byte* outBuffer = output)
            {
                void* input = CharSize == 4 ? in32 : in16;
                ok = _translateString(table, input, &consumed, outBuffer, &produced, null, null, mode);
            }

            if (ok == 0)
            {
                throw new BrailleTranslationException(new UiMessage(TextId.LouisTranslateFailed));
            }

            if (consumed < inputLength)
            {
                continue; // output buffer was too small
            }

            return Decode(output, produced);
        }

        throw new BrailleTranslationException(new UiMessage(TextId.LouisOutputTooLong));
    }

    private byte[] Decode(byte[] output, int count)
    {
        var cells = new byte[count];
        for (int i = 0; i < count; i++)
        {
            int value = CharSize == 4
                ? BitConverter.ToInt32(output, i * 4)
                : BitConverter.ToUInt16(output, i * 2);
            if ((value & 0xFF00) == 0x2800)
            {
                cells[i] = (byte)(value & 0xFF);
            }
            else if ((value & 0x8000) != 0)
            {
                cells[i] = (byte)(value & 0xFF); // dotsIO without ucBrl
            }
            else if (value == ' ' || value == 0)
            {
                cells[i] = 0;
            }
            else
            {
                throw new BrailleTranslationException(new UiMessage(TextId.LouisNotBraille, value.ToString("X4", System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return cells;
    }

    private static int[] ToUtf32(string text)
    {
        var list = new List<int>(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            list.Add(rune.Value);
        }

        return [.. list];
    }
}

/// <summary>Text could not be translated to braille. The engine shows it as a notice, in the user's language.</summary>
public sealed class BrailleTranslationException : LocalizedException
{
    public BrailleTranslationException(UiMessage message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>
/// A braille table cannot be used where the program was unpacked (missing file, a comma in the
/// path, a path the system code page cannot express). The user is shown this at start-up.
/// </summary>
public sealed class BrailleTablePathException : IOException, ILocalizedError
{
    public BrailleTablePathException(UiMessage message)
        : base(message.ToString())
    {
        UiMessage = message;
    }

    public UiMessage UiMessage { get; }
}
