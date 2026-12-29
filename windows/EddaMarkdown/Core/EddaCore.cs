using System.Runtime.InteropServices;
using System.Text;

namespace EddaMarkdown.Core;

internal enum FileStatus
{
    Ok = 0,
    Changed = 1,
    NotText = 2,
    Failed = 3,
    Missing = 4,

    /// <summary>Another program saved at the same moment. Its version is only in the folder that the message names.</summary>
    Rescued = 5,
}

/// <summary>A file operation failed. The message is written for the user.</summary>
internal sealed class EddaFileException(FileStatus status, string message) : Exception(message)
{
    public FileStatus Status { get; } = status;
}

/// <summary>What a file holds. The stamp identifies those bytes in the next write.</summary>
internal sealed class FileContent(string text, bool bom, ulong stamp)
{
    public string Text { get; } = text;
    public bool Bom { get; } = bom;
    public ulong Stamp { get; } = stamp;

    /// <summary>
    /// Whether writing this text would lead to the same bytes. Comparing the parts is not enough, because
    /// a U+FEFF at the start of a text reads as a byte order mark the next time.
    /// </summary>
    public bool Matches(string text, bool bom) => (Bom || !bom) && (Bom && !bom ? "\uFEFF" + Text : Text) == text;
}

/// <summary>The Rust library that both apps share. See <c>core/include/edda.h</c>.</summary>
internal static unsafe class EddaCore
{
    /// <summary>Windows allows names that are not valid text. Replacing the broken part could lead to another file.</summary>
    public static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static Analysis Analyze(string text)
    {
        NativeAnalysis native;
        fixed (char* data = text)
        {
            if (edda_analyze(data, (UIntPtr)text.Length, &native) != FileStatus.Ok)
            {
                throw new InvalidOperationException("Internal error in edda-core.");
            }
        }
        try
        {
            var spans = new MarkdownSpan[(int)native.Count];
            for (var i = 0; i < spans.Length; i++)
            {
                spans[i] = native.Spans[i];
            }
            return new Analysis(spans, native.Strings.ToString());
        }
        finally
        {
            edda_analysis_free(native);
        }
    }

    public static FileContent Read(string path)
    {
        NativeDocument native;
        NativeText error;
        fixed (byte* name = Utf8(path))
        {
            Check(edda_read(name, &native, &error), error);
        }
        return new FileContent(Take(native.Text), native.Bom != 0, native.Stamp);
    }

    /// <summary>
    /// Saves a file and returns its new stamp. Without an expected stamp, the file must not exist yet.
    /// </summary>
    public static ulong Write(string path, string text, bool bom, ulong? expected)
    {
        var known = expected.GetValueOrDefault();
        ulong stamp;
        NativeText error;
        fixed (byte* name = Utf8(path))
        fixed (char* data = text)
        {
            var status = edda_write(
                name, data, (UIntPtr)text.Length, bom, expected.HasValue ? &known : null, &stamp, &error);
            Check(status, error);
        }
        return stamp;
    }

    /// <summary>Whether the owner of this Ed25519 key signed exactly these bytes.</summary>
    public static bool IsSigned(byte[] data, byte[] signature, byte[] key)
    {
        if (data.Length == 0 || signature.Length != 64 || key.Length != 32)
        {
            return false;
        }
        fixed (byte* bytes = data, mark = signature, owner = key)
        {
            return edda_is_signed(bytes, (UIntPtr)data.Length, mark, owner);
        }
    }

    private static void Check(FileStatus status, NativeText error)
    {
        if (status != FileStatus.Ok)
        {
            throw new EddaFileException(status, Take(error));
        }
    }

    private static string Take(NativeText native)
    {
        try
        {
            return native.ToString();
        }
        finally
        {
            edda_text_free(native);
        }
    }

    private static byte[] Utf8(string path)
    {
        try
        {
            return StrictUtf8.GetBytes(path + '\0');
        }
        catch (EncoderFallbackException)
        {
            throw new EddaFileException(FileStatus.Failed, "The name has a broken character. Rename the file to use it here.");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeText
    {
        private readonly char* data;
        private readonly UIntPtr length;

        public override string ToString() => new(data, 0, (int)length);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeAnalysis
    {
        public readonly MarkdownSpan* Spans;
        public readonly UIntPtr Count;
        public readonly NativeText Strings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeDocument
    {
        public readonly NativeText Text;
        public readonly ulong Stamp;
        public readonly byte Bom;
    }

    private const string Library = "edda_core";

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern FileStatus edda_analyze(char* text, UIntPtr length, NativeAnalysis* analysis);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern void edda_analysis_free(NativeAnalysis analysis);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern FileStatus edda_read(byte* path, NativeDocument* document, NativeText* error);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern FileStatus edda_write(
        byte* path,
        char* text,
        UIntPtr length,
        [MarshalAs(UnmanagedType.I1)] bool bom,
        ulong* expected,
        ulong* stamp,
        NativeText* error);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    private static extern void edda_text_free(NativeText text);

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool edda_is_signed(byte* data, UIntPtr length, byte* signature, byte* key);
}
