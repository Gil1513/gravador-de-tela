using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace GravadorTela;

/// <summary>
/// Redireciona a saída de áudio de um processo para outro dispositivo (o mesmo recurso de
/// Configurações → Sistema → Som → Mixer de volume → "Dispositivo de saída" por app).
/// Usado no "modo silencioso": o app gravado toca num cabo de áudio virtual, que você não escuta,
/// e o gravador captura desse dispositivo. Ao parar, a saída original do app é restaurada.
/// Usa a interface interna do Windows (a mesma do EarTrumpet); Windows 10 21H2+ / Windows 11.
/// </summary>
internal static class AudioRouter
{
    [ComImport, Guid("ab3d4648-e242-459f-b02f-541c70306324"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioPolicyConfigFactory
    {
        // IInspectable
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        // métodos não usados (a ordem importa)
        void add_CtxVolumeChange(); void remove_CtxVolumeChanged();
        void add_RingerVibrateStateChanged(); void remove_RingerVibrateStateChange();
        void SetVolumeGroupGainForId(); void GetVolumeGroupGainForId();
        void GetActiveVolumeGroupForEndpointId(); void GetVolumeGroupsForEndpoint();
        void GetCurrentVolumeContext(); void SetVolumeGroupMuteForId(); void GetVolumeGroupMuteForId();
        void SetRingerVibrateState(); void GetRingerVibrateState();
        void SetPreferredChatApplication(); void ResetPreferredChatApplication(); void GetPreferredChatApplication();
        void GetCurrentChatApplications(); void add_ChatContextChanged(); void remove_ChatContextChanged();
        [PreserveSig] int SetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, IntPtr deviceId);
        [PreserveSig] int GetPersistedDefaultAudioEndpoint(uint processId, int flow, int role, out IntPtr deviceId);
        [PreserveSig] int ClearAllPersistedApplicationDefaultEndpoints();
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, int len, out IntPtr h);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr h);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr h, out uint len);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr classId, ref Guid iid, out IntPtr factory);

    private const string RenderSuffix = "#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    private const string MmDevPrefix = @"\\?\SWD#MMDEVAPI#";

    private static IAudioPolicyConfigFactory? _factory;
    private static IAudioPolicyConfigFactory Factory
    {
        get
        {
            if (_factory != null) return _factory;
            const string cls = "Windows.Media.Internal.AudioPolicyConfig";
            Marshal.ThrowExceptionForHR(WindowsCreateString(cls, cls.Length, out var hs));
            try
            {
                var iid = typeof(IAudioPolicyConfigFactory).GUID;
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(hs, ref iid, out var ptr));
                _factory = (IAudioPolicyConfigFactory)Marshal.GetObjectForIUnknown(ptr);
                Marshal.Release(ptr);
                return _factory;
            }
            finally { WindowsDeleteString(hs); }
        }
    }

    public static bool IsSupported
    {
        get { try { _ = Factory; return true; } catch { return false; } }
    }

    /// <summary>Lê a saída "persistida" do app (null = segue o padrão do Windows).</summary>
    public static string? GetProcessOutput(uint pid)
    {
        if (Factory.GetPersistedDefaultAudioEndpoint(pid, 0 /*eRender*/, 1 /*eMultimedia*/, out var h) != 0 || h == IntPtr.Zero) return null;
        try
        {
            var p = WindowsGetStringRawBuffer(h, out uint len);
            var s = Marshal.PtrToStringUni(p, (int)len);
            return string.IsNullOrEmpty(s) ? null : s;
        }
        finally { WindowsDeleteString(h); }
    }

    /// <summary>Define a saída do app. deviceId = id do MMDevice (ou null para voltar ao padrão).</summary>
    public static void SetProcessOutput(uint pid, string? deviceIdOrFull)
    {
        string full = deviceIdOrFull == null ? "" :
            deviceIdOrFull.StartsWith(MmDevPrefix) ? deviceIdOrFull : MmDevPrefix + deviceIdOrFull + RenderSuffix;
        IntPtr h = IntPtr.Zero;
        if (full.Length > 0) Marshal.ThrowExceptionForHR(WindowsCreateString(full, full.Length, out h));
        try
        {
            Marshal.ThrowExceptionForHR(Factory.SetPersistedDefaultAudioEndpoint(pid, 0, 0 /*eConsole*/, h));
            Marshal.ThrowExceptionForHR(Factory.SetPersistedDefaultAudioEndpoint(pid, 0, 1 /*eMultimedia*/, h));
        }
        finally { if (h != IntPtr.Zero) WindowsDeleteString(h); }
    }

    /// <summary>Processos que têm uma sessão de som aberta (em qualquer saída).</summary>
    public static HashSet<uint> SessionPids()
    {
        var set = new HashSet<uint>();
        var en = new MMDeviceEnumerator();
        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            try
            {
                var mgr = d.AudioSessionManager;
                mgr.RefreshSessions();
                var ss = mgr.Sessions;
                for (int i = 0; i < ss.Count; i++) { var p = ss[i].GetProcessID; if (p != 0) set.Add(p); }
            }
            catch { }
        }
        return set;
    }

    /// <summary>Saídas de áudio ativas. Os cabos virtuais (VB-CABLE, VoiceMeeter etc.) aparecem primeiro.</summary>
    public static List<(string Id, string Name, bool Virtual)> ListOutputs()
    {
        var en = new MMDeviceEnumerator();
        var list = new List<(string, string, bool)>();
        foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            var n = d.FriendlyName;
            bool v = n.Contains("CABLE", StringComparison.OrdinalIgnoreCase) || n.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase)
                     || n.Contains("Voicemeeter", StringComparison.OrdinalIgnoreCase) || n.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
            list.Add((d.ID, n, v));
        }
        return list.OrderByDescending(x => x.Item3).ToList();
    }
}

/// <summary>Mantém o registro dos apps redirecionados para poder restaurar tudo no final.</summary>
internal sealed class SilentRouting : IDisposable
{
    private readonly string _deviceId;
    private readonly Dictionary<uint, string?> _original = new();
    private readonly object _l = new();
    public event Action<string>? Log;
    public SilentRouting(string deviceId) => _deviceId = deviceId;

    // Arquivo de segurança: se o programa fechar de repente, a próxima abertura restaura o som dos apps.
    private static readonly string StateFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GravadorTela", "roteamento.txt");

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            if (_original.Count == 0) { File.Delete(StateFile); return; }
            File.WriteAllLines(StateFile, _original.Select(kv => $"{kv.Key}|{Native.GetProcessName(kv.Key)}|{kv.Value}"));
        }
        catch { }
    }

    /// <summary>Chamado ao abrir o programa: desfaz redirecionamentos que ficaram pendentes.</summary>
    public static void RecoverAfterCrash()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            foreach (var line in File.ReadAllLines(StateFile))
            {
                var parts = line.Split('|');
                if (parts.Length < 3) continue;
                string? orig = parts[2].Length == 0 ? null : parts[2];
                var procs = System.Diagnostics.Process.GetProcessesByName(parts[1]);
                foreach (var p in procs) { try { AudioRouter.SetProcessOutput((uint)p.Id, orig); } catch { } p.Dispose(); }
            }
            File.Delete(StateFile);
        }
        catch { }
    }

    public void Route(uint pid, string label)
    {
        lock (_l)
        {
            if (_disposed || _original.ContainsKey(pid)) return;
            try
            {
                // A saída original é anotada uma única vez; se já estiver no cabo, a original é o padrão do Windows.
                if (!_firstOriginal.TryGetValue(pid, out var orig))
                {
                    orig = AudioRouter.GetProcessOutput(pid);
                    if (orig != null && orig.Contains(_deviceId, StringComparison.OrdinalIgnoreCase)) orig = null;
                    _firstOriginal[pid] = orig;
                }
                _original[pid] = orig;
                AudioRouter.SetProcessOutput(pid, _deviceId);
                Save();
                Log?.Invoke($"Som de {label} (pid {pid}) enviado só para a gravação");
            }
            catch (Exception ex) { _original.Remove(pid); _failed.Add(pid); Log?.Invoke($"Não consegui silenciar {label}: {ex.Message}"); }
        }
    }

    public void Restore(uint pid)
    {
        lock (_l)
        {
            if (!_original.Remove(pid, out var orig)) return;
            try { AudioRouter.SetProcessOutput(pid, orig); } catch { }
            Save();
        }
    }

    private readonly HashSet<uint> _failed = new();
    private readonly Dictionary<uint, string?> _firstOriginal = new();

    /// <summary>
    /// Redireciona todos os processos com sessão de som que pertencem aos apps indicados (o app e os
    /// processos filhos dele — ex.: o "serviço de áudio" do Chrome). Restaura os que não pertencem mais.
    /// Chamado a cada segundo, para pegar também sons que começam no meio da gravação.
    /// </summary>
    public void Sync(IReadOnlyCollection<(uint Pid, string Label)> apps)
    {
        var parents = Native.ParentMap();
        var sessions = AudioRouter.SessionPids();
        var wanted = new Dictionary<uint, string>();
        // Processos já redirecionados continuam valendo enquanto existirem e pertencerem ao app,
        // mesmo que a sessão de som some por um instante (acontece justamente ao trocar de saída).
        List<uint> routed; lock (_l) routed = _original.Keys.ToList();
        foreach (var r in routed.Where(parents.ContainsKey))
            foreach (var a in apps)
                if (Native.IsInTree(r, a.Pid, parents)) { wanted[r] = a.Label; break; }
        foreach (var s in sessions)
        {
            if (s == (uint)Environment.ProcessId) continue;
            foreach (var a in apps)
                if (Native.IsInTree(s, a.Pid, parents)) { wanted[s] = a.Label; break; }
        }
        KeepOnly(wanted.Keys.ToHashSet());
        foreach (var (pid, label) in wanted)
        {
            bool skip; lock (_l) skip = _failed.Contains(pid);
            if (!skip) Route(pid, label);
        }
    }

    public void KeepOnly(ISet<uint> pids)
    {
        List<uint> gone; lock (_l) gone = _original.Keys.Where(p => !pids.Contains(p)).ToList();
        foreach (var p in gone) Restore(p);
    }

    private volatile bool _disposed;

    public void Dispose()
    {
        // Depois de parar, nenhum redirecionamento novo pode acontecer (o timer pode estar no meio de um ciclo).
        List<uint> all; lock (_l) { _disposed = true; all = _original.Keys.ToList(); }
        foreach (var p in all) Restore(p);
    }
}
