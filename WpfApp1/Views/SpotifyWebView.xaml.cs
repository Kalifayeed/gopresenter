using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GoPresenter.Helpers;
using Microsoft.Web.WebView2.Core;

namespace GoPresenter.Views;

internal partial class SpotifyWebView : UserControl, IDisposable
{
    private readonly Func<(string Id, string Name)> _musicOutput;
    private readonly Func<bool> _localPlaying;
    private readonly string _profile;
    private readonly DispatcherTimer _playbackGuard = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Action? _restoreRoute;
    private bool _opening, _disposed, _localMute;
    private bool _onTv;
    internal event Action? LyricsLiveRequested;
    internal event Action? LiveViewUnavailable;
    internal event Action? ReadinessChanged;
    internal event Action<bool>? FillTvChanged;
    internal bool CanShowLive => !_disposed && Player.Visibility == Visibility.Visible &&
        Uri.TryCreate(Player.CoreWebView2?.Source, UriKind.Absolute, out var uri) &&
        SpotifyWebPlayer.IsSpotifyPage(uri) && uri.Host == "open.spotify.com";
    internal FrameworkElement ProjectionRegion => Player;
    internal bool FillTvEnabled => FillTv.IsChecked == true;

    internal void SetDisplayMode(bool onTv)
    {
        _onTv = onTv;
        LyricsLive.Content = onTv ? "Stop TV lyrics" : "Lyrics Go Live";
        FillTv.Visibility = onTv ? Visibility.Visible : Visibility.Collapsed;
        ShowOutput();
        SyncMute();
    }

    private void FillTv_Changed(object sender, RoutedEventArgs e) =>
        FillTvChanged?.Invoke(((CheckBox)sender).IsChecked == true);

    internal void ShowLiveMessage(string message) => Status.Text = message;
    private void LyricsLive_Click(object sender, RoutedEventArgs e)
    {
        if (_onTv) LiveViewUnavailable?.Invoke();
        else LyricsLiveRequested?.Invoke();
    }

    public SpotifyWebView(Func<(string Id, string Name)> musicOutput, Func<bool> localPlaying, string? profile = null)
    {
        _musicOutput = musicOutput;
        _localPlaying = localPlaying;
        _profile = profile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GoPresenter", "SpotifyWebView");
        InitializeComponent();
        Loaded += async (_, _) => await OpenPlayerAsync();
        IsVisibleChanged += (_, _) => UpdatePlaybackGuard();
        _playbackGuard.Tick += (_, _) => SyncMute();
        ShowOutput();
    }

    private async Task OpenPlayerAsync()
    {
        if (_opening || _disposed || Player.CoreWebView2 != null) return;
        _opening = true;
        Reload.IsEnabled = false;
        ShowPlaceholder("Opening Spotify…");
        try
        {
            // A dedicated profile keeps Spotify sign-in and its audio session separate from live video.
            var environment = await CoreWebView2Environment.CreateAsync(null, _profile);
            if (_disposed) return;
            await Player.EnsureCoreWebView2Async(environment);
            if (_disposed) return;
            var web = Player.CoreWebView2 ?? throw new InvalidOperationException("Spotify browser initialization returned no player.");
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsStatusBarEnabled = false;
            web.Settings.IsWebMessageEnabled = false;
            web.NavigationStarting += (_, e) =>
            {
                bool spotifyPage = Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && SpotifyWebPlayer.IsSpotifyPage(target);
                if (_onTv && (!spotifyPage || target!.Host != "open.spotify.com"))
                {
                    e.Cancel = true;
                    LiveViewUnavailable?.Invoke();
                    return;
                }
                if (spotifyPage) return;
                e.Cancel = true;
                Status.Text = "This sign-in or link needs an external browser. For in-deck sign-in, use Spotify’s email option.";
            };
            web.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (!e.IsUserInitiated || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri)) return;
                if (SpotifyWebPlayer.IsSpotifyPage(uri)) web.Navigate(uri.AbsoluteUri);
                else if (uri.Scheme == Uri.UriSchemeHttps)
                    Status.Text = "For in-deck sign-in, use Spotify’s email option. Other sign-in providers may require a browser.";
            };
            web.NavigationCompleted += OnNavigationCompleted;
            web.HistoryChanged += (_, _) => Back.IsEnabled = web.CanGoBack;
            web.SourceChanged += (_, _) => UpdateLiveButton();
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            web.ProcessFailed += (_, _) =>
            {
                UseOutput.IsEnabled = false;
                ShowPlaceholder("Spotify’s browser stopped responding. Reopen the music deck or open Spotify in your browser.");
            };
            UpdatePlaybackGuard();
            web.Navigate(SpotifyWebPlayer.Home);
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException or IOException or ArgumentException)
        {
            if (!_disposed) ShowPlaceholder("Spotify’s embedded browser could not open. Reload Spotify or open it in your browser.");
        }
        finally
        {
            _opening = false;
            if (!_disposed) Reload.IsEnabled = true;
        }
    }

    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (_disposed || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        if (!e.IsSuccess || e.HttpStatusCode >= 400)
        {
            UseOutput.IsEnabled = false;
            ShowPlaceholder("Spotify couldn’t load here. Check your internet connection, reload, or open Spotify in your browser.");
            return;
        }

        Placeholder.Visibility = Visibility.Collapsed;
        Player.Visibility = Visibility.Visible;
        UseOutput.IsEnabled = true;
        UpdateLiveButton();
        ShowOutput();
        SyncMute();
    }

    private void ShowPlaceholder(string message)
    {
        if (_onTv) LiveViewUnavailable?.Invoke();
        Player.Visibility = Visibility.Hidden;
        UpdateLiveButton();
        Placeholder.Text = message;
        Placeholder.Visibility = Visibility.Visible;
        SyncMute();
    }

    private void UpdateLiveButton()
    {
        LyricsLive.IsEnabled = CanShowLive && LyricsLiveRequested != null;
        ReadinessChanged?.Invoke();
    }

    private void ShowOutput() => Status.Text = _localMute
        ? "Pause the local deck to hear Spotify here."
        : (_onTv ? "Spotify Lyrics · Live on secondary monitor   |   " : "") + $"Music output selection · {_musicOutput().Name}";

    private void UpdatePlaybackGuard()
    {
        if (!IsVisible || _disposed) _playbackGuard.Stop();
        else _playbackGuard.Start();
        SyncMute();
    }

    private void SyncMute()
    {
        if (_disposed || Player.CoreWebView2 is not { } web) return;
        bool local = _localPlaying();
        if (_localMute != local)
        {
            _localMute = local;
            ShowOutput();
        }
        try
        {
            bool mute = !IsVisible || !Player.IsVisible || local;
            if (web.IsMuted != mute) web.IsMuted = mute;
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException) { }
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (Player.CoreWebView2 is not { } web)
        {
            await OpenPlayerAsync();
            return;
        }
        try
        {
            ShowPlaceholder("Opening Spotify…");
            web.Navigate(SpotifyWebPlayer.Home);
        }
        catch (Exception exception) when (exception is InvalidOperationException or COMException)
        {
            ShowPlaceholder("Reopen the music deck or open Spotify in your browser.");
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (Player.CoreWebView2 is { CanGoBack: true } web) web.GoBack();
    }

    private void UseOutput_Click(object sender, RoutedEventArgs e)
    {
        if (Player.CoreWebView2 is not { } web) return;
        try
        {
            var processes = web.Environment.GetProcessInfos().Select(info => (uint)info.ProcessId).ToHashSet();
            var (name, restore) = SpotifyWindowsOutput.ApplyWebOutput(_musicOutput().Id, processes);
            var previous = _restoreRoute;
            _restoreRoute = previous == null ? restore : () => { restore(); previous(); };
            Status.Text = $"Windows set the Spotify tab to {name}. If sound stays on the old device, pause and resume Spotify.";
        }
        catch (InvalidOperationException exception) { Status.Text = exception.Message; }
        catch (Exception exception) when (exception is ArgumentException or COMException)
        { Status.Text = "Windows could not apply the selected output. Open Windows Volume mixer under Audio options."; }
    }

    private void UseDesktopOutput_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string name = SpotifyWindowsOutput.ApplyMusicOutput(_musicOutput().Id);
            Status.Text = $"Windows set Spotify desktop to {name}. If needed, pause and resume in the Spotify app.";
        }
        catch (InvalidOperationException exception) { Status.Text = exception.Message; }
        catch (Exception exception) when (exception is ArgumentException or COMException)
        { Status.Text = "Windows could not apply the selected output. Open Windows Volume mixer under Audio options."; }
    }

    private void AudioOptions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OpenInBrowser_Click(object sender, RoutedEventArgs e) => Launch(SpotifyWebPlayer.Home);
    private void Download_Click(object sender, RoutedEventArgs e) => Launch(SpotifyWebPlayer.Download);
    private void VolumeMixer_Click(object sender, RoutedEventArgs e) => Launch("ms-settings:apps-volume");

    private void OpenDesktop_Click(object sender, RoutedEventArgs e)
    {
        try { SpotifyWindowsOutput.OpenDesktop(); }
        catch (Win32Exception) { Status.Text = "Couldn’t open Spotify desktop. Choose Download Spotify for Windows under Audio options."; }
    }

    private void Launch(string address)
    {
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception) { Status.Text = "Windows couldn’t open this link."; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playbackGuard.Stop();
        _restoreRoute?.Invoke();
        Player.Dispose();
    }
}
