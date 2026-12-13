using System.Windows;
using System.IO;
using System.Text;
using GoPresenter.Helpers;
using NAudio.CoreAudioApi;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--spotify-browser-check") return SpotifyBrowserProbe.Run(args[1]);
        if (args.Length == 2 && args[0] == "--spotify-lyrics-check") return SpotifyBrowserProbe.Run(args[1], checkWebsite: false);
        if (args.Length == 2 && args[0] == "--spotify-visible-check") return SpotifyBrowserProbe.Run(args[1], visible: true);
        if (args.Length == 2 && args[0] == "--console-ui") return ConsoleUiProbe.Run(args[1], true);
        if (args.Length == 2 && args[0] == "--console-layout-check") return ConsoleUiProbe.Run(args[1], false);
        if(args.Length==1 && args[0]=="--video-web-route-check")
        {
            var endpoints = GetVideoProbeEndpoints();
            if (endpoints.Length == 0)
            {
                Console.WriteLine("Skipped WebView audio routing probe: Windows has no named render endpoints.");
                return 0;
            }
            var app = new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            var browser=new Microsoft.Web.WebView2.Wpf.WebView2();
            var webProbeWindow=new Window { Content=browser,Width=100,Height=100,Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false,ShowInTaskbar=false };
            webProbeWindow.Loaded+=async (_,_)=> {
                int result=1;
                try {
                    var options=new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions { AdditionalBrowserArguments="--autoplay-policy=no-user-gesture-required" };
                    string data=Path.Combine(Path.GetTempPath(),"GoPresenter-web-route-"+Guid.NewGuid().ToString("N"));
                    var environment=await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null,data,options);
                    await browser.EnsureCoreWebView2Async(environment);
                    VideoAudioRouting.Attach(browser.CoreWebView2);
                    foreach (var endpoint in endpoints)
                    {
                        VideoAudioRouting.UseForProbe(endpoint);
                        try
                        {
                            await VideoAudioRouting.PrepareBrowserAsync(browser.CoreWebView2);
                            if (VideoAudioRouting.BrowserReady) break;
                        }
                        catch (InvalidOperationException exception)
                        {
                            Console.WriteLine($"WebView endpoint {endpoint.Name} rejected the route. {exception.Message}");
                        }
                    }
                    Console.WriteLine("WebView audio route ready="+VideoAudioRouting.BrowserReady+"; "+VideoAudioRouting.Status);
                    Console.WriteLine("AudioContext="+await browser.CoreWebView2.ExecuteScriptAsync("window.ctx?.state"));
                    foreach(var info in environment.GetProcessInfos()) Console.WriteLine($"Web process {info.ProcessId}: {info.Kind}");
                    using(var mm=new NAudio.CoreAudioApi.MMDeviceEnumerator()) foreach(var device in mm.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render,NAudio.CoreAudioApi.DeviceState.Active)) using(device) {
                        var sessions=device.AudioSessionManager.Sessions;
                        for(int i=0;i<sessions.Count;i++) using(var session=sessions[i]) Console.WriteLine($"Audio session pid={session.GetProcessID}; state={session.State}");
                    }
                    result=VideoAudioRouting.BrowserReady?0:1;
                } catch(Exception ex) {Console.WriteLine(ex);}
                finally {VideoAudioRouting.RestoreProcessPolicies();browser.Dispose();webProbeWindow.Close();app.Shutdown(result);}
            };
            return app.Run(webProbeWindow);
        }
        if(args.Length==1 && args[0]=="--video-policy-check")
        {
            var targets = GetVideoProbeEndpoints();
            if (targets.Length == 0 || !HasDefaultAudioEndpoint())
            {
                Console.WriteLine("Skipped Windows audio policy probe: requires default and named render endpoints.");
                return 0;
            }
            var app = new Application();
            using var audio = new NAudio.Wave.WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared,100);
            audio.Init(new NAudio.Wave.SilenceProvider(NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000,2))); audio.Volume=0; audio.Play();
            foreach(var device in VideoAudioRouting.Enumerate()) Console.WriteLine($"Video output: {device.Name}; endpoint={device.Id}; directsound={device.DirectSoundId}");
            uint pid=(uint)Environment.ProcessId;
            string? previous=ProcessAudioPolicy.Get(pid,1);
            Console.WriteLine("Read process output preference successfully: " + (previous??"default"));
            foreach (var target in targets)
            {
                var changed = false;
                try
                {
                    ProcessAudioPolicy.Set(pid, 1, target.Id);
                    changed = true;
                    string? applied = ProcessAudioPolicy.Get(pid, 1);
                    bool verified = applied?.Contains(target.Id, StringComparison.OrdinalIgnoreCase) == true;
                    Console.WriteLine($"Isolated process output {target.Name} verified: {verified}");
                    if (verified) return 0;
                }
                catch (ArgumentException exception)
                {
                    Console.WriteLine($"Windows rejected endpoint {target.Name}. {exception.Message}");
                }
                finally
                {
                    if (changed) ProcessAudioPolicy.Set(pid, 1, previous ?? "");
                }
            }
            return 1;
        }
        if (args.Length == 1 && args[0] == "--music-deck-close-check")
        {
            var openTime=System.Diagnostics.Stopwatch.StartNew();
            var closeApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var music = new MusicSession();
            bool nativeDeferred = !System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>().Any(m=>m.ModuleName.Equals("libvlc.dll",StringComparison.OrdinalIgnoreCase));
            var deck = new GoPresenter.Views.MusicDeckWindow(music, () => null, () => { }, read: _ => null, save: (_, _) => { })
            { WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false };
            deck.Loaded += (_, _) => deck.Dispatcher.BeginInvoke(new Action(() =>
            {
                Console.WriteLine($"Cold music session + deck: {openTime.Elapsed.TotalMilliseconds:F0} ms; native engine deferred={nativeDeferred}; icon assigned={deck.Icon!=null}");
                bool lazy = closeApp.Windows.Count == 1;
                var tabs = ((System.Windows.Controls.Grid)deck.Content).Children.OfType<System.Windows.Controls.TabControl>().Single();
                tabs.SelectedIndex = 1;
                bool outputLoaded = closeApp.Windows.Count == 2;
                deck.Close();
                bool closed = closeApp.Windows.Count == 0;
                music.Volume = 35;
                Console.WriteLine($"Music deck close: lazy output={lazy}; output loaded={outputLoaded}; windows remaining={closeApp.Windows.Count}; music session level={music.Volume}%.");
                closeApp.Shutdown(nativeDeferred && deck.Icon!=null && lazy && outputLoaded && closed && music.Volume == 35 ? 0 : 1);
            }));
            return closeApp.Run(deck);
        }
        if (args.Length == 1 && args[0] == "--audio-devices")
        {
            foreach (var device in MusicAudioDevices.Enumerate()) Console.WriteLine($"{device.Name}: {device.Id}");
            return 0;
        }
        if (args.Length == 1 && args[0] == "--music-audio-ui")
        {
            var audioApp = new Application();
            AppIdentity.Initialize();
            using var music = new MusicSession();
            string previewRoot = Path.Combine(Path.GetTempPath(), "GoPresenter-deck-preview-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(previewRoot);
            try
            {
                var tracks = new[] { "Quiet instrumental", "Evening worship", "Piano interlude" }.Select(name => Path.Combine(previewRoot, name + ".wav")).ToArray();
                foreach (string track in tracks)
                {
                    using var writer = new BinaryWriter(File.Create(track)); int bytes = 48000 * 2 * 20;
                    writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + bytes); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                    writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(48000); writer.Write(96000); writer.Write((short)2); writer.Write((short)16);
                    writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(bytes); writer.Write(new byte[bytes]);
                }
                music.SetPlaylist(tracks); music.Volume = 0;
                var audio = new GoPresenter.Views.MusicDeckWindow(music, () => null, () => { }, read: _ => null, save: (_, _) => { });
                return audioApp.Run(audio);
            }
            finally { music.Stop(); Directory.Delete(previewRoot, true); }
        }
        if (args.Length == 1 && args[0] == "--displays")
        {
            foreach (var display in DisplayService.GetDisplays())
                Console.WriteLine($"{display.FriendlyName}: {display.PixelBounds.Width}x{display.PixelBounds.Height} {display.RefreshRate:F1} Hz; {display.Connection}");
            return 0;
        }
        if (args.Length == 2 && args[0] == "--preview-host")
        {
            var previewApp = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            previewApp.Startup += async (_, _) => await GoPresenter.Views.MultiviewProcessHost.RunAsync(previewApp, args[1]);
            return previewApp.Run();
        }
        if (args.Length == 2 && args[0] == "--performance")
            return PerformanceProbe.Run(args[1]);
        if (args.Length == 3 && args[0] == "--performance-package")
            return PerformanceProbe.Run(args[1], executable: args[2]);
        if (args.Length == 2 && args[0] == "--performance-shared")
            return PerformanceProbe.Run(args[1], isolated: false);
        if(args.Length>0) throw new ArgumentException("Unknown startup probe option: " + string.Join(" ",args));
        var application = new Application();
        var window = new Window { ShowInTaskbar = false, ShowActivated = false, Opacity = 0, Width = 1, Height = 1 };
        window.Show();
        Console.WriteLine("WPF startup initialized.");
        var startupTimer = System.Diagnostics.Stopwatch.StartNew();
        var output = new GoPresenter.OutputWindow();
        if (System.Diagnostics.Process.GetCurrentProcess().Modules.Cast<System.Diagnostics.ProcessModule>()
            .Any(module => string.Equals(module.ModuleName, "libvlc.dll", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("The output window loaded the capture engine during startup.");
        Console.WriteLine($"Output window initialized in {startupTimer.Elapsed.TotalMilliseconds:F0} ms without loading the capture engine.");
        output.CloseForShutdown();
        if (HasDefaultAudioEndpoint()) CheckSilentPlayback();
        else Console.WriteLine("Skipped silent playback probe: Windows has no default render endpoint.");
        window.Close();
        application.Shutdown();
        return 0;
    }

    private static void CheckSilentPlayback()
    {
        string sample = Path.Combine(Path.GetTempPath(), "GoPresenter-silent-probe-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            using (var writer = new BinaryWriter(File.Create(sample)))
            {
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(64036);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(8000);
                writer.Write(16000);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(64000);
                writer.Write(new byte[64000]);
            }
            using var player = new MusicPlayer();
            foreach (string tone in new[] { "Flat", "Speech", "Warm", "Flat" }) player.SetTone(tone);
            player.SetPlaylist([sample]);
            player.PlayAt(0);
            if (!SpinWait.SpinUntil(() => player.IsPlaying, TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException("Silent audio sample did not start.");
            player.Volume = 35;
            player.Volume = 150;
            player.Seek(TimeSpan.FromSeconds(1));
            player.Toggle();
            player.Toggle();
            player.Stop();
            Console.WriteLine("WPF audio initialization, silent playback, tone, seek and volume operations completed.");
        }
        finally { File.Delete(sample); }
    }

    private static bool HasDefaultAudioEndpoint()
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    private static VideoAudioDevice[] GetVideoProbeEndpoints()
    {
        using var enumerator = new MMDeviceEnumerator();
        using var endpoint = enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
            ? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia) : null;
        string? defaultId = endpoint?.ID;
        return VideoAudioRouting.Enumerate().Where(device => device.Id.Length > 0)
            .OrderByDescending(device => device.Id.Equals(defaultId, StringComparison.OrdinalIgnoreCase)).ToArray();
    }
}
