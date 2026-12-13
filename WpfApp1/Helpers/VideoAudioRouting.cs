using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using NAudio.CoreAudioApi;
using GoPresenter.Repositories;
namespace GoPresenter.Helpers;

public sealed record VideoAudioDevice(string Id,string Name,string DirectSoundId)
{ public override string ToString()=>Name; }

/// <summary>Named VLC output plus Windows per-process policy for our own WebView video processes.</summary>
public static class VideoAudioRouting
{
    private static bool _loaded;
    private static bool _explicitSelection;
    private static bool _shuttingDown;
    private static readonly DispatcherTimer AvailabilityTimer = new() { Interval=TimeSpan.FromSeconds(1) };
    private static bool _available=true;
    public static event Action<bool>? AvailabilityChanged;
    public static event Action? BrowserRouteChanged;
    public static bool BrowserReady => Selected.Id.Length==0 || Applied.Count>0;
    public static bool IsAvailable()
    {
        if(Selected.Id.Length==0) return true;
        try { using var enumerator=new MMDeviceEnumerator(); using var device=enumerator.GetDevice(Selected.Id); return device.State==DeviceState.Active; } catch { return false; }
    }
    private static CoreWebView2Environment? _environment;
    private static readonly Dictionary<(uint,int),string?> Previous = new();
    private static readonly HashSet<uint> Applied = new();
    public static VideoAudioDevice Selected { get; private set; } = new("","Follow Windows default","");
    public static string Status { get; private set; } = "Video audio: Windows default";
    public static event Action? Changed;
    public static IReadOnlyList<VideoAudioDevice> Enumerate()
    {
        var devices=new List<VideoAudioDevice>{new("","Follow Windows default","")};
        using var enumerator=new MMDeviceEnumerator();
        foreach(var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
        {
            using(device) {
                string guid=device.Properties[PropertyKeys.PKEY_AudioEndpoint_GUID].Value?.ToString()??"";
                devices.Add(new(device.ID,device.FriendlyName,guid));
            }
        }
        return devices;
    }
    public static void Load()
    {
        if(_loaded) return; _loaded=true;
        try { Selected=new(SettingsRepository.GetValue("VideoOutputId")??"",SettingsRepository.GetValue("VideoOutputName")??"Follow Windows default",SettingsRepository.GetValue("VideoOutputDirectSoundId")??""); } catch { }
        AvailabilityTimer.Tick+=(_,_)=> { bool available=IsAvailable(); if(available!=_available) { _available=available; if(!available) Status="Video output disconnected — playback paused"; AvailabilityChanged?.Invoke(available); } if(available) UpdateBrowserProcesses(); }; AvailabilityTimer.Start();
    }
    public static void Select(VideoAudioDevice device)
    {
        if(device.Id.Length>0 && !Enumerate().Any(d=>d.Id==device.Id)) throw new InvalidOperationException("That audio output is disconnected.");
        if(device.Id.Length>0 && !Guid.TryParse(device.DirectSoundId,out _)) throw new InvalidOperationException("This device does not expose a compatible video audio endpoint.");
        Selected=device; _explicitSelection=true; Applied.Clear(); BrowserRouteChanged?.Invoke(); UpdateBrowserProcesses();
        SettingsRepository.SetValue("VideoOutputId",device.Id); SettingsRepository.SetValue("VideoOutputName",device.Name); SettingsRepository.SetValue("VideoOutputDirectSoundId",device.DirectSoundId);
        Changed?.Invoke();
    }
    internal static void Attach(CoreWebView2 view)
    {
        Load();
        if(_environment==null) { _environment=view.Environment; _environment.ProcessInfosChanged+=(_,_)=>UpdateBrowserProcesses(); }
        UpdateBrowserProcesses();
    }
    internal static void UseForProbe(VideoAudioDevice device) { Load(); Selected=device; _explicitSelection=true; Applied.Clear(); }
    internal static async Task PrepareBrowserAsync(CoreWebView2 view)
    {
        if(Selected.Id.Length==0 || BrowserReady) return;
        if(!IsAvailable()) throw new InvalidOperationException("The selected video output is disconnected.");
        // Register the browser audio service before starting the real video. The signal is
        // below 24-bit output resolution; exact digital zero is optimized away by Chromium.
        var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ready(object? _,CoreWebView2NavigationCompletedEventArgs e)=>loaded.TrySetResult();
        view.NavigationCompleted+=Ready;
        try {
            view.IsMuted=false;
            view.NavigateToString("<html><body style='background:black'><script>window.ctx=new AudioContext();let o=ctx.createOscillator(),g=ctx.createGain();g.gain.value=1e-8;o.connect(g);g.connect(ctx.destination);o.start();ctx.resume();</script></body></html>");
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var watch=System.Diagnostics.Stopwatch.StartNew();
            while(!BrowserReady && watch.Elapsed.TotalSeconds<8) { UpdateBrowserProcesses(); await Task.Delay(100); }
            if(!BrowserReady) throw new InvalidOperationException(Status);
            await view.ExecuteScriptAsync("window.ctx && window.ctx.close();");
        }
        finally { view.NavigationCompleted-=Ready; view.IsMuted=true; }
    }
    private static void UpdateBrowserProcesses()
    {
        if(_shuttingDown) return;
        if(_environment==null || (Selected.Id.Length==0 && !_explicitSelection)) { Status="Video audio: " + Selected.Name; return; }
        try {
            var owned=_environment.GetProcessInfos().Select(info=>(uint)info.ProcessId).ToHashSet();
            Applied.IntersectWith(owned);
            var audioProcesses=new HashSet<uint>();
            using(var enumerator=new MMDeviceEnumerator())
                foreach(var device in enumerator.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active)) using(device) {
                    var sessions=device.AudioSessionManager.Sessions;
                    for(int index=0;index<sessions.Count;index++) using(var session=sessions[index]) if(owned.Contains(session.GetProcessID)) audioProcesses.Add(session.GetProcessID);
                }
            bool wasReady=BrowserReady;
            foreach(uint pid in audioProcesses)
            {
                if(Applied.Contains(pid)) continue;
                foreach(int role in new[]{0,1}) {
                    if(!Previous.ContainsKey((pid,role))) Previous[(pid,role)]=ProcessAudioPolicy.Get(pid,role);
                    ProcessAudioPolicy.Set(pid,role,Selected.Id);
                }
                if(Selected.Id.Length>0 && ProcessAudioPolicy.Get(pid,1)?.Contains(Selected.Id,StringComparison.OrdinalIgnoreCase)!=true)
                    throw new InvalidOperationException("Windows did not confirm the selected video audio output.");
                Applied.Add(pid);
            }
            Status=BrowserReady ? "Video audio: " + Selected.Name : "Video audio queued: " + Selected.Name + " (waiting for video audio session)";
            if(wasReady!=BrowserReady) BrowserRouteChanged?.Invoke();
        } catch(Exception ex) { Status="Video output could not be applied: " + ex.Message; AppLog.Write("video-audio",Status,ex); }
    }
    public static void RestoreProcessPolicies()
    {
        _shuttingDown=true; AvailabilityTimer.Stop();
        foreach(var previous in Previous) try { ProcessAudioPolicy.Set(previous.Key.Item1,previous.Key.Item2,previous.Value??""); } catch { }
        Previous.Clear(); Applied.Clear();
    }
}

/// <summary>Windows audio policy ABI. Never modifies the system default or clears other applications' preferences.</summary>
internal static class ProcessAudioPolicy
{
    private const string Prefix=@"\\?\SWD#MMDEVAPI#", Suffix="#{e6327cad-dcec-4949-ae8a-991e976a79d2}";
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetEndpoint(IntPtr self,uint pid,int flow,int role,IntPtr endpoint);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetEndpoint(IntPtr self,uint pid,int flow,int role,out IntPtr endpoint);
    private static IntPtr Factory()
    {
        IntPtr name=HString("Windows.Media.Internal.AudioPolicyConfig");
        try {
            int error=0;
            foreach(string id in new[]{"ab3d4648-e242-459f-b02f-541c70306324","2a59116d-6c4f-45e0-a74f-707e3fef9258"}) { Guid iid=new(id); error=RoGetActivationFactory(name,ref iid,out var result); if(error>=0) return result; }
            Marshal.ThrowExceptionForHR(error); throw new InvalidOperationException("Windows video audio routing is unavailable.");
        } finally { WindowsDeleteString(name); }
    }
    private static IntPtr HString(string value) { Marshal.ThrowExceptionForHR(WindowsCreateString(value,value.Length,out var result)); return result; }
    internal static void Set(uint pid,int role,string endpoint)
    {
        IntPtr factory=Factory(), name=endpoint.Length==0?IntPtr.Zero:HString(endpoint.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase)?endpoint:Prefix+endpoint+Suffix);
        try { var call=Marshal.GetDelegateForFunctionPointer<SetEndpoint>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory),25*IntPtr.Size)); Marshal.ThrowExceptionForHR(call(factory,pid,0,role,name)); }
        finally { WindowsDeleteString(name); Marshal.Release(factory); }
    }
    internal static string? Get(uint pid,int role)
    {
        IntPtr factory=Factory(), name=IntPtr.Zero;
        try { var call=Marshal.GetDelegateForFunctionPointer<GetEndpoint>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory),26*IntPtr.Size)); int result=call(factory,pid,0,role,out name); if(result==unchecked((int)0x80070057) || result==unchecked((int)0x80070490)) return null; Marshal.ThrowExceptionForHR(result); return name==IntPtr.Zero?null:Marshal.PtrToStringUni(WindowsGetStringRawBuffer(name,out _)); }
        finally { WindowsDeleteString(name); Marshal.Release(factory); }
    }
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr name,ref Guid iid,out IntPtr factory);
    [DllImport("combase.dll",CharSet=CharSet.Unicode)] private static extern int WindowsCreateString(string source,int length,out IntPtr value);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr value,out uint length);
}
