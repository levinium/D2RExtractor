using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using D2RExtractor.Models;

namespace D2RExtractor.Native;

/// <summary>
/// P/Invoke declarations for Ladislav Zezula's CascLib.dll.
///
/// IMPORTANT: You must place CascLib.dll (x64) in the Tools\ folder before building.
/// Obtain it from either:
///   - Ladik's CASC Viewer download: https://www.zezula.net/en/casc/main.html
///     (extract CascLib.dll from the CascViewer zip)
///   - CascLib GitHub releases: https://github.com/ladislav-zezula/CascLib
///
/// On Windows this binds to CascLib.dll; elsewhere to libcasc.so, resolved at runtime (see
/// the DllImportResolver in the static constructor). The struct layout differs between the
/// two - see FindDataLayout.
/// </summary>
internal static class CascLib
{
    private const string DllName = "CascLib.dll";

    /// <summary>
    /// SONAME of the CascLib shared library off Windows. CascLib's CMake build produces
    /// libcasc.so; it is not a "CascLib.dll" by any spelling, which is why the resolver below
    /// is needed at all.
    /// </summary>
    private const string UnixLibraryName = "libcasc.so";

    /// <summary>
    /// Points the <c>CascLib.dll</c> imports at the platform's real library.
    ///
    /// <para>
    /// The [DllImport] name is left as "CascLib.dll" so the declarations still read against
    /// CascLib's own documentation and nothing changes on Windows. But .NET's probing for that
    /// name only ever tries CascLib.dll, libCascLib.dll, CascLib.dll.so and libCascLib.dll.so -
    /// never libcasc.so - so off Windows it has to be redirected explicitly.
    /// </para>
    /// </summary>
    static CascLib()
    {
        if (OperatingSystem.IsWindows()) return;

        NativeLibrary.SetDllImportResolver(typeof(CascLib).Assembly, (name, assembly, searchPath) =>
            name == DllName && NativeLibrary.TryLoad(UnixLibraryName, assembly, searchPath, out IntPtr handle)
                ? handle
                : IntPtr.Zero);
    }

    /// <summary>
    /// Upper bound on CASC_FIND_DATA.szFileName across platforms. This is NOT a build-time
    /// choice: CascLib 3.x uses the Windows MAX_PATH (260) on Windows and 1024 elsewhere, so the
    /// value in effect is selected at runtime by FindDataLayout.MaxPath.
    /// </summary>
    internal const int CASC_MAX_PATH = 1024;

    /// <summary>Size of a CASC content/encoding key (an MD5 digest).</summary>
    internal const int MD5_HASH_SIZE = 16;

    /// <summary>Invalid file data ID sentinel value.</summary>
    internal const uint CASC_INVALID_ID = 0xFFFFFFFF;

    // CascOpenFile flags
    internal const uint CASC_OPEN_BY_NAME = 0x00000000;
    internal const uint CASC_OPEN_BY_DATAFILE_NUMBER = 0x00000001;
    internal const uint CASC_OPEN_BY_CKEY = 0x00000002;
    internal const uint CASC_OPEN_BY_EKEY = 0x00000003;

    // CascOpenStorageEx feature flags
    internal const uint CASC_FEATURE_ONLINE = 0x00000400;
    internal const uint CASC_FEATURE_FORCE_DOWNLOAD = 0x00001000;
    internal const uint CASC_FEATURE_ALLOW_DOWNLOAD = 0x00002000;

    /// <summary>
    /// Runtime layout of CASC_FIND_DATA, which is <b>not</b> the same on every platform.
    ///
    /// <para>
    /// CascLib sizes szFileName with MAX_PATH. On Windows that is the SDK's 260; everywhere else
    /// CascPort.h defines it as 1024. Same CascLib version, different struct - 344 bytes against
    /// 1104. And because 260 is not 8-aligned while 1024 is, the padding before the first
    /// ULONGLONG differs too, so the offsets are not a shared "base + constant" either.
    /// </para>
    ///
    /// <para>
    /// C# cannot vary <c>[FieldOffset]</c> at runtime, so the struct below is an opaque buffer
    /// and every field is read through the offsets here. Values verified against
    /// <c>offsetof()</c> from a C probe compiled against CascLib's own headers.
    /// </para>
    /// </summary>
    private static class FindDataLayout
    {
        /// <summary>Allocation size: the larger of the two layouts, so CascLib can never
        /// write past the end of our buffer whichever platform we are on.</summary>
        internal const int BufferSize = 1104;

        private static readonly bool Win = OperatingSystem.IsWindows();

        //                                                      Windows   Unix
        internal static readonly int MaxPath   = Win ?   260 :   1024;
        internal static readonly int CKey      = Win ?   260 :   1024;
        internal static readonly int FileSize  = Win ?   304 :   1064;
        internal static readonly int PlainName = Win ?   312 :   1072;
    }

    /// <summary>
    /// Data returned by CascFindFirstFile / CascFindNextFile.
    ///
    /// <para>
    /// Deliberately opaque: the native layout is platform-dependent (see
    /// <see cref="FindDataLayout"/>), so declaring fields here would bake in one platform's
    /// offsets. Read through the accessors below instead.
    /// </para>
    ///
    /// <para>
    /// It stays a blittable fixed buffer rather than a marshalled struct because the runtime can
    /// then pin it and pass a pointer directly, with no per-entry marshalling stub and no
    /// ANSI-to-UTF-16 string allocation. The scan visits millions of entries to keep ~150k
    /// matches, so nothing is materialised until a prefix actually hits.
    /// </para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct CASC_FIND_DATA
    {
        public fixed byte Buffer[FindDataLayout.BufferSize];
    }

    /// <summary>
    /// Extended arguments for CascOpenStorageEx.
    /// Layout matches CASC_OPEN_STORAGE_ARGS in CascLib.h (3.x) for x64.
    /// String and function-pointer fields are marshaled as IntPtr so their lifetime
    /// can be controlled explicitly (allocate with Marshal.StringToHGlobalAnsi, free after call).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CASC_OPEN_STORAGE_ARGS
    {
        public IntPtr Size;                  // size_t — set to Marshal.SizeOf<CASC_OPEN_STORAGE_ARGS>()
        public IntPtr szLocalPath;           // LPCTSTR — path to storage directory
        public IntPtr szCodeName;            // LPCTSTR — product code, or IntPtr.Zero for auto-detect
        public IntPtr szRegion;              // LPCTSTR — region, or IntPtr.Zero
        public IntPtr PfnProgressCallback;   // PFNPROGRESSCALLBACK — IntPtr.Zero (unused)
        public IntPtr PtrProgressParam;      // void* — IntPtr.Zero
        public IntPtr PfnProductCallback;    // PFNPRODUCTCALLBACK — IntPtr.Zero
        public IntPtr PtrProductParam;       // void* — IntPtr.Zero
        public uint dwLocaleMask;            // DWORD — locale mask; 0 for all
        public uint dwFlags;                 // CASC_FEATURE_XXX flags
        public IntPtr szBuildKey;            // LPCTSTR — IntPtr.Zero for auto-detect
        public IntPtr szCdnHostUrl;          // LPCTSTR — IntPtr.Zero for default CDN
    }

    /// <summary>Opens a CASC storage at the given path.</summary>
    /// <param name="szDataPath">Full path to the game folder (e.g. "C:\Program Files (x86)\Diablo II Resurrected").</param>
    /// <param name="dwLocaleMask">Locale mask; pass 0 for all locales.</param>
    /// <param name="phStorage">Receives the storage handle on success.</param>
    /// <returns>True on success.</returns>
    [DllImport(DllName, EntryPoint = "CascOpenStorage", CharSet = CharSet.Ansi,
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascOpenStorage(string szDataPath, uint dwLocaleMask, out IntPtr phStorage);

    /// <summary>Opens a CASC storage with extended parameters (CDN fallback, online mode, etc.).</summary>
    /// <remarks>
    /// The native signature uses C++ <c>bool</c> (1 byte) for <paramref name="bOnlineStorage"/>,
    /// not Win32 <c>BOOL</c> (4 bytes). Marshal as <c>UnmanagedType.U1</c> to match.
    /// </remarks>
    [DllImport(DllName, EntryPoint = "CascOpenStorageEx", CharSet = CharSet.Ansi,
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascOpenStorageEx(
        string? szParams,
        ref CASC_OPEN_STORAGE_ARGS pArgs,
        [MarshalAs(UnmanagedType.U1)] bool bOnlineStorage,
        out IntPtr phStorage);

    /// <summary>Closes a CASC storage handle.</summary>
    [DllImport(DllName, EntryPoint = "CascCloseStorage",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascCloseStorage(IntPtr hStorage);

    /// <summary>Begins enumeration of files in the CASC storage.</summary>
    /// <param name="hStorage">Storage handle from CascOpenStorage.</param>
    /// <param name="szMask">Wildcard mask (e.g. "*" for all files).</param>
    /// <param name="pFindData">Receives info about the first matching file.</param>
    /// <param name="szListFile">Path to a list file, or null to use the internal list.</param>
    /// <returns>Find handle, or IntPtr.Zero on failure.</returns>
    [DllImport(DllName, EntryPoint = "CascFindFirstFile", CharSet = CharSet.Ansi,
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    internal static extern IntPtr CascFindFirstFile(IntPtr hStorage, string szMask,
        out CASC_FIND_DATA pFindData, string? szListFile);

    /// <summary>Continues enumeration started by CascFindFirstFile.</summary>
    [DllImport(DllName, EntryPoint = "CascFindNextFile",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascFindNextFile(IntPtr hFind, out CASC_FIND_DATA pFindData);

    /// <summary>Closes a find handle returned by CascFindFirstFile.</summary>
    [DllImport(DllName, EntryPoint = "CascFindClose",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascFindClose(IntPtr hFind);

    /// <summary>Opens a file within the CASC storage by its virtual path name.</summary>
    /// <param name="hStorage">Storage handle.</param>
    /// <param name="szFileName">Virtual file path (e.g. "data\global\ui\...").</param>
    /// <param name="dwLocale">Locale; pass 0 for default.</param>
    /// <param name="dwFlags">Open flags; use CASC_OPEN_BY_NAME (0).</param>
    /// <param name="phFile">Receives the file handle on success.</param>
    [DllImport(DllName, EntryPoint = "CascOpenFile", CharSet = CharSet.Ansi,
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascOpenFile(IntPtr hStorage, string szFileName,
        uint dwLocale, uint dwFlags, out IntPtr phFile);

    /// <summary>Returns the size of an open CASC file.</summary>
    /// <param name="hFile">File handle from CascOpenFile.</param>
    /// <param name="pdwFileSizeHigh">High 32 bits of size (for files &gt; 4 GB). Usually 0.</param>
    /// <returns>Low 32 bits of the file size, or CASC_INVALID_SIZE on failure.</returns>
    [DllImport(DllName, EntryPoint = "CascGetFileSize",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    internal static extern uint CascGetFileSize(IntPtr hFile, out uint pdwFileSizeHigh);

    /// <summary>Reads data from an open CASC file.</summary>
    /// <param name="hFile">File handle.</param>
    /// <param name="lpBuffer">Buffer to receive the data.</param>
    /// <param name="dwToRead">Number of bytes to read.</param>
    /// <param name="pdwRead">Receives the number of bytes actually read.</param>
    [DllImport(DllName, EntryPoint = "CascReadFile",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascReadFile(IntPtr hFile, byte[] lpBuffer, uint dwToRead, out uint pdwRead);

    /// <summary>Closes a file handle opened by CascOpenFile.</summary>
    [DllImport(DllName, EntryPoint = "CascCloseFile",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    internal static extern bool CascCloseFile(IntPtr hFile);

    // CascGetStorageInfo — CASC_STORAGE_INFO_CLASS enum values
    private const uint CascStorageLocalFileCount = 0;
    private const uint CascStorageTotalFileCount = 1;

    /// <summary>Queries information about an open CASC storage.</summary>
    [DllImport(DllName, EntryPoint = "CascGetStorageInfo",
        CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool CascGetStorageInfo(
        IntPtr hStorage, uint InfoClass, ref uint pvStorageInfo,
        uint cbStorageInfo, ref uint pcbLengthNeeded);

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Opens CASC storage with automatic fallback for installations where the standard
    /// local-only open fails (e.g. Steam D2R after patch 3.1.2).
    ///
    /// Strategy — for each candidate path (game root, then Data subfolder):
    ///   1. Try CascOpenStorage (local-only, works for Battle.net).
    ///   2. If that fails, retry with CascOpenStorageEx + CASC_FEATURE_ONLINE (CDN fallback).
    ///   3. If that also fails, retry with full online-storage mode as a last resort.
    ///
    /// Throws <see cref="InvalidOperationException"/> with a descriptive message if all
    /// attempts fail, or if the DLL is too old to export CascOpenStorageEx.
    /// </summary>
    internal static IntPtr OpenStorageWithFallback(string installPath, Action<string>? log)
    {
        System.Diagnostics.Debug.Assert(
            Marshal.SizeOf<CASC_OPEN_STORAGE_ARGS>() == 88,
            $"CASC_OPEN_STORAGE_ARGS size mismatch: expected 88, got {Marshal.SizeOf<CASC_OPEN_STORAGE_ARGS>()}");

        // CascLib looks for .build.info / .build.db / versions in the given path and
        // walks UP parent directories — but not down into subfolders. Steam D2R may
        // place CASC metadata in a subfolder, so we probe multiple candidate paths.
        string[] candidatePaths = new[]
        {
            installPath,
            Path.Combine(installPath, "Data"),
        };

        // Diagnostic: log which CASC metadata files exist at each candidate path.
        foreach (string basePath in candidatePaths)
        {
            foreach (string file in new[] { ".build.info", ".build.db", ".product.db" })
            {
                string full = Path.Combine(basePath, file);
                log?.Invoke($"  [{(File.Exists(full) ? "FOUND" : "missing")}] {full}");
            }
        }

        // Track errors from all attempts for the final error message.
        var errors = new List<string>();

        foreach (string cascPath in candidatePaths)
        {
            // --- Attempt: standard local-only open ---
            if (CascOpenStorage(cascPath, 0, out IntPtr hStorage) && hStorage != IntPtr.Zero)
            {
                if (cascPath != installPath)
                    log?.Invoke($"CASC storage opened at alternate path: {cascPath}");
                return hStorage;
            }

            int err = Marshal.GetLastWin32Error();
            errors.Add($"CascOpenStorage('{cascPath}') → error {err}");
            log?.Invoke($"CascOpenStorage failed for '{cascPath}' (Win32 error {err}).");

            // --- Extended API attempts ---
            // CascLib may write back into the args struct, so create a fresh
            // one for each attempt. Path is passed via szParams (1st arg).
            try
            {
                // Attempt: ONLINE + ALLOW_DOWNLOAD — both flags are required.
                // ALLOW_DOWNLOAD lets CascLib download missing metadata from CDN.
                // ONLINE enables file data reads via CDN when files aren't local.
                var args1 = MakeStorageArgs(CASC_FEATURE_ONLINE | CASC_FEATURE_ALLOW_DOWNLOAD);
                log?.Invoke($"Trying CascOpenStorageEx with ONLINE+ALLOW_DOWNLOAD for '{cascPath}'…");
                if (CascOpenStorageEx(cascPath, ref args1, false, out hStorage) && hStorage != IntPtr.Zero)
                {
                    log?.Invoke($"CASC storage opened successfully with CDN support at '{cascPath}'.");
                    return hStorage;
                }

                err = Marshal.GetLastWin32Error();
                errors.Add($"CascOpenStorageEx('{cascPath}', ONLINE+ALLOW_DOWNLOAD) → error {err}");
                log?.Invoke($"CascOpenStorageEx (ONLINE+ALLOW_DOWNLOAD) failed for '{cascPath}' (Win32 error {err}).");

                // Attempt: full online storage mode as last resort.
                var args3 = MakeStorageArgs(CASC_FEATURE_ONLINE | CASC_FEATURE_ALLOW_DOWNLOAD);
                if (CascOpenStorageEx(cascPath, ref args3, true, out hStorage) && hStorage != IntPtr.Zero)
                {
                    log?.Invoke($"CASC storage opened in full online mode at '{cascPath}'.");
                    return hStorage;
                }

                err = Marshal.GetLastWin32Error();
                errors.Add($"CascOpenStorageEx('{cascPath}', online) → error {err}");
                log?.Invoke($"CascOpenStorageEx (online) failed for '{cascPath}' (Win32 error {err}).");
            }
            catch (EntryPointNotFoundException)
            {
                errors.Add($"CascOpenStorageEx not exported (DLL too old)");
                log?.Invoke("CascOpenStorageEx is not available in this CascLib.dll. " +
                            "Please update to CascLib.dll 3.0+ for improved compatibility.");
                // Don't retry extended API for remaining candidate paths.
                break;
            }
            // No unmanaged allocations to free — struct uses only value types.
        }

        throw new InvalidOperationException(
            "All CASC open attempts failed.\n" +
            string.Join("\n", errors) + "\n\n" +
            $"Ensure '{installPath}' is a valid D2R installation folder. " +
            "This may be a known issue with Steam D2R installations after patch 3.1.2. " +
            "Check https://github.com/ladislav-zezula/CascLib/issues/285 for updates, " +
            "and ensure you are using CascLib.dll 3.0 or newer.");
    }

    /// <summary>Creates a zero-initialized CASC_OPEN_STORAGE_ARGS with Size and dwFlags set.</summary>
    private static CASC_OPEN_STORAGE_ARGS MakeStorageArgs(uint dwFlags)
    {
        var args = new CASC_OPEN_STORAGE_ARGS();
        args.Size = (IntPtr)Marshal.SizeOf<CASC_OPEN_STORAGE_ARGS>();
        args.dwFlags = dwFlags;
        return args;
    }

    /// <summary>
    /// Whether the native CascLib can actually be loaded.
    ///
    /// <para>
    /// On Windows the DLL ships beside the executable, so a file check is the useful signal.
    /// Elsewhere libcasc.so is an ordinary shared library found through the dynamic linker, so
    /// ask the loader rather than guess at a path.
    /// </para>
    /// </summary>
    internal static bool IsDllPresent()
    {
        if (OperatingSystem.IsWindows())
            return File.Exists(Path.Combine(AppContext.BaseDirectory, DllName));

        // The overload that takes an assembly also looks beside the app, as the resolver above does.
        // The one-argument form asks only the system loader, and would call a bundled copy missing.
        if (NativeLibrary.TryLoad(UnixLibraryName, typeof(CascLib).Assembly, null, out IntPtr handle))
        {
            NativeLibrary.Free(handle);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Queries the total number of files in the CASC storage via CascGetStorageInfo.
    /// Returns the count, or -1 if the query fails.
    /// </summary>
    internal static long GetTotalFileCount(IntPtr hStorage)
    {
        uint value = 0, needed = 0;
        // Try TotalFileCount first, fall back to LocalFileCount.
        if (CascGetStorageInfo(hStorage, CascStorageTotalFileCount, ref value, 4, ref needed) && value > 0)
            return value;
        if (CascGetStorageInfo(hStorage, CascStorageLocalFileCount, ref value, 4, ref needed) && value > 0)
            return value;
        return -1;
    }

    // -----------------------------------------------------------------------
    // CASC_FIND_DATA field access
    //
    // These live outside EnumerateFiles because C# 12 forbids unsafe code inside an iterator
    // (CS1629), and EnumerateFiles is one. They also keep the hot path allocation-free: the scan
    // visits millions of entries, so nothing is materialised until a prefix actually matches.
    // -----------------------------------------------------------------------

    /// <summary>Reads szFileName as a string, normalising forward slashes to backslashes.</summary>
    private static unsafe string ReadFileName(ref CASC_FIND_DATA d)
    {
        fixed (byte* p = d.Buffer)
        {
            int max = FindDataLayout.MaxPath;
            int len = 0;
            while (len < max && p[len] != 0) len++;
            return System.Text.Encoding.ASCII.GetString(p, len).Replace('/', '\\');
        }
    }

    /// <summary>
    /// Case-insensitive ASCII prefix test performed directly on the raw buffer, treating '/' as '\'.
    /// Avoids allocating a string for the ~millions of entries that do not match.
    /// </summary>
    private static unsafe bool StartsWithAsciiIgnoreCase(ref CASC_FIND_DATA d, string prefix)
    {
        fixed (byte* p = d.Buffer)
        {
            if (prefix.Length > FindDataLayout.MaxPath) return false;
            for (int i = 0; i < prefix.Length; i++)
            {
                byte b = p[i];
                if (b == 0) return false;
                char c = (char)b;
                if (c == '/') c = '\\';
                if (char.ToLowerInvariant(c) != char.ToLowerInvariant(prefix[i])) return false;
            }
            return true;
        }
    }

    /// <summary>Reads FileSize from its platform-dependent offset.</summary>
    private static unsafe ulong ReadFileSize(ref CASC_FIND_DATA d)
    {
        fixed (byte* p = d.Buffer)
            return *(ulong*)(p + FindDataLayout.FileSize);
    }

    /// <summary>
    /// Copies the content key out as lower-case hex, or returns null if it is all zeroes.
    /// The copy is mandatory: <c>findData</c> is overwritten by the next CascFindNextFile call.
    /// </summary>
    private static unsafe string? ReadContentKeyHex(ref CASC_FIND_DATA d)
    {
        Span<byte> key = stackalloc byte[MD5_HASH_SIZE];
        bool nonZero = false;
        fixed (byte* b = d.Buffer)
        {
            byte* c = b + FindDataLayout.CKey;
            for (int i = 0; i < MD5_HASH_SIZE; i++)
            {
                key[i] = c[i];
                if (c[i] != 0) nonZero = true;
            }
        }
        return nonZero ? Convert.ToHexString(key).ToLowerInvariant() : null;
    }

    /// <summary>
    /// Cheap sanity check that the hard-coded field offsets match this CascLib.dll build.
    /// <para>
    /// <see cref="CASC_MAX_PATH"/> is a build-time assumption. Before content keys were read it
    /// could only produce visibly garbled file names; now a wrong value would silently yield
    /// garbage keys, which would make an update either rewrite everything or nothing. szPlainName
    /// points into szFileName, so if the offsets are right the delta between them must land inside
    /// the buffer — and because the struct is blittable, that pointer refers to our own memory.
    /// </para>
    /// </summary>
    private static unsafe bool LayoutLooksSane(ref CASC_FIND_DATA d)
    {
        fixed (byte* p = d.Buffer)
        {
            int max = FindDataLayout.MaxPath;

            // szPlainName points into szFileName, so with the right offsets the delta must land
            // inside the buffer. A wrong platform layout puts it wildly out of range.
            IntPtr plainName = *(IntPtr*)(p + FindDataLayout.PlainName);
            long delta = (long)plainName - (long)p;
            if (delta < 0 || delta >= max) return false;

            int len = 0;
            while (len < max && p[len] != 0) len++;
            return len > 0 && len < max;
        }
    }

    /// <summary>
    /// Enumerates all locally-available files in the storage whose virtual path begins with
    /// one of the given prefixes.
    /// <para>
    /// <paramref name="onScanProgress"/> is called approximately every 500 ms with the current
    /// file name being scanned (including non-matching files), so the caller can update the UI
    /// even during the long non-matching-file scan phase.
    /// </para>
    /// <para>
    /// <b>DLL bug workaround:</b> this build of CascLib never returns <c>false</c> from
    /// <c>CascFindNextFile</c> — it loops indefinitely. Enumeration is bounded by querying
    /// the total file count from <c>CascGetStorageInfo</c> (with a 10% safety margin).
    /// A hard fallback cap is used if the file count query fails.
    /// </para>
    /// </summary>
    internal static IEnumerable<StorageEntry> EnumerateFiles(
        IntPtr hStorage,
        string[] prefixFilters,
        CancellationToken ct,
        Action<string>? onScanProgress = null,
        Action<long>? onIndexBuildComplete = null,
        Action<string>? onDiagnosticLog = null)
    {
        // Query the total file count so we know when to stop, since CascFindNextFile
        // never returns false in this DLL build.
        long knownFileCount = GetTotalFileCount(hStorage);
        const long FallbackHardCap = 30_000_000;
        long iterationCap;

        if (knownFileCount > 0)
        {
            // Pad by 10% to account for any discrepancy between the reported count
            // and the actual number of entries the iterator visits.
            iterationCap = knownFileCount + (knownFileCount / 10);
            onDiagnosticLog?.Invoke(
                $"CASC storage reports {knownFileCount:N0} files — iteration cap set to {iterationCap:N0}.");
        }
        else
        {
            iterationCap = FallbackHardCap;
            onDiagnosticLog?.Invoke(
                $"CascGetStorageInfo unavailable — using fallback cap of {FallbackHardCap:N0}.");
        }

        var indexSw = System.Diagnostics.Stopwatch.StartNew();
        IntPtr hFind = CascFindFirstFile(hStorage, "*", out CASC_FIND_DATA findData, null);
        indexSw.Stop();
        if (hFind == IntPtr.Zero)
            yield break;

        onIndexBuildComplete?.Invoke(indexSw.ElapsedMilliseconds);

        // Validate the struct offsets once against this DLL build before trusting any content key.
        bool keysUsable = LayoutLooksSane(ref findData);
        if (!keysUsable)
        {
            onDiagnosticLog?.Invoke(
                "WARNING: CASC_FIND_DATA layout check failed — this CascLib.dll build does not match " +
                $"the expected offsets (CASC_MAX_PATH={CASC_MAX_PATH}). Content keys will not be read; " +
                "updates will fall back to size-only comparison.");
        }

        long totalEntries = 0;
        var  sw           = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            do
            {
                if (ct.IsCancellationRequested)
                    yield break;

                totalEntries++;
                if (totalEntries > iterationCap)
                {
                    onDiagnosticLog?.Invoke(
                        $"CASC scan: iteration cap of {iterationCap:N0} reached — stopping enumeration.");
                    break;
                }

                // Milestone progress every 500 k entries.
                if (totalEntries % 500_000 == 0)
                    onDiagnosticLog?.Invoke($"CASC scan: {totalEntries:N0} entries processed so far…");

                // Keep the UI alive with a progress ping every ~500 ms. This is the only place a
                // non-matching entry's name is materialised — roughly twice a second, not millions
                // of times.
                if (onScanProgress != null && sw.ElapsedMilliseconds >= 500)
                {
                    onScanProgress(ReadFileName(ref findData));
                    sw.Restart();
                }

                // Try to match this entry against the target prefixes, working on the raw buffer.
                // Note: bFileAvailable may be 0 for CDN-based Steam installs where data
                // isn't locally cached but is still extractable via CDN download.
                bool matched = false;
                foreach (var prefix in prefixFilters)
                {
                    if (StartsWithAsciiIgnoreCase(ref findData, prefix))
                    {
                        matched = true;
                        break;
                    }
                }

                if (matched)
                {
                    yield return new StorageEntry(
                        ReadFileName(ref findData),
                        ReadFileSize(ref findData),
                        keysUsable ? ReadContentKeyHex(ref findData) : null);
                }

            } while (CascFindNextFile(hFind, out findData));
        }
        finally
        {
            CascFindClose(hFind);
        }
    }
}
