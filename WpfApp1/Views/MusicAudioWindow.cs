using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GoPresenter.Helpers;
using GoPresenter.Repositories;

namespace GoPresenter.Views;

/// <summary>Music-only routing and a separate private cue transport. Video routing is unchanged.</summary>
public sealed class MusicAudioWindow : Window
{
    private readonly MusicSession _music;
    private readonly Func<string?> _selectedTrack;
    private readonly Action _levelsChanged;
    private readonly Func<string, string?> _read;
    private readonly Action<string, string> _save;
    private readonly ComboBox _output = new(), _cueOutput = new();
    private readonly TextBlock _status = new(), _cueStatus = new(), _notice = new();
    private readonly Slider _cueVolume = new() { Minimum = 0, Maximum = 100, Value = 35, Width = 180 };
    private readonly Slider _cueSeek = new() { Minimum = 0, Maximum = 1 };
    private readonly Button _send;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private MusicPlayer? _cue, _test;
    private string? _testFile;
    private bool _updatingSeek, _closed;
    internal string? CueTrack => _cue?.CurrentTrack;
    public string AudioReport => _cue == null ? "Headphone cue: inactive" :
        $"Headphone cue: {_cue.OutputStatus}; device: {_cue.OutputId}; level: {_cue.Volume}%";

    public MusicAudioWindow(MusicSession music, Func<string?> selectedTrack, Action levelsChanged,
        Func<string, string?>? read = null, Action<string, string>? save = null)
    {
        _music = music; _selectedTrack = selectedTrack; _levelsChanged = levelsChanged;
        _read = read ?? SettingsRepository.GetValue;
        _save = save ?? SettingsRepository.SetValue;
        Title = "GoPresenter — Music audio";
        Width = Math.Min(850, SystemParameters.WorkArea.Width - 40);
        Height = Math.Min(820, SystemParameters.WorkArea.Height - 40); MinWidth = 620; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(19, 25, 41)); Foreground = Brushes.White;
        var panel = new StackPanel { Margin = new Thickness(24) };
        FontSize = 13;
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Heading(panel, "Music output");
        Note(panel, "Route background music independently of the projection video and other Windows applications.");
        _output.MinWidth = 350; _output.MinHeight = 30; _output.Margin = new Thickness(0, 8, 0, 8);
        System.Windows.Automation.AutomationProperties.SetName(_output, "Music output device");
        panel.Children.Add(_output);
        var routingActions = Row(panel);
        AddButton(routingActions, "Apply output", ApplyOutput);
        AddButton(routingActions, "Refresh devices", RefreshDevices);
        AddButton(routingActions, "Test selected output", TestOutput);
        _status.TextWrapping = TextWrapping.Wrap; _status.Margin = new Thickness(0, 8, 0, 8);
        panel.Children.Add(_status);
        Note(panel, "A named output stays selected. If it disappears, music is muted and paused within the device-check interval (about one second). Reconnecting never automatically resumes it. “Follow Windows default” intentionally follows Windows routing.");
        Note(panel, "The TV must expose a connected Windows audio output. Bluetooth and casting can add delay; test on the actual device.");

        Heading(panel, "Levels and fades");
        var boost = new CheckBox { Content = "Allow volume boost above 100% (can distort)", Foreground = Brushes.White, IsChecked = _music.BoostEnabled, Margin = new Thickness(0, 6, 0, 6) };
        panel.Children.Add(boost);
        boost.Click += (_, _) => Run(() =>
        {
            _music.BoostEnabled = boost.IsChecked == true;
            _save("MusicBoostEnabled", _music.BoostEnabled.ToString());
            _save("MusicVolume", _music.Volume.ToString(CultureInfo.InvariantCulture));
            _levelsChanged();
        });
        var replay = new CheckBox { Content = "Use track ReplayGain tags", Foreground = Brushes.White, IsChecked = _music.ReplayGainEnabled, Margin = new Thickness(0, 6, 0, 6) };
        panel.Children.Add(replay);
        replay.Click += (_, _) => Run(() =>
        {
            _music.SetReplayGain(replay.IsChecked == true);
            _save("MusicReplayGain", _music.ReplayGainEnabled.ToString());
        });
        Note(panel, "ReplayGain uses existing track gain/peak tags, with peak protection. Untagged files remain unchanged. It is not a live limiter, a loudness scan, or protection against later volume boost. Changing it briefly reopens playback at the current position.");
        var fadeRow = Row(panel);
        fadeRow.Children.Add(new TextBlock { Text = "Fade in / pause / stop: ", VerticalAlignment = VerticalAlignment.Center });
        var fade = new ComboBox { Width = 130, Margin = new Thickness(4), ItemsSource = new[] { 0.0, 0.3, 0.6, 1.0, 2.0, 3.0, 5.0 }, SelectedItem = _music.FadeSeconds };
        fadeRow.Children.Add(fade);
        fadeRow.Children.Add(new TextBlock { Text = "seconds", VerticalAlignment = VerticalAlignment.Center });
        fade.SelectionChanged += (_, _) => Run(() =>
        {
            if (fade.SelectedItem is double seconds)
            {
                _music.FadeSeconds = seconds;
                _save("MusicFadeSeconds", seconds.ToString(CultureInfo.InvariantCulture));
            }
        });
        AddButton(fadeRow, "Fade out and stop", () => _music.FadeOutAndStop());
        AddButton(fadeRow, "Stop now", () => _music.Stop());

        Heading(panel, "Headphone cue");
        Note(panel, "Select a track in the music list, then preview it here. Choose two different named devices for music and cue; Windows default is deliberately excluded from private cueing. Verify your selected device is the intended headphones.");
        _cueOutput.Margin = new Thickness(0, 8, 0, 8); _cueOutput.MinHeight = 30;
        _cueOutput.SelectionChanged += (_, _) => _cue?.Stop();
        System.Windows.Automation.AutomationProperties.SetName(_cueOutput, "Headphone cue device");
        panel.Children.Add(_cueOutput);
        var cueRow = Row(panel);
        AddButton(cueRow, "Cue selected track", CueSelected);
        AddButton(cueRow, "Play / pause cue", () =>
        {
            if (_cue == null) return;
            if (_cueOutput.SelectedItem is not MusicAudioDevice selected || !MusicAudioDevices.Same(selected.Id, _cue.OutputId))
                throw new InvalidOperationException("Use Cue selected track to load the newly selected cue output.");
            if (!MusicAudioDevices.CanCue(_music.OutputId, _cue.OutputId))
                throw new InvalidOperationException("Choose two different named devices before resuming cue.");
            _cue.Toggle();
        });
        AddButton(cueRow, "Stop cue", () => _cue?.Stop());
        _send = AddButton(cueRow, "Send cue to music", SendCueToMusic);
        _send.IsEnabled = false;
        var levelRow = Row(panel);
        levelRow.Children.Add(new TextBlock { Text = "Cue volume", Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        levelRow.Children.Add(_cueVolume);
        if (int.TryParse(_read("MusicCueVolume"), out int cueVolume)) _cueVolume.Value = Math.Clamp(cueVolume, 0, 100);
        _cueVolume.ValueChanged += (_, _) => { if (_cue != null) _cue.Volume = (int)_cueVolume.Value; };
        System.Windows.Automation.AutomationProperties.SetName(_cueVolume, "Headphone cue volume");
        System.Windows.Automation.AutomationProperties.SetName(_cueSeek, "Headphone cue position");
        _cueSeek.Margin = new Thickness(0, 8, 0, 8); panel.Children.Add(_cueSeek);
        _cueSeek.ValueChanged += (_, _) => { if (!_updatingSeek) _cue?.Seek(TimeSpan.FromSeconds(_cueSeek.Value)); };
        _cueStatus.TextWrapping = TextWrapping.Wrap; panel.Children.Add(_cueStatus);
        Note(panel, "Sending replaces the music track from the cue position. Cue stops first. Closing this window stops cue and test audio; music keeps playing. This is separate previewing, not synchronized duplication to multiple speakers.");
        _notice.TextWrapping = TextWrapping.Wrap; _notice.Foreground = Brushes.Gold;
        _notice.Margin = new Thickness(0, 12, 0, 0); panel.Children.Add(_notice);
        _timer.Tick += (_, _) => UpdateStatus();
        Loaded += (_, _) => StartPanel();
        Closed += (_, _) => StopPanel();
    }
    internal FrameworkElement DetachPanel()
    {
        var panel = (FrameworkElement)Content; Content = null; return panel;
    }
    internal void StartPanel() { RefreshDevices(); _timer.Start(); UpdateStatus(); }
    internal void StopPanel()
    {
        if (!_closed)
        {
            _closed = true; _timer.Stop();
            _cue?.Dispose(); _test?.Dispose();
            try { _save("MusicCueVolume", ((int)_cueVolume.Value).ToString(CultureInfo.InvariantCulture)); } catch { }
            if (_testFile != null) { try { File.Delete(_testFile); } catch (IOException) { } }
        }
    }
    private static void Heading(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, FontSize = 19, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 15, 0, 6) });
    private static void Note(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightGray, Margin = new Thickness(0, 3, 0, 5) });
    private static WrapPanel Row(Panel parent) { var row = new WrapPanel(); parent.Children.Add(row); return row; }
    private Button AddButton(Panel parent, string label, Action action)
    {
        var button = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 4, 8, 4) };
        button.Click += (_, _) => Run(action); parent.Children.Add(button); return button;
    }
    private void Run(Action action)
    {
        try { action(); }
        catch (Exception exception) { AppLog.Write("music", "Music audio action failed.", exception); _notice.Text = exception.Message; }
    }
    private void RefreshDevices() => Run(() =>
    {
        var available = MusicAudioDevices.Enumerate();
        var devices = available.ToList();
        if (!devices.Any(d => MusicAudioDevices.Same(d.Id, _music.OutputId))) devices.Add(new(_music.OutputId, _music.OutputName + " (disconnected)"));
        string cueId = (_cueOutput.SelectedItem as MusicAudioDevice)?.Id ?? "";
        if (cueId.Length == 0) cueId = _read("MusicCueOutputId") ?? "";
        _output.ItemsSource = devices; _output.SelectedItem = devices.First(d => MusicAudioDevices.Same(d.Id, _music.OutputId));
        var cueDevices = new[] { new MusicAudioDevice("", "Choose headphones…") }.Concat(available.Where(d => d.Id.Length > 0)).ToList();
        _cueOutput.ItemsSource = cueDevices;
        _cueOutput.SelectedItem = cueDevices.FirstOrDefault(d => MusicAudioDevices.Same(d.Id, cueId)) ?? cueDevices[0];
        _music.RefreshOutputs(); _cue?.RefreshOutputs();
        _notice.Text = "Device list refreshed. Test the chosen output before live use.";
    });
    private void ApplyOutput()
    {
        if (_output.SelectedItem is not MusicAudioDevice device) return;
        // Stop private audio before a routing change could make music and cue share an endpoint.
        _cue?.Stop(); _test?.Stop();
        string name = MusicAudioDevices.Enumerate().FirstOrDefault(d => MusicAudioDevices.Same(d.Id, device.Id))?.Name ?? _music.OutputName;
        _music.SelectOutput(device.Id, name);
        _save("MusicOutputId", device.Id);
        _save("MusicOutputName", name);
        _notice.Text = _music.OutputBlocked ? _music.OutputStatus : "Music output saved. Windows default and video output were not changed.";
    }
    private void TestOutput()
    {
        if (_output.SelectedItem is not MusicAudioDevice device) return;
        _test?.Dispose(); _test = new MusicPlayer { Volume = 25, FadeSeconds = 0.05 };
        _test.PlaybackFailed += error => Dispatcher.BeginInvoke(() => { if (!_closed) _notice.Text = error; });
        _test.SelectOutput(device.Id, device.Name);
        _testFile ??= MusicPlayer.CreateTestTone();
        _test.SetPlaylist([_testFile]);
        if (!_test.TryPlayAt(0)) throw new InvalidOperationException(_test.OutputStatus);
        _notice.Text = "Playing a one-second test tone on: " + device.Name;
    }
    private void CueSelected()
    {
        if (_cueOutput.SelectedItem is not MusicAudioDevice device || !MusicAudioDevices.CanCue(_music.OutputId, device.Id))
            throw new InvalidOperationException("Choose two different named devices for music and headphone cue.");
        string path = _selectedTrack() ?? throw new InvalidOperationException("Select a track in the music list first.");
        _cue?.Dispose(); _cue = new MusicPlayer { Volume = (int)_cueVolume.Value, FadeSeconds = 0.15 };
        _cue.PlaybackFailed += error => Dispatcher.BeginInvoke(() => { if (!_closed) _notice.Text = error; });
        _cue.SelectOutput(device.Id, device.Name); _cue.SetPlaylist([path]);
        if (!_cue.TryPlayAt(0)) throw new InvalidOperationException(_cue.OutputStatus);
        _save("MusicCueOutputId", device.Id);
        _notice.Text = "Cue requested on: " + device.Name;
    }
    private void SendCueToMusic()
    {
        if (_cue?.CurrentTrack is not string path || _cue.OutputBlocked ||
            !MusicAudioDevices.CanCue(_music.OutputId, _cue.OutputId)) return;
        int index = _music.Playlist.ToList().FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new InvalidOperationException("The cue track is no longer in the music playlist.");
        if (_music.OutputBlocked) throw new InvalidOperationException("Choose an available music output first.");
        double position = _cue.Position.TotalSeconds;
        _cue.Stop();
        if (!_music.TryPlayAt(index, position)) throw new InvalidOperationException(_music.OutputStatus);
        _notice.Text = "Sent to music output: " + _music.OutputName;
    }
    private void UpdateStatus()
    {
        _status.Text = _music.OutputStatus + (_music.Volume > 100 ? " — BOOST ACTIVE" : "");
        _cueStatus.Text = _cue == null ? "No cue loaded" : Path.GetFileNameWithoutExtension(_cue.CurrentTrack) + " — " + _cue.OutputStatus;
        _send.IsEnabled = _cue?.CurrentTrack != null && !_cue.OutputBlocked && !_music.OutputBlocked && MusicAudioDevices.CanCue(_music.OutputId, _cue.OutputId);
        _updatingSeek = true;
        try { _cueSeek.Maximum = Math.Max(1, _cue?.Duration.TotalSeconds ?? 1); _cueSeek.Value = _cue?.Position.TotalSeconds ?? 0; }
        finally { _updatingSeek = false; }
    }
}
