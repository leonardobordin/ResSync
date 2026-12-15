using System.Runtime.InteropServices;

namespace ResolutionManager.Services;

/// <summary>
/// Controls NVIDIA Digital Vibrance via nvapi64.dll.
/// Uses the same function IDs and calling convention as vibranceGUI:
///   LoadLibrary → GetProcAddress("nvapi_QueryInterface") → non-Ex DVC functions.
///
/// Monitor targeting is strict: a GDI device name (e.g. "\\.\DISPLAY2") is resolved to the
/// NvAPI display handle of exactly that monitor. When the monitor cannot be resolved the call
/// fails instead of falling back to "the first NVIDIA display", which used to apply the
/// vibrance to the wrong monitor.
/// </summary>
internal static class NvApiService
{
    // ── NvAPI function IDs ────────────────────────────────────────────────────
    private const uint FID_Initialize                       = 0x0150E828;
    private const uint FID_EnumNvidiaDisplayHandle          = 0x9ABDD40D;
    private const uint FID_GetAssociatedNvidiaDisplayHandle = 0x35C29134;
    private const uint FID_GetAssociatedNvidiaDisplayName   = 0x22A78B05;
    private const uint FID_GetAssociatedDisplayOutputId     = 0xD995937E;
    private const uint FID_GetDVCInfo                       = 0x4085DE45;   // non-Ex
    private const uint FID_SetDVCLevel                      = 0x172409B4;   // non-Ex

    private const int NVAPI_OK = 0;

    // NV_DISPLAY_DVC_INFO v1 — 16 bytes; MAKE_NVAPI_VERSION(NV_DISPLAY_DVC_INFO,1)
    private const uint NV_DVC_INFO_VER = 16u | (1u << 16);  // = 65552

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct NV_DISPLAY_DVC_INFO
    {
        public uint version;
        public int  currentLevel;
        public int  minLevel;
        public int  maxLevel;
    }

    // ── Delegates ─────────────────────────────────────────────────────────────
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr Del_QueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_Initialize();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_EnumDisplay(uint index, out IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_GetAssocHandle(
        [MarshalAs(UnmanagedType.LPStr)] string displayName, out IntPtr handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_GetDisplayName(IntPtr handle, IntPtr nameBuf);

    // NvAPI_GetAssociatedDisplayOutputId(NvDisplayHandle, NvU32* pOutputId)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_GetOutputId(IntPtr hDisp, out uint outputId);

    // NvAPI_GetDVCInfo(NvDisplayHandle, NvU32 outputId, NV_DISPLAY_DVC_INFO*)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_GetDVCInfo(IntPtr hDisp, uint outputId, ref NV_DISPLAY_DVC_INFO info);

    // NvAPI_SetDVCLevel(NvDisplayHandle, NvU32 outputId, NvS32 level)
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Del_SetDVCLevel(IntPtr hDisp, uint outputId, int level);

    // ── kernel32 P/Invoke ─────────────────────────────────────────────────────
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryW(string lpFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    // ── State ─────────────────────────────────────────────────────────────────
    private static readonly object   Gate = new();
    private static bool              _initialized;
    private static bool              _available;
    private static string            _lastError = "Not initialized";

    private static Del_QueryInterface? _queryInterface;
    private static Del_EnumDisplay?    _enumDisplay;
    private static Del_GetAssocHandle? _getAssocHandle;
    private static Del_GetDisplayName? _getDisplayName;
    private static Del_GetOutputId?    _getOutputId;
    private static Del_GetDVCInfo?     _getDVC;
    private static Del_SetDVCLevel?    _setDVC;

    /// <summary>A resolved NvAPI display plus the DVC info read from it.</summary>
    private readonly record struct DvcTarget(IntPtr Handle, uint OutputId, NV_DISPLAY_DVC_INFO Info);

    // ── Public API ────────────────────────────────────────────────────────────

    public static bool IsAvailable
    {
        get
        {
            lock (Gate)
            {
                if (!_initialized) { _available = Load(); _initialized = true; }
                return _available;
            }
        }
    }

    public static string LastError => _lastError;

    /// <summary>True when the NVIDIA driver controls the given GDI monitor (e.g. "\\.\DISPLAY2").</summary>
    public static bool SupportsMonitor(string? deviceName)
    {
        if (!IsAvailable) return false;
        lock (Gate) return TryOpenTarget(deviceName, out _);
    }

    public static bool SetVibrance(string? deviceName, int percent)
    {
        if (!IsAvailable) return false;
        percent = Math.Clamp(percent, 0, 100);

        lock (Gate)
        {
            if (!TryOpenTarget(deviceName, out DvcTarget t)) return false;

            int targetLevel = t.Info.minLevel + (int)Math.Round((t.Info.maxLevel - t.Info.minLevel) * (percent / 100.0));
            int rc = _setDVC!(t.Handle, t.OutputId, targetLevel);
            if (rc != NVAPI_OK) { _lastError = $"SetDVCLevel returned {rc} (level={targetLevel}, monitor={deviceName})"; return false; }

            _lastError = $"OK monitor={deviceName ?? "<first>"} level={targetLevel} (range {t.Info.minLevel}..{t.Info.maxLevel})";
            return true;
        }
    }

    public static bool RestoreToLevel(string? deviceName, int rawLevel)
    {
        if (!IsAvailable) return false;

        lock (Gate)
        {
            if (!TryOpenTarget(deviceName, out DvcTarget t)) return false;
            int clamped = Math.Clamp(rawLevel, t.Info.minLevel, t.Info.maxLevel);
            int rc = _setDVC!(t.Handle, t.OutputId, clamped);
            if (rc != NVAPI_OK) { _lastError = $"SetDVCLevel returned {rc} (restore level={clamped}, monitor={deviceName})"; return false; }
            return true;
        }
    }

    public static int GetCurrentLevel(string? deviceName)
    {
        if (!IsAvailable) return int.MinValue;
        lock (Gate) return TryOpenTarget(deviceName, out DvcTarget t) ? t.Info.currentLevel : int.MinValue;
    }

    public static int GetCurrentPercent(string? deviceName)
    {
        if (!IsAvailable) return int.MinValue;

        lock (Gate)
        {
            if (!TryOpenTarget(deviceName, out DvcTarget t)) return int.MinValue;

            int range = t.Info.maxLevel - t.Info.minLevel;
            if (range <= 0) return 0;

            double percent = (t.Info.currentLevel - t.Info.minLevel) * 100.0 / range;
            return (int)Math.Round(Math.Clamp(percent, 0.0, 100.0));
        }
    }

    // ── Loader ────────────────────────────────────────────────────────────────

    private static bool Load()
    {
        try
        {
            IntPtr lib = LoadLibraryW("nvapi64.dll");
            if (lib == IntPtr.Zero)
            {
                string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
                lib = LoadLibraryW(System.IO.Path.Combine(sys32, "nvapi64.dll"));
            }
            if (lib == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                _lastError = $"LoadLibrary(nvapi64.dll) failed, Win32 error {err}";
                return false;
            }

            IntPtr qiPtr = GetProcAddress(lib, "nvapi_QueryInterface");
            if (qiPtr == IntPtr.Zero)
            {
                _lastError = "nvapi_QueryInterface export not found";
                return false;
            }
            _queryInterface = Marshal.GetDelegateForFunctionPointer<Del_QueryInterface>(qiPtr);

            // NvAPI_Initialize
            IntPtr initPtr = _queryInterface(FID_Initialize);
            if (initPtr == IntPtr.Zero) { _lastError = "NvAPI_Initialize: null pointer"; return false; }
            int initRc = Marshal.GetDelegateForFunctionPointer<Del_Initialize>(initPtr)();
            if (initRc != NVAPI_OK) { _lastError = $"NvAPI_Initialize returned {initRc}"; return false; }

            // Resolve functions (same FIDs as vibranceGUI)
            _getAssocHandle = GetFn<Del_GetAssocHandle>(FID_GetAssociatedNvidiaDisplayHandle);
            _enumDisplay    = GetFn<Del_EnumDisplay>(FID_EnumNvidiaDisplayHandle);
            _getDisplayName = GetFn<Del_GetDisplayName>(FID_GetAssociatedNvidiaDisplayName);
            _getOutputId    = GetFn<Del_GetOutputId>(FID_GetAssociatedDisplayOutputId);
            _getDVC         = GetFn<Del_GetDVCInfo>(FID_GetDVCInfo);
            _setDVC         = GetFn<Del_SetDVCLevel>(FID_SetDVCLevel);

            if (_getDVC is null) { _lastError = "NvAPI_GetDVCInfo (0x4085DE45): null pointer"; return false; }
            if (_setDVC is null) { _lastError = "NvAPI_SetDVCLevel (0x172409B4): null pointer"; return false; }

            _lastError = "OK";
            return true;
        }
        catch (Exception ex)
        {
            _lastError = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static T? GetFn<T>(uint id) where T : Delegate
    {
        try
        {
            IntPtr p = _queryInterface!(id);
            return p != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;
        }
        catch { return null; }
    }

    // ── Target lookup ─────────────────────────────────────────────────────────

    /// <summary>
    /// Resolves the monitor and reads its DVC info. The output id reported by the driver for
    /// that display is tried first, then 0 (what vibranceGUI uses) as a compatibility fallback.
    /// </summary>
    private static bool TryOpenTarget(string? deviceName, out DvcTarget target)
    {
        target = default;

        IntPtr handle = GetDisplayHandle(deviceName);
        if (handle == IntPtr.Zero)
        {
            _lastError = string.IsNullOrWhiteSpace(deviceName)
                ? "No NVIDIA display found"
                : $"Monitor {deviceName} is not driven by the NVIDIA GPU (no NvAPI display handle)";
            return false;
        }

        var candidates = new List<uint>(2);
        if (_getOutputId is not null
            && _getOutputId(handle, out uint outputId) == NVAPI_OK
            && outputId != 0)
        {
            candidates.Add(outputId);
        }
        candidates.Add(0u);

        int lastRc = 0;
        foreach (uint id in candidates)
        {
            var info = new NV_DISPLAY_DVC_INFO { version = NV_DVC_INFO_VER };
            lastRc = _getDVC!(handle, id, ref info);
            if (lastRc == NVAPI_OK)
            {
                target = new DvcTarget(handle, id, info);
                return true;
            }
        }

        _lastError = $"GetDVCInfo returned {lastRc} (monitor={deviceName ?? "<first>"})";
        return false;
    }

    /// <summary>
    /// Finds the NvAPI display handle for a GDI device name. With a device name the match
    /// must be exact: there is deliberately no "use the first display" fallback.
    /// Without a device name the first NVIDIA display is returned.
    /// </summary>
    private static IntPtr GetDisplayHandle(string? deviceName)
    {
        bool hasTarget = !string.IsNullOrWhiteSpace(deviceName);

        // Fast path: GDI name → NvAPI handle ("\\.\DISPLAY1" etc.)
        if (hasTarget && _getAssocHandle is not null)
        {
            int rc = _getAssocHandle(deviceName!, out IntPtr h);
            if (rc == NVAPI_OK && h != IntPtr.Zero) return h;
        }

        if (_enumDisplay is null) return IntPtr.Zero;

        string? shortTarget = hasTarget ? ShortenDisplayName(deviceName!) : null;

        for (uint i = 0; i < 64; i++)
        {
            if (_enumDisplay(i, out IntPtr h) != NVAPI_OK || h == IntPtr.Zero) break;
            if (shortTarget is null) return h;

            if (_getDisplayName is null) continue;

            IntPtr buf = Marshal.AllocHGlobal(64);
            try
            {
                if (_getDisplayName(h, buf) == NVAPI_OK
                    && ShortenDisplayName(Marshal.PtrToStringAnsi(buf) ?? string.Empty) == shortTarget)
                {
                    return h;
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        return IntPtr.Zero;
    }

    private static string ShortenDisplayName(string name)
        => name.TrimStart('\\').Replace("\\", "").Replace(".", "").ToUpperInvariant();
}
