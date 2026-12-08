using System.Runtime.InteropServices;

namespace Installer.Updater.Winget;

/// <summary>MSZIP through the Windows Compression API (cabinet.dll, buffered mode), the format of winget's versionData.mszyml.</summary>
public static class Mszip
{
    const uint COMPRESS_ALGORITHM_MSZIP = 2;
    const ulong MaxSize = 64UL << 20;   // a versionData list is a few KB

    public static byte[] Decompress(byte[] data)
    {
        if (!CreateDecompressor(COMPRESS_ALGORITHM_MSZIP, IntPtr.Zero, out var h)) throw Fail("mở bộ giải nén");
        try { return Run((byte[]? o, nuint os, out nuint n) => Decompress(h, data, (nuint)data.Length, o, os, out n), "giải nén"); }
        finally { CloseDecompressor(h); }
    }

    /// <summary>For tests: builds an .mszyml body.</summary>
    public static byte[] Compress(byte[] data)
    {
        if (!CreateCompressor(COMPRESS_ALGORITHM_MSZIP, IntPtr.Zero, out var h)) throw Fail("mở bộ nén");
        try { return Run((byte[]? o, nuint os, out nuint n) => Compress(h, data, (nuint)data.Length, o, os, out n), "nén"); }
        finally { CloseCompressor(h); }
    }

    delegate bool Call(byte[]? output, nuint outSize, out nuint size);

    // First call asks for the size (fails with ERROR_INSUFFICIENT_BUFFER), the second fills the buffer.
    static byte[] Run(Call call, string what)
    {
        if (!call(null, 0, out var size) && Marshal.GetLastWin32Error() != 122) throw Fail(what);
        if (size > MaxSize) throw new InvalidDataException("Dữ liệu MSZIP lớn bất thường (trên 64 MB).");
        var buf = new byte[(int)size];
        if (!call(buf, size, out var written)) throw Fail(what);
        return written == size ? buf : buf[..(int)written];
    }

    static InvalidDataException Fail(string what) => new($"Không {what} được dữ liệu MSZIP (mã lỗi {Marshal.GetLastWin32Error()}).");

    [DllImport("cabinet.dll", SetLastError = true)] static extern bool CreateDecompressor(uint algorithm, IntPtr allocationRoutines, out IntPtr handle);
    [DllImport("cabinet.dll", SetLastError = true)] static extern bool Decompress(IntPtr h, byte[] input, nuint inputSize, byte[]? output, nuint outputSize, out nuint size);
    [DllImport("cabinet.dll")] static extern bool CloseDecompressor(IntPtr h);
    [DllImport("cabinet.dll", SetLastError = true)] static extern bool CreateCompressor(uint algorithm, IntPtr allocationRoutines, out IntPtr handle);
    [DllImport("cabinet.dll", SetLastError = true)] static extern bool Compress(IntPtr h, byte[] input, nuint inputSize, byte[]? output, nuint outputSize, out nuint size);
    [DllImport("cabinet.dll")] static extern bool CloseCompressor(IntPtr h);
}
