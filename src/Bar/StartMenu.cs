using System;
using System.Runtime.InteropServices;

namespace TaskWall;

/// <summary>
/// The Windows Start menu opened on a given monitor, as the Start button of a taskbar on that monitor opens it: the shell's
/// launcher service (undocumented, the same one RetroBar and ExplorerPatcher use) connected to the monitor, then shown "from the
/// Start button". The Win key alone opens Start where Windows decides (the main monitor, with its taskbars hidden). Windows
/// lays the menu out on that monitor itself, at its DPI.
/// </summary>
static class StartMenu
{
    [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? obj);
    }

    [ComImport, Guid("880b26f8-9197-43d0-8045-8702d0d72000"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImmersiveMonitor { } // only handed back to the shell

    [ComImport, Guid("4d4c1e64-e410-4faa-bafa-59ca069bfec2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImmersiveMonitorManager
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetConnectedCount(out uint count);
        [PreserveSig] int GetAt(uint index, out IImmersiveMonitor? monitor);
        [PreserveSig] int GetFromHandle(IntPtr hmonitor, out IImmersiveMonitor? monitor);
    }

    /// <summary>Windows 10 1607 and later, Windows 11 included (only the methods up to the one needed, in their order).</summary>
    [ComImport, Guid("d8d60399-a0f1-f987-5551-321fd1b49864"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IImmersiveLauncher
    {
        [PreserveSig] int ShowStartView(int method, int flags);
        [PreserveSig] int Dismiss(int method);
        [PreserveSig] int Dismiss2(int method);
        [PreserveSig] int DismissSynchronouslyWithoutTransition();
        [PreserveSig] int IsVisible([MarshalAs(UnmanagedType.Bool)] out bool visible);
        [PreserveSig] int OnStartButtonPressed(int showMethod, int dismissMethod);
        [PreserveSig] int SetForeground();
        [PreserveSig] int ConnectToMonitor(IImmersiveMonitor monitor);
    }

    static readonly Guid CLSID_ImmersiveShell = new("c2f03a33-21f5-47fa-b4bb-156362a2f239");
    static readonly Guid SID_ImmersiveLauncher = new("6f86e01c-c649-4d61-be23-f1322ddeca9d");
    static readonly Guid SID_ImmersiveMonitorManager = new("47094e3a-0cf2-430f-806f-cf9e4f0f12dd");
    const int ILSM_STARTBUTTON = 0xB, ILSF_IGNORE_SET_FOREGROUND_ERROR = 0x4;

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);

    static T? Service<T>(IServiceProvider shell, Guid service) where T : class
    {
        var iid = typeof(T).GUID;
        return shell.QueryService(ref service, ref iid, out var obj) == 0 ? obj as T : null;
    }

    static int _busy;

    /// <summary>
    /// <see cref="ShowOn"/> on a thread of its own (the calls go to Explorer and wait for it): true shown, false refused (the
    /// caller presses the Win key), null when Explorer hasn't answered within 2 s or a call is still under way – then nothing.
    /// </summary>
    public static async System.Threading.Tasks.Task<bool?> ShowOnAsync(IntPtr hmonitor)
    {
        if (System.Threading.Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return null; // a hung call: not a second one
        var done = new System.Threading.Tasks.TaskCompletionSource<bool>();
        var t = new System.Threading.Thread(() =>
        {
            try { done.TrySetResult(ShowOn(hmonitor)); }
            finally { System.Threading.Interlocked.Exchange(ref _busy, 0); }
        }) { IsBackground = true, Name = "TaskWall start menu" };
        t.SetApartmentState(System.Threading.ApartmentState.MTA);
        t.Start();
        var first = await System.Threading.Tasks.Task.WhenAny(done.Task, System.Threading.Tasks.Task.Delay(2000));
        if (first == done.Task) return done.Task.Result;
        Log.Error("start: Explorer's launcher hasn't answered for 2 s – left alone");
        return null;
    }

    /// <summary>Start opened on <paramref name="hmonitor"/>; false when the shell's service is not there or refused (the caller presses the Win key).</summary>
    static bool ShowOn(IntPtr hmonitor)
    {
        if (hmonitor == IntPtr.Zero || Environment.OSVersion.Version.Build < 14393) return false;
        try
        {
            var type = Type.GetTypeFromCLSID(CLSID_ImmersiveShell);
            if (type == null || Activator.CreateInstance(type) is not IServiceProvider shell) return false;
            var launcher = Service<IImmersiveLauncher>(shell, SID_ImmersiveLauncher);
            var monitors = Service<IImmersiveMonitorManager>(shell, SID_ImmersiveMonitorManager);
            if (launcher == null || monitors == null) { Log.Error("start: the shell's launcher not found – the Win key instead"); return false; }
            int hr = monitors.GetFromHandle(hmonitor, out var monitor);
            if (hr != 0 || monitor == null) { Log.Error($"start: no shell monitor for 0x{hmonitor:X} (0x{hr:X8}) – the Win key instead"); return false; }
            if ((hr = launcher.ConnectToMonitor(monitor)) != 0) { Log.Error($"start: ConnectToMonitor 0x{hr:X8} – the Win key instead"); return false; }
            // Explorer may bring Start to the front (the bar's click gave TaskWall the right to; it hands it on)
            Native.GetWindowThreadProcessId(Native.FindWindow("Progman", null), out var explorer);
            if (explorer != 0) AllowSetForegroundWindow(explorer);
            if ((hr = launcher.ShowStartView(ILSM_STARTBUTTON, ILSF_IGNORE_SET_FOREGROUND_ERROR)) != 0) { Log.Error($"start: ShowStartView 0x{hr:X8} – the Win key instead"); return false; }
            return true;
        }
        catch (Exception ex) { Log.Error("start on a monitor", ex); return false; }
    }
}
