using System.Runtime.InteropServices;

namespace ScanChart;

internal static class ReducedColorImage
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    private delegate IntPtr LoadImage(int format, string path, int flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr ConvertImage(IntPtr bitmap);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr QuantizeImage(IntPtr bitmap, int algorithm, int paletteSize, int reservedSize, IntPtr reservedPalette);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool SaveImage(int format, IntPtr bitmap, string path, int flags);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnloadImage(IntPtr bitmap);

    public static void Create(string source, string destination, string libraryPath)
    {
        var library = NativeLibrary.Load(libraryPath);
        try
        {
            T Function<T>(string name) where T : Delegate =>
                Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

            var load = Function<LoadImage>("FreeImage_LoadU");
            var convert = Function<ConvertImage>("FreeImage_ConvertTo24Bits");
            var quantize = Function<QuantizeImage>("FreeImage_ColorQuantizeEx");
            var save = Function<SaveImage>("FreeImage_SaveU");
            var unload = Function<UnloadImage>("FreeImage_Unload");
            IntPtr original = IntPtr.Zero, rgb = IntPtr.Zero, indexed = IntPtr.Zero, reduced = IntPtr.Zero;
            try
            {
                const int png = 13;
                original = load(png, source, 0);
                if (original == IntPtr.Zero) throw new InvalidOperationException("FreeImage could not load the PNG.");
                rgb = convert(original);
                if (rgb == IntPtr.Zero) throw new InvalidOperationException("FreeImage could not convert the PNG to RGB.");
                indexed = quantize(rgb, 1, 64, 0, IntPtr.Zero);
                if (indexed == IntPtr.Zero) throw new InvalidOperationException("FreeImage could not reduce the PNG palette.");
                reduced = convert(indexed);
                if (reduced == IntPtr.Zero) throw new InvalidOperationException("FreeImage could not convert the reduced image to RGB.");
                if (!save(png, reduced, destination, 0)) throw new InvalidOperationException("FreeImage could not save the reduced PNG.");
            }
            finally
            {
                if (reduced != IntPtr.Zero) unload(reduced);
                if (indexed != IntPtr.Zero) unload(indexed);
                if (rgb != IntPtr.Zero) unload(rgb);
                if (original != IntPtr.Zero) unload(original);
            }
        }
        finally { NativeLibrary.Free(library); }
    }
}
