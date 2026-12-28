using System;
using System.Runtime.InteropServices;

namespace TelegramSearchBot.Interop
{
    /// <summary>
    /// P/Invoke bindings for the tinyasr C API (see native/tinyasr/include/tinyasr.h).
    /// </summary>
    internal static class TinyASRNative
    {
        private const string LibraryName = "tinyasr";

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint tinyasr_version();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tinyasr_load_file(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string asrPath,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string vadPath,
            IntPtr err,
            nuint errLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tinyasr_free(IntPtr models);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tinyasr_set_threads(IntPtr models, uint threads);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint tinyasr_lang_count(IntPtr models);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tinyasr_lang(IntPtr models, uint index);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tinyasr_file_new(
            IntPtr models,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string language,
            uint beam,
            IntPtr err,
            nuint errLen);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tinyasr_file_push(IntPtr file, [In] float[] pcm, nuint count);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tinyasr_file_finish(IntPtr file);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern IntPtr tinyasr_file_next(IntPtr file);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void tinyasr_file_free(IntPtr file);
    }
}
