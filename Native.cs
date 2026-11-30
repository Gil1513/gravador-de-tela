using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace GravadorTela;

/// <summary>Chamadas nativas do Windows (monitores, janelas, interop Direct3D/WinRT).</summary>
internal static class Native
{
    // ---------- Monitores / janelas ----------
    public const uint MONITOR_DEFAULTTONULL = 0;
    public const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
    /// <summary>Há um programa em tela cheia, jogo ou apresentação na frente? (aí não mostramos avisos nem roubamos o foco)</summary>
    public static bool FullScreenBusy()
    {
        try { return SHQueryUserNotificationState(out int st) == 0 && st is 2 or 3 or 4; } catch { return false; }
    }

    [DllImport("user32.dll")] public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);
    [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
    /// <summary>Faz a janela não aparecer em gravações/capturas (WDA_EXCLUDEFROMCAPTURE). GRAVADOR_NO_HIDE=1 desliga (testes).</summary>
    public static bool HideFromCapture(IntPtr hwnd) =>
        Environment.GetEnvironmentVariable("GRAVADOR_NO_HIDE") == "1" || SetWindowDisplayAffinity(hwnd, 0x11);

    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public record WindowInfo(IntPtr Hwnd, uint Pid, string Title, string ProcessName);

    /// <summary>
    /// Lista as janelas visíveis (não minimizadas, não ocultas) e opcionalmente só as que estão no monitor indicado.
    /// Janelas de apps UWP (ApplicationFrameHost) são resolvidas para o processo real do app.
    /// </summary>
    public static List<WindowInfo> GetVisibleWindows(IntPtr monitorFilter)
    {
        var list = new List<WindowInfo>();
        uint self = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            if (DwmGetWindowAttribute(h, 14 /*DWMWA_CLOAKED*/, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (monitorFilter != IntPtr.Zero && MonitorFromWindow(h, MONITOR_DEFAULTTONULL) != monitorFilter) return true;

            GetWindowThreadProcessId(h, out uint pid);
            string procName = GetProcessName(pid);

            // Apps UWP: a janela pertence ao ApplicationFrameHost, o som vem do processo filho real.
            if (procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                uint realPid = 0;
                EnumChildWindows(h, (c, _) =>
                {
                    GetWindowThreadProcessId(c, out uint cp);
                    if (cp != pid) { realPid = cp; return false; }
                    return true;
                }, IntPtr.Zero);
                if (realPid != 0) { pid = realPid; procName = GetProcessName(pid); }
            }

            if (pid == self) return true;
            var sb = new StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            list.Add(new WindowInfo(h, pid, sb.ToString(), procName));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    // ---------- Árvore de processos (para achar o "serviço de áudio" filho de navegadores) ----------
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>Mapa processo → processo pai.</summary>
    public static Dictionary<uint, uint> ParentMap()
    {
        var map = new Dictionary<uint, uint>();
        var snap = CreateToolhelp32Snapshot(2 /*TH32CS_SNAPPROCESS*/, 0);
        if (snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref e))
                do map[e.th32ProcessID] = e.th32ParentProcessID; while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    /// <summary>true se <paramref name="pid"/> é o próprio <paramref name="root"/> ou um descendente dele.</summary>
    public static bool IsInTree(uint pid, uint root, Dictionary<uint, uint> parents)
    {
        for (int i = 0; i < 32 && pid != 0; i++)
        {
            if (pid == root) return true;
            if (!parents.TryGetValue(pid, out var parent) || parent == pid) return false;
            pid = parent;
        }
        return false;
    }

    public static string GetProcessName(uint pid)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return "pid " + pid; }
    }

    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);

    /// <summary>Processo "real" de uma janela (resolve apps UWP hospedados no ApplicationFrameHost).</summary>
    public static uint WindowProcess(IntPtr hwnd)
    {
        var w = GetVisibleWindows(IntPtr.Zero).FirstOrDefault(x => x.Hwnd == hwnd);
        if (w != null) return w.Pid;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }

    public static IntPtr MonitorHandleFor(Screen s)
    {
        var c = new POINT { X = s.Bounds.Left + s.Bounds.Width / 2, Y = s.Bounds.Top + s.Bounds.Height / 2 };
        return MonitorFromPoint(c, MONITOR_DEFAULTTONEAREST);
    }

    // ---------- Interop WinRT / Direct3D ----------
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IDirect3DDxgiInterfaceAccess
    {
        IntPtr GetInterface([In] ref Guid iid);
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string src, int len, out IntPtr hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgiSurface, out IntPtr graphicsSurface);

    private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    public static readonly Guid IID_ID3D11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr hmon) => CreateItem(hmon, monitor: true);
    public static GraphicsCaptureItem CreateItemForWindow(IntPtr hwnd) => CreateItem(hwnd, monitor: false);

    private static GraphicsCaptureItem CreateItem(IntPtr handle, bool monitor)
    {
        const string cls = "Windows.Graphics.Capture.GraphicsCaptureItem";
        Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out var hs));
        try
        {
            var iid = typeof(IGraphicsCaptureItemInterop).GUID;
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(hs, ref iid, out var factoryPtr));
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factoryPtr);
            Marshal.Release(factoryPtr);
            var itemIid = IID_IGraphicsCaptureItem;
            var itemPtr = monitor ? interop.CreateForMonitor(handle, ref itemIid) : interop.CreateForWindow(handle, ref itemIid);
            var item = GraphicsCaptureItem.FromAbi(itemPtr);
            Marshal.Release(itemPtr);
            return item;
        }
        finally { WindowsDeleteString(hs); }
    }

    public static IDirect3DDevice CreateWinRTDevice(Vortice.DXGI.IDXGIDevice dxgiDevice)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out var ptr));
        var dev = MarshalInterface<IDirect3DDevice>.FromAbi(ptr);
        Marshal.Release(ptr);
        return dev;
    }

    public static IDirect3DSurface CreateWinRTSurface(Vortice.DXGI.IDXGISurface surface)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(surface.NativePointer, out var ptr));
        var s = MarshalInterface<IDirect3DSurface>.FromAbi(ptr);
        Marshal.Release(ptr);
        return s;
    }

    public static IntPtr GetTexturePointer(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        var iid = IID_ID3D11Texture2D;
        return access.GetInterface(ref iid);
    }
}
