using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GoPresenter.Helpers;
using LibVLCSharp.Shared;
using Microsoft.Web.WebView2.Core;

namespace GoPresenter
{
    /// <summary>
    /// Audience-facing output window.
    /// Designed to run borderless and fullscreen on a secondary display.
    /// Controlled entirely by <see cref="MainWindow"/>.
    /// </summary>
    public partial class OutputWindow : Window
    {
        private LibVLC? _libVLC;
        private LibVLCSharp.Shared.MediaPlayer? _vlcMediaPlayer;
        private int _webPlaybackRequest;
        private bool _playbackMuted;
        private bool _transitionStartPaused;
        private double _webPosition;
        private int _webPlayerState = -1;
        private string _webQuality = "Not reported by the player";
        private int _webViewportWidth;
        private int _webViewportHeight;
        private Action<bool>? _transitionCompleted;
        private string? _transitionSource;
        private int _transitionRequest;
        private bool _transitionReadyQueued;

        // Web video state. The page is kept loaded and merely paused/hidden when a picture or
        // slide goes live, so coming back to the same link resumes exactly where it was.
        private Task? _webViewInitTask;
        private string? _webSourcePath;
        private string? _webPlayerUri;
        private string? _webNavigatedUri;
        private string? _webLinkIdentity;
        private bool _webVideoReady;
        private bool _webPlaybackReady;
        private bool _webVideoPaused;
        private bool _webResumeWhenShown;
        private bool _webHiddenByBlackout;
        private double _pendingWebPosition = -1;
        private bool? _pendingWebPlay;
        private int _prepareRetries;
        private double _localStartSeconds = -1;
        private bool _localStartPaused;

        // Ticker state
        private DoubleAnimation? _tickerAnim;
        private bool _scrollModeActive;

        // Current slide, kept so it can be laid out again when the window is resized or moved to another screen
        private string? _slideText;
        private string? _slideReference;
        private double  _slideFontSize = 40;
        private double  _slideReferenceFontSize = 40;
        private Brush?  _slideReferenceBrush;
        private bool    _isOverlay;

        private bool _allowClose;

        /// <summary>
        /// Closes the window for good (application exit). Any other close request — Alt+F4 or a stray
        /// system close — is refused, because a closed window can never be shown again mid-service.
        /// </summary>
        public void CloseForShutdown()
        {
            ++_routedSeekRequest;_routedSeekPending=false;
            DismissMediaTransition();
            _allowClose = true;
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (!_allowClose) e.Cancel = true;
            base.OnClosing(e);
        }

        public OutputWindow()
        {
            InitializeComponent();
            VideoAudioRouting.Load(); VideoAudioRouting.Changed += VideoRouteChanged;
            VideoAudioRouting.AvailabilityChanged += VideoOutputAvailabilityChanged;
            VideoAudioRouting.BrowserRouteChanged += BrowserVideoRouteChanged;
            BlackScreenService.SettingsChanged += OnBlackScreenSettingsChanged;
            Closed += (_, _) =>
            {
                BlackScreenService.SettingsChanged -= OnBlackScreenSettingsChanged;
                VideoAudioRouting.Changed -= VideoRouteChanged;
                VideoAudioRouting.AvailabilityChanged -= VideoOutputAvailabilityChanged;
                VideoAudioRouting.BrowserRouteChanged -= BrowserVideoRouteChanged;
                VideoView.Stop();
                VideoView.Close();
                WebView.Dispose();
                _vlcMediaPlayer?.Dispose();
                _libVLC?.Dispose();
            };

            // Default text position to Bottom
            TextBox.VerticalAlignment = VerticalAlignment.Bottom;
            SizeChanged += (_, _) => LayoutSlideText();
            IsVisibleChanged += (_, _) => OnOutputVisibilityChanged();
            Loaded += (_, _) => _ = PrepareForDisplayAsync();
            WebView.NavigationCompleted += WebView_NavigationCompleted;
            WebView.WebMessageReceived += WebView_WebMessageReceived;
            VideoView.MediaOpened += VideoView_MediaOpened_Transition;
            VideoView.BufferingEnded += (_, _) => QueueMediaTransitionReady(VideoView.Source?.LocalPath ?? string.Empty);
            VideoView.MediaFailed += (_, _) =>
            {
                if (string.Equals(VideoView.Source?.LocalPath, _transitionSource, StringComparison.OrdinalIgnoreCase))
                    FailMediaTransition("The video file could not be opened.");
            };
            // The browser surface is shown before the page paints; black avoids a white flash
            // across the audience screen.
            WebView.DefaultBackgroundColor = System.Drawing.Color.Black;

        }

        private void EnsureCapturePlayer()
        {
            VideoAudioRouting.Load();
            string device = VideoAudioRouting.Selected.DirectSoundId;
            if(_vlcMediaPlayer!=null && _createdVideoDevice!=device) { VlcVideoView.MediaPlayer=null; _vlcMediaPlayer.Dispose(); _libVLC?.Dispose(); _vlcMediaPlayer=null; _libVLC=null; }
            if (_vlcMediaPlayer != null)
                return;

            try
            {
                _createdVideoDevice=device;
                _libVLC = VlcRuntime.CreateInstance("--directx-audio-device=" + device);
                _vlcMediaPlayer = new LibVLCSharp.Shared.MediaPlayer(_libVLC);
                VlcVideoView.MediaPlayer = _vlcMediaPlayer;
                _vlcMediaPlayer.Mute = _playbackMuted;
                _vlcMediaPlayer.Playing += (_, _) => Dispatcher.BeginInvoke(new Action(() => {
                    if(_vlcMediaPlayer==null || _allowClose) return;
                    if(_routedLocalPath!=null) {
                        if(_routedStart>=0) { double target=_routedStart; _routedStart=-1; _ = SeekRoutedVideoAsync(target); return; }
                    }
                    QueueMediaTransitionReady(_routedLocalPath??"dshow://");
                }));
                _vlcMediaPlayer.EndReached += (_,_)=>Dispatcher.BeginInvoke(new Action(()=>{ if(LoopEnabled && _routedLocalPath is string path) PlayVideo(path,0,false); }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to initialize LibVLC: {ex.Message}");
            }
        }
        private string _createdVideoDevice="";
        private bool _videoRouteLost, _mutedBeforeRouteLoss;
        private void BrowserVideoRouteChanged() { if(WebView.CoreWebView2!=null) WebView.CoreWebView2.IsMuted=_playbackMuted || !VideoAudioRouting.BrowserReady; }
        private void VideoOutputAvailabilityChanged(bool available)
        {
            if(available || _videoRouteLost) return;
            _videoRouteLost=true; _mutedBeforeRouteLoss=_playbackMuted; SetPlaybackMuted(true); PauseVideo();
        }
        private string? _routedLocalPath;
        private double _routedStart=-1;
        private bool _routedPaused;
        private int _routedSeekRequest;
        private bool _routedSeekPending;
        private async Task SeekRoutedVideoAsync(double seconds)
        {
            if(_vlcMediaPlayer==null || _routedLocalPath==null) return;
            var player=_vlcMediaPlayer;string source=_routedLocalPath;int request=++_routedSeekRequest;_routedSeekPending=true;
            try {
                player.Mute=true;
                if(!player.IsPlaying) player.Play();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                while(!player.IsSeekable && watch.Elapsed.TotalSeconds<2) { await Task.Delay(40);if(request!=_routedSeekRequest || _allowClose) return; }
                long target=(long)Math.Max(0,seconds*1000);if(player.Length>0) target=Math.Min(target,player.Length-1);
                player.Time=target;watch.Restart();
                while(Math.Abs(player.Time-target)>300 && watch.Elapsed.TotalSeconds<2) { await Task.Delay(40);if(request!=_routedSeekRequest || _allowClose) return; }
                if(request!=_routedSeekRequest || _allowClose) return;
                if(Math.Abs(player.Time-target)>500) { player.SetPause(true);FailMediaTransition("Video seek did not settle at the requested position.");return; }
                bool paused = _routedPaused;
                player.SetPause(paused);await Task.Delay(50);
                if(request!=_routedSeekRequest || _allowClose) return;
                if (paused != _routedPaused) player.SetPause(_routedPaused);
                player.Mute=_playbackMuted;QueueMediaTransitionReady(source);
            } catch(Exception ex) { if(!_allowClose) { OutputDiagnostics.Write("Routed video seek: "+ex.Message);FailMediaTransition("Video transport failed."); } }
            finally { if(request==_routedSeekRequest) _routedSeekPending=false; }
        }
        private void VideoRouteChanged()
        {
            if(_videoRouteLost && VideoAudioRouting.IsAvailable()) { _videoRouteLost=false; SetPlaybackMuted(_mutedBeforeRouteLoss); }
            string? path=_routedLocalPath ?? VideoView.Source?.LocalPath;
            if(path!=null && (VlcVideoView.Visibility==Visibility.Visible || VideoView.Visibility==Visibility.Visible)) PlayVideo(path,PlaybackSeconds,_localStartPaused);
            else if(IsWebVideoActive && !VideoAudioRouting.BrowserReady && _webSourcePath is string webSource) {
                _webPlaybackReady=false;_webNavigatedUri=null;
                _ = PlayWebVideoAsync(webSource,_webPosition,_webVideoPaused);
            }
        }

        private void OnBlackScreenSettingsChanged()
        {
            Dispatcher.Invoke(() =>
            {
                if (BlackoutOverlay.Visibility == Visibility.Visible)
                {
                    ApplyBlackoutImage();
                }
            });
        }

        // ── Public API ────────────────────────────────────────────────────────

        public bool WaitForMediaReady(string filePath, bool paused, Action<bool> completed)
        {
            if (!IsVisible)
                return false;

            _transitionCompleted = completed;
            _transitionStartPaused = paused;
            _transitionSource = filePath;
            _transitionReadyQueued = false;
            int request = ++_transitionRequest;
            _ = ExpireMediaTransitionAsync(request);
            return true;
        }

        private async Task ExpireMediaTransitionAsync(int request)
        {
            await Task.Delay(TimeSpan.FromSeconds(18));
            if (request == _transitionRequest && _transitionCompleted != null)
                FailMediaTransition("The new video did not become ready in time.");
        }

        private void CompleteMediaTransition(string source)
        {
            if (_transitionCompleted == null ||
                !string.Equals(_transitionSource, source, StringComparison.OrdinalIgnoreCase))
                return;

            var completed = _transitionCompleted;
            _transitionCompleted = null;
            _transitionSource = null;
            ++_transitionRequest;

            completed(true);
        }

        private async void QueueMediaTransitionReady(string source)
        {
            if (_transitionReadyQueued || _transitionCompleted == null ||
                !string.Equals(_transitionSource, source, StringComparison.OrdinalIgnoreCase))
                return;

            _transitionReadyQueued = true;
            int request = _transitionRequest;
            await Task.Delay(250);
            if (request == _transitionRequest)
            {
                bool waitingForFrame = YouTubePlayer.IsYouTubeLink(source)
                    ? (_transitionStartPaused ? _webPlayerState is not (2 or 5) : _webPlayerState != 1)
                    : !source.StartsWith("http", StringComparison.OrdinalIgnoreCase) && VideoView.IsBuffering;
                if (waitingForFrame)
                {
                    _transitionReadyQueued = false;
                    return;
                }
                CompleteMediaTransition(source);
            }
        }

        private void FailMediaTransition(string reason)
        {
            if (_transitionCompleted == null)
                return;

            OutputDiagnostics.Write($"Media transition failed: {reason}");
            var completed = _transitionCompleted;
            _transitionCompleted = null;
            _transitionSource = null;
            ++_transitionRequest;
            completed(false);
        }

        private void DismissMediaTransition()
        {
            _transitionSource = null;
            ++_transitionRequest;
            var completed = _transitionCompleted;
            _transitionCompleted = null;
            completed?.Invoke(false);
        }

        public void SetPlaybackMuted(bool muted)
        {
            _playbackMuted = muted;
            VideoView.IsMuted = muted;
            if (_vlcMediaPlayer != null) _vlcMediaPlayer.Mute = muted;
            if (WebView.CoreWebView2 != null) WebView.CoreWebView2.IsMuted = muted || !VideoAudioRouting.BrowserReady;
        }

        public void PauseForStandby()
        {
            ++_routedSeekRequest;_routedSeekPending=false;_routedPaused=true;
            ++_webPlaybackRequest;
            SetPlaybackMuted(true);
            DismissMediaTransition();
            if (VideoView.Source != null) VideoView.Pause();
            if (_vlcMediaPlayer?.IsPlaying == true) _vlcMediaPlayer.Pause();
            SendWebPlayerCommand("pause");
            _webVideoPaused = true;
            _webResumeWhenShown = false;
            StopScrolling();
            _slideText = _slideReference = null;
            MainTextBlock.Text = string.Empty;
            TextLayer.Visibility = Visibility.Collapsed;
            BackgroundImage.Source = null;
            BackgroundImage.Visibility = Visibility.Collapsed;
            BackgroundBrush.Color = Colors.Black;
            Hide();
        }

        public double PlaybackSeconds => IsWebVideoActive ? _webPosition : _routedLocalPath!=null && _vlcMediaPlayer!=null ? Math.Max(0,_vlcMediaPlayer.Time)/1000.0 : VideoView.Position.TotalSeconds;

        public string GetQualityReport()
        {
            var pixels = ProjectionQuality.ClientPixels(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            if (IsWebVideoActive)
                return $"Projection surface: {pixels.Width}×{pixels.Height} pixels. Browser viewport: {_webViewportWidth}×{_webViewportHeight} pixels. YouTube quality: {_webQuality}.\n" +
                    "YouTube selects stream quality automatically; its player settings can select a higher available quality.";
            return ProjectionQuality.Describe(VideoView.NaturalVideoWidth, VideoView.NaturalVideoHeight, pixels.Width, pixels.Height);
        }

        private void VideoView_MediaOpened_Transition(object sender, RoutedEventArgs e)
        {
            var source = VideoView.Source?.LocalPath;
            if (source == null || !string.Equals(_transitionSource, source, StringComparison.OrdinalIgnoreCase))
                return;
            QueueMediaTransitionReady(source);
        }

        private void WebView_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_webPlayerUri == null ||
                !string.Equals(e.Source, _webPlayerUri, StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                using var document = JsonDocument.Parse(e.WebMessageAsJson);
                var root = document.RootElement;
                if (!root.TryGetProperty("kind", out var kind))
                    return;

                if (kind.GetString() == "quality" && root.TryGetProperty("quality", out var quality))
                {
                    _webQuality = quality.GetString() switch
                    {
                        "small" => "240p", "medium" => "360p", "large" => "480p",
                        "hd720" => "720p", "hd1080" => "1080p", "highres" => "High resolution",
                        var value => value ?? "Not reported"
                    };
                    return;
                }

                if (kind.GetString() == "error")
                {
                    FailMediaTransition("The embedded video player rejected the link.");
                    return;
                }

                if (kind.GetString() == "state" && root.TryGetProperty("state", out var state))
                {
                    if (root.TryGetProperty("viewportWidth", out var viewportWidth)) _webViewportWidth = viewportWidth.GetInt32();
                    if (root.TryGetProperty("viewportHeight", out var viewportHeight)) _webViewportHeight = viewportHeight.GetInt32();
                    _webPlayerState = state.GetInt32();
                    if(_webPlayerState is 1 or 2 or 5) _webVideoPaused=_webPlayerState is 2 or 5;
                    _webPlaybackReady = _webPlayerState is 1 or 2 or 5;
                    if (root.TryGetProperty("position", out var position))
                        _webPosition = position.GetDouble();
                    if (_transitionStartPaused ? state.GetInt32() is 2 or 5 : state.GetInt32() == 1)
                        QueueMediaTransitionReady(_webSourcePath ?? string.Empty);
                }
            }
            catch (JsonException)
            {
            }
        }

        public void ShowText(string? text, string? colorHex = null, double fontSize = 40, string? referenceText = null, string? referenceColorHex = null, double referenceFontSize = 40)
        {
            EnsureNotBlackout();

            if (string.IsNullOrEmpty(text) && string.IsNullOrEmpty(referenceText))
            {
                TextLayer.Visibility = Visibility.Collapsed;
                return;
            }

            SolidColorBrush mainBrush;
            try
            {
                mainBrush = !string.IsNullOrEmpty(colorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex)) : Brushes.White;
            }
            catch
            {
                mainBrush = Brushes.White;
            }

            SolidColorBrush refBrush;
            try
            {
                refBrush = !string.IsNullOrEmpty(referenceColorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(referenceColorHex)) : Brushes.White;
            }
            catch
            {
                refBrush = Brushes.White;
            }

            MainTextBlock.Foreground = mainBrush;
            _slideText              = text;
            _slideReference         = referenceText;
            _slideFontSize          = fontSize;
            _slideReferenceFontSize = referenceFontSize;
            _slideReferenceBrush    = refBrush;
            LayoutSlideText();

            // Do not stop video or hide video view here to allow text overlay
            BackgroundLayer.Visibility = Visibility.Visible;
            TextLayer.Visibility       = Visibility.Visible;
        }

        /// <summary>
        /// Fits the current slide into its safe box: the operator's font size when it fits, smaller only
        /// when needed (so even the largest font never spills off screen), with balanced line lengths.
        /// Full-screen text stays inside a title-safe margin (projectors often crop the edges); overlay text
        /// is limited to the upper/lower part of the screen.
        /// </summary>
        private void LayoutSlideText()
        {
            if (string.IsNullOrEmpty(_slideText) && string.IsNullOrEmpty(_slideReference)) return;

            double w = ActualWidth  > 0 ? ActualWidth  : 1920;
            double h = ActualHeight > 0 ? ActualHeight : 1080;

            if (!_isOverlay)
                TextBox.Padding = SlideTextLayout.SafeArea(new Size(w, h));

            var pad    = TextBox.Padding;
            var margin = TextBox.Margin;
            double areaHeight = _isOverlay ? h * 0.4 : h;
            var box = new Size(
                Math.Min(w, TextBox.MaxWidth) - pad.Left - pad.Right - margin.Left - margin.Right,
                areaHeight - pad.Top - pad.Bottom - margin.Top - margin.Bottom);

            SlideTextLayout.Apply(MainTextBlock, _slideText, _slideFontSize,
                                  _slideReference, _slideReferenceFontSize, _slideReferenceBrush, box);
        }

        public void SetTextAlignment(VerticalAlignment alignment)
        {
            TextBox.VerticalAlignment = alignment;
            if (TextBox.Background != Brushes.Transparent)
            {
                if (alignment == VerticalAlignment.Top)
                    TextBox.Margin = new Thickness(0, 60, 0, 0);
                else if (alignment == VerticalAlignment.Bottom)
                    TextBox.Margin = new Thickness(0, 0, 0, 60);
                else
                    TextBox.Margin = new Thickness(0);
            }
        }

        public void SetOverlayStyle(bool isOverlay)
        {
            _isOverlay = isOverlay;
            if (isOverlay)
            {
                TextBox.Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)); // Translucent black
                TextBox.CornerRadius = new CornerRadius(12);
                TextBox.HorizontalAlignment = HorizontalAlignment.Center;
                if (TextBox.VerticalAlignment == VerticalAlignment.Top)
                    TextBox.Margin = new Thickness(0, 60, 0, 0);
                else if (TextBox.VerticalAlignment == VerticalAlignment.Bottom)
                    TextBox.Margin = new Thickness(0, 0, 0, 60);
                else
                    TextBox.Margin = new Thickness(0);
                TextBox.Padding = new Thickness(40, 20, 40, 20);
                TextBox.MaxWidth = ActualWidth > 0 ? ActualWidth * 0.8 : 1200; // Limit width
            }
            else
            {
                TextBox.Background = Brushes.Transparent;
                TextBox.CornerRadius = new CornerRadius(0);
                TextBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                TextBox.Margin = new Thickness(0);
                TextBox.Padding = new Thickness(96, 64, 96, 64); // refined to a title-safe margin per screen in LayoutSlideText
                TextBox.MaxWidth = double.PositiveInfinity;
            }
        }

        // ── Ticker / scrolling text ───────────────────────────────────────────

        /// <summary>
        /// Starts a right-to-left scrolling ticker at the bottom of the screen.
        /// Loops continuously until <see cref="StopScrolling"/> is called.
        /// </summary>
        public void ShowScrollingText(string text, string? colorHex = null)
        {
            EnsureNotBlackout();

            if (string.IsNullOrWhiteSpace(text))
            {
                StopScrolling();
                return;
            }

            TickerTextBlock.Text = "   " + text + "   ";   // padding so text enters/exits cleanly

            SolidColorBrush brush;
            try { brush = !string.IsNullOrEmpty(colorHex) ? new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex)) : Brushes.White; }
            catch { brush = Brushes.White; }
            TickerTextBlock.Foreground = brush;

            TickerLayer.Visibility = Visibility.Visible;

            // Force layout so we can measure the text width
            TickerTextBlock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double textWidth = TickerTextBlock.DesiredSize.Width;
            double canvasWidth = ActualWidth > 0 ? ActualWidth : 1920;

            // Start from right edge, scroll to fully off the left edge
            double fromX = canvasWidth;
            double toX   = -textWidth;

            // Pixels per second — scale with length for readability (200–350 px/s)
            double speed  = Math.Clamp(textWidth / 12.0, 200, 350);
            double duration = Math.Abs(fromX - toX) / speed;

            // Kill previous animation cleanly
            TickerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            TickerTranslate.X = fromX;

            _tickerAnim = new DoubleAnimation
            {
                From           = fromX,
                To             = toX,
                Duration       = TimeSpan.FromSeconds(duration),
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = null
            };

            TickerTranslate.BeginAnimation(TranslateTransform.XProperty, _tickerAnim);
        }

        /// <summary>Stops and hides the scrolling ticker.</summary>
        public void StopScrolling()
        {
            TickerTranslate.BeginAnimation(TranslateTransform.XProperty, null);
            _tickerAnim = null;
            TickerLayer.Visibility = Visibility.Collapsed;
            // Note: _scrollModeActive mirrors the operator's "Scroll" checkbox and is
            // intentionally left untouched so the next overlay honours it.
        }

        /// <summary>
        /// Convenience toggle: when <paramref name="scroll"/> is true the next
        /// <see cref="ShowText"/> call will be redirected to <see cref="ShowScrollingText"/>.
        /// </summary>
        public bool ScrollModeActive
        {
            get => _scrollModeActive;
            set => _scrollModeActive = value;
        }

        /// <summary>
        /// Smart dispatcher: sends to scrolling ticker when scroll mode is on,
        /// otherwise shows static text at the current alignment position.
        /// </summary>
        public void ShowOverlayText(string text, string? colorHex = null)
        {
            if (_scrollModeActive)
                ShowScrollingText(text, colorHex);
            else
                ShowText(text, colorHex);
        }

        /// <summary>Clears both static overlay and ticker.</summary>
        public void ClearOverlay()
        {
            TextLayer.Visibility = Visibility.Collapsed;
            StopScrolling();
        }

        /// <summary>When true the output video restarts automatically on end.</summary>
        public bool LoopEnabled { get; set; }

        /// <summary>Plays a video file on the output screen.</summary>
        public void PlayVideo(string filePath) => PlayVideo(filePath, -1, false);

        /// <summary>
        /// Plays a video file on the output screen. For web links, <paramref name="startSeconds"/>
        /// makes the audience screen start at the position already showing in Multiview, and
        /// <paramref name="startPaused"/> keeps it on that frame until the operator resumes.
        /// </summary>
        public void PlayVideo(string filePath, double startSeconds, bool startPaused)
        {
            ++_routedSeekRequest;_routedSeekPending=false;
            EnsureNotBlackout();
            VideoAudioRouting.Load();
            bool routedLocal = !filePath.Contains("://") && VideoAudioRouting.Selected.Id.Length>0;
            _routedLocalPath = routedLocal ? filePath : null;
            if(routedLocal)
            {
                if(!VideoAudioRouting.Enumerate().Any(d=>d.Id==VideoAudioRouting.Selected.Id)) { FailMediaTransition("The selected video audio output is disconnected."); return; }
                StopWebVideo(); VideoView.Stop(); VideoView.Visibility=Visibility.Collapsed;
                _routedStart=Math.Max(0,startSeconds); _routedPaused=startPaused; _localStartPaused=startPaused;
                EnsureCapturePlayer();
                if(_libVLC==null || _vlcMediaPlayer==null) { FailMediaTransition("Video player unavailable."); return; }
                VlcVideoView.Visibility=Visibility.Visible; ReparentOverlays(true);
                using var media=new Media(_libVLC,filePath,FromType.FromPath);
                media.AddOption(":start-time="+Math.Max(0,startSeconds).ToString(CultureInfo.InvariantCulture));
                _vlcMediaPlayer.Mute=_playbackMuted; _vlcMediaPlayer.Play(media); return;
            }
            
            if (filePath.StartsWith("dshow://", StringComparison.OrdinalIgnoreCase))
            {
                EnsureCapturePlayer();
                StopWebVideo();
                VideoView.Visibility = Visibility.Collapsed;
                if (_libVLC != null && _vlcMediaPlayer != null)
                {
                    VlcVideoView.Visibility = Visibility.Visible;
                    ReparentOverlays(true);
                    var media = new Media(_libVLC, filePath, FromType.FromLocation);
                    
                    // For DirectShow, ensure we specify the video device if possible
                    if (filePath.Equals("dshow://", StringComparison.OrdinalIgnoreCase))
                    {
                        media.AddOption(":dshow-vdev=Blackmagic Design");
                    }

                    // Aggressive low-latency options to eliminate feed lag
                    media.AddOption(":network-caching=0");
                    media.AddOption(":live-caching=0");
                    media.AddOption(":file-caching=0");
                    media.AddOption(":clock-jitter=0");
                    media.AddOption(":clock-synchro=0");
                    media.AddOption(":no-audio");               // suppress audio from capture card
                    media.AddOption(":drop-late-frames");        // drop frames instead of buffering late ones
                    media.AddOption(":skip-frames");             // skip non-reference frames under load
                    media.AddOption(":real-rtsp-time-offset=0"); // no offset in real-time mode
                    media.AddOption(":avcodec-hw=any");          // enable hardware decoding if available

                    _vlcMediaPlayer.Play(media);
                }
            }
            else if (filePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || filePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                _ = PlayWebVideoAsync(filePath, startSeconds, startPaused);
            }
            else
            {
                StopWebVideo();
                _vlcMediaPlayer?.Stop();
                VlcVideoView.Visibility = Visibility.Collapsed;
                ReparentOverlays(false);
                VideoView.Visibility  = Visibility.Visible;
                var source = new Uri(filePath, UriKind.Absolute);
                bool cached = VideoView.Source == source && VideoView.NaturalDuration.HasTimeSpan;
                VideoView.ScrubbingEnabled = cached && VideoView.HasVideo;
                VideoView.MediaEnded -= VideoView_MediaEnded; // avoid duplicate subscription
                VideoView.MediaEnded += VideoView_MediaEnded;

                // Remember the Multiview tile's position and paused state for the MediaOpened
                // handler; it is applied as soon as the file has seekable metadata.
                _localStartSeconds = startSeconds;
                _localStartPaused = startPaused;
                VideoView.MediaOpened -= VideoView_MediaOpened_ApplyStart;
                VideoView.MediaOpened += VideoView_MediaOpened_ApplyStart;

                if (cached)
                {
                    VideoView.Play();
                    VideoView_MediaOpened_ApplyStart(VideoView, new RoutedEventArgs());
                    QueueMediaTransitionReady(filePath);
                }
                else
                {
                    VideoView.Source = source;
                    VideoView.Play();
                }
            }
        }

        private async Task PlayWebVideoAsync(string filePath, double startSeconds, bool startPaused)
        {
            var request = ++_webPlaybackRequest;

            try
            {
                VideoView.Visibility = Visibility.Collapsed;
                VideoView.Stop();
                _vlcMediaPlayer?.Stop();
                VlcVideoView.Visibility = Visibility.Collapsed;
                ReparentOverlays(false);

                // Identity ignores the start offset: the same link keeps its loaded page and is
                // merely seeked, so switching from a tile does not reload or restart the stream.
                string identity = YouTubePlayer.CreatePlaybackUri(filePath, autoPlay: true, muted: false).AbsoluteUri;
                var playbackUri = YouTubePlayer.CreatePlaybackUri(filePath, autoPlay: !startPaused, muted: false, startSeconds);
                var playbackUriText = playbackUri.AbsoluteUri;

                bool sameLink = _webPlaybackReady
                    && WebView.CoreWebView2 != null
                    && string.Equals(_webLinkIdentity, identity, StringComparison.Ordinal);

                OutputDiagnostics.Write(
                    $"PlayVideo visible={IsVisible} sameLink={sameLink} paused={_webVideoPaused} " +
                    $"start={startSeconds:F1} startPaused={startPaused} uri={playbackUriText}");

                // Same link that is already loaded: bring the page back and continue from the
                // position showing in Multiview instead of reloading it.
                if (sameLink)
                {
                    _webPlayerState = -1;
                    if (startSeconds >= 0)
                        SendWebPlayerCommand("seekTo", (int)Math.Floor(startSeconds));

                    _webSourcePath = filePath;

                    if (!IsVisible)
                    {
                        // No audience screen right now; keep it paused and resume as soon as the
                        // output window is shown again.
                        _webVideoPaused = true;
                        _webResumeWhenShown = !startPaused;
                        if (!startPaused)
                            SendWebPlayerCommand("pause");
                        WebView.Visibility = Visibility.Collapsed;
                        return;
                    }

                    WebView.Visibility = Visibility.Visible;
                    _webVideoPaused     = startPaused;
                    _webResumeWhenShown = false;
                    SendWebPlayerCommand(startPaused ? "pause" : "play");
                    await Task.Delay(200);
                    if (request == _webPlaybackRequest)
                        QueueMediaTransitionReady(filePath);
                    return;
                }

                _webSourcePath         = filePath;
                _webPlayerUri          = playbackUriText;
                _webLinkIdentity       = identity;
                _webQuality            = "Not reported by the player";
                _webVideoReady         = false;
                _webPlaybackReady      = false;
                _webVideoPaused        = startPaused;
                _webResumeWhenShown    = false;

                // A hidden output window has no usable WebView2 host yet. Remember the link and
                // load it as soon as the window is shown on a screen (see PrepareForDisplayAsync).
                if (!IsVisible)
                {
                    OutputDiagnostics.Write("PlayVideo deferred: output window is hidden");
                    _webResumeWhenShown = !startPaused;
                    WebView.Visibility = Visibility.Collapsed;
                    return;
                }

                await ShowWebVideoAsync(playbackUriText, request);
            }
            catch (Exception ex)
            {
                if (request != _webPlaybackRequest)
                    return;

                WebView.Visibility = Visibility.Collapsed;
                FailMediaTransition("The web video could not be opened.");
                OutputDiagnostics.Write($"PlayVideo failed: {ex}");
                System.Diagnostics.Debug.WriteLine($"Unable to play web video: {ex.Message}");
            }
        }

        /// <summary>
        /// Called whenever the audience window is shown on a screen. Initialises the browser
        /// while the window is visible and loads any link that was requested while the window
        /// was hidden (for example before the second monitor was connected).
        /// </summary>
        public async Task PrepareForDisplayAsync()
        {
            if (!IsVisible || string.IsNullOrEmpty(_webPlayerUri))
                return;

            try
            {
                OutputDiagnostics.Write(
                    $"PrepareForDisplay bounds={Left:0},{Top:0} size={ActualWidth:0}x{ActualHeight:0} " +
                    $"uri={_webPlayerUri ?? "-"} navigated={_webNavigatedUri ?? "-"}");

                await EnsureWebViewAsync();
                _prepareRetries = 0;
                if (!IsVisible || WebView.CoreWebView2 == null || string.IsNullOrEmpty(_webPlayerUri))
                    return;

                if (!string.Equals(_webNavigatedUri, _webPlayerUri, StringComparison.Ordinal))
                {
                    await ShowWebVideoAsync(_webPlayerUri, _webPlaybackRequest);
                    return;
                }

                WebView.Visibility = Visibility.Visible;
                if (_webVideoPaused && _webResumeWhenShown)
                {
                    _webResumeWhenShown = false;
                    _webVideoPaused = false;
                    SendWebPlayerCommand("play");
                }
                else if (!_webVideoPaused)
                {
                    SendWebPlayerCommand("play");
                }
            }
            catch (Exception ex)
            {
                OutputDiagnostics.Write($"PrepareForDisplay failed: {ex}");
                System.Diagnostics.Debug.WriteLine($"Unable to prepare the web player: {ex.Message}");

                // The output window can be shown during startup, before WPF's message loop is
                // running, and WebView2 refuses to initialise then. Queue a bounded retry so the
                // player comes up by itself once the loop starts instead of waiting for a click.
                if (IsVisible && _prepareRetries++ < 3)
                {
                    _ = Dispatcher.BeginInvoke(
                        new Action(() => _ = PrepareForDisplayAsync()),
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }

        private async Task ShowWebVideoAsync(string playbackUri, int request)
        {
            await EnsureWebViewAsync();
            if (request != _webPlaybackRequest || !IsVisible || WebView.CoreWebView2 == null)
            {
                OutputDiagnostics.Write(
                    $"ShowWebVideo skipped (stale={request != _webPlaybackRequest} visible={IsVisible} core={WebView.CoreWebView2 != null})");
                return;
            }

            var webView = WebView.CoreWebView2;
            WebViewRuntime.Configure(webView);

            if (string.Equals(_webNavigatedUri, playbackUri, StringComparison.Ordinal))
                return;

            _webNavigatedUri = playbackUri;
            _webVideoReady   = false;
            _webPlaybackReady = false;
            WebView.Visibility = Visibility.Visible;
            OutputDiagnostics.Write($"Navigating {playbackUri}");
            webView.Navigate(playbackUri);
        }

        private Task EnsureWebViewAsync()
        {
            if (WebView.CoreWebView2 != null)
            {
                WebViewRuntime.Configure(WebView.CoreWebView2);
                return VideoAudioRouting.PrepareBrowserAsync(WebView.CoreWebView2);
            }

            return _webViewInitTask ??= InitializeWebViewAsync();
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                var environment = await WebViewRuntime.GetEnvironmentAsync();
                await WebView.EnsureCoreWebView2Async(environment);
                if (WebView.CoreWebView2 != null)
                {
                    WebViewRuntime.Configure(WebView.CoreWebView2);
                    await VideoAudioRouting.PrepareBrowserAsync(WebView.CoreWebView2);
                    WebView.CoreWebView2.IsMuted = _playbackMuted || !VideoAudioRouting.BrowserReady;
                    WebView.CoreWebView2.ProcessFailed += (_, e) =>
                        OutputDiagnostics.Write($"WebView2 process failed: {e.ProcessFailedKind}");
                    OutputDiagnostics.Write("WebView2 initialised on output window");
                }
            }
            catch (Exception ex)
            {
                _webViewInitTask = null;
                OutputDiagnostics.Write($"WebView2 initialisation failed: {ex}");
                throw;
            }
        }

        private void WebView_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            string? current;
            try { current = WebView.CoreWebView2?.Source; }
            catch { current = null; }

            OutputDiagnostics.Write(
                $"NavigationCompleted success={e.IsSuccess} error={e.WebErrorStatus} source={current}");

            if (!e.IsSuccess || string.IsNullOrEmpty(_webPlayerUri))
            {
                if (!e.IsSuccess && _transitionSource?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true)
                    FailMediaTransition("The video page failed to load.");
                return;
            }

            if (!string.Equals(current, _webPlayerUri, StringComparison.OrdinalIgnoreCase))
                return;

            _webVideoReady = true;
            if (!IsVisible)
            {
                _webResumeWhenShown = true;
                _webVideoPaused = true;
                SendWebPlayerCommand("pause");
                return;
            }

            WebView.Visibility = Visibility.Visible;
            ApplyPendingWebPlayback();
            if (_webSourcePath != null && !YouTubePlayer.IsYouTubeLink(_webSourcePath))
            {
                _webPlaybackReady = true;
                QueueMediaTransitionReady(_webSourcePath);
            }
        }

        private void OnOutputVisibilityChanged()
        {
            OutputDiagnostics.Write($"OutputWindow visibility changed: visible={IsVisible}");

            if (IsVisible)
            {
                _ = PrepareForDisplayAsync();
                return;
            }

            // Keep the stream's position, but don't let audio keep playing behind the operator's
            // back when the second screen is unplugged. It resumes when the window comes back.
            if (_webVideoReady && !_webVideoPaused)
            {
                _webResumeWhenShown = true;
                _webVideoPaused = true;
                SendWebPlayerCommand("pause");
            }
        }

        private void VideoView_MediaEnded(object sender, RoutedEventArgs e)
        {
            if (LoopEnabled)
            {
                VideoView.Position = TimeSpan.Zero;
                VideoView.Play();
            }
        }

        public void PauseVideo()
        {
            _localStartPaused=true; _routedPaused=true;
            if(_routedSeekPending) return;
            if (_webVideoReady)
            {
                _webVideoPaused = true;
                _webResumeWhenShown = false;
                SendWebPlayerCommand("pause");
                return;
            }

            VideoView.Pause();
            _vlcMediaPlayer?.SetPause(true);
        }
        public void ResumeVideo()
        {
            if(!VideoAudioRouting.IsAvailable()) return;
            if(_videoRouteLost) { _videoRouteLost=false; SetPlaybackMuted(_mutedBeforeRouteLoss); }
            _localStartPaused=false; _routedPaused=false;
            if(_routedSeekPending) return;
            if (_webVideoReady && WebView.Visibility == Visibility.Visible)
            {
                _webVideoPaused = false;
                _webResumeWhenShown = false;
                SendWebPlayerCommand("play");
                return;
            }

            VideoView.Play();
            if (_vlcMediaPlayer?.State == VLCState.Paused) _vlcMediaPlayer?.Play();
        }

        /// <summary>
        /// Keeps the audience screen aligned with the Multiview tile: seeks (when a position is
        /// supplied) and then plays or pauses. The tile drives this, so pausing it pauses the
        /// audience screen at the same point and resuming continues from there.
        /// </summary>
        public void SyncWebPlayback(double positionSeconds, bool play)
        {
            if (positionSeconds >= 0)
                _pendingWebPosition = positionSeconds;
            _pendingWebPlay = play;
            _webVideoPaused = !play;
            _webResumeWhenShown = false;

            if (!_webVideoReady || WebView.CoreWebView2 == null)
            {
                OutputDiagnostics.Write(
                    $"SyncWebPlayback queued ready={_webVideoReady} position={positionSeconds:F1} play={play}");
                return;
            }

            ApplyPendingWebPlayback();

            OutputDiagnostics.Write($"SyncWebPlayback position={positionSeconds:F1} play={play}");
        }

        private void ApplyPendingWebPlayback()
        {
            if (WebView.CoreWebView2 == null)
                return;

            double position = _pendingWebPosition;
            bool play = _pendingWebPlay ?? !_webVideoPaused;
            _pendingWebPosition = -1;
            _pendingWebPlay = null;

            if (position >= 0)
            {
                string amount = position.ToString("0.###", CultureInfo.InvariantCulture);
                _ = WebView.CoreWebView2.ExecuteScriptAsync(
                    $"window.goPresenterSync && window.goPresenterSync({amount}, {(play ? "true" : "false")});");
            }
            else
                SendWebPlayerCommand(play ? "play" : "pause");

            _webVideoPaused = !play;
        }

        /// <summary>
        /// Mirrors a local-video Multiview tile to the audience screen. The MediaElement layer
        /// only accepts a seek while it is the visible source, so ignore it during a picture.
        /// </summary>
        public void SyncLocalPlayback(double positionSeconds, bool play)
        {
            if(_routedLocalPath!=null && _vlcMediaPlayer!=null) { _routedStart=-1; _routedPaused=!play; _localStartPaused=!play; _ = SeekRoutedVideoAsync(positionSeconds>=0?positionSeconds:PlaybackSeconds); return; }
            if (VideoView.Visibility != Visibility.Visible)
            {
                OutputDiagnostics.Write("SyncLocalPlayback skipped: local video layer hidden");
                return;
            }

            // Go Live applies the tile position asynchronously on MediaOpened. If the operator
            // pauses/seeks before that, update the pending start instead of racing the load.
            if (_localStartSeconds >= 0)
            {
                _localStartSeconds = positionSeconds;
                _localStartPaused = !play;
                OutputDiagnostics.Write(
                    $"SyncLocalPlayback pending position={positionSeconds:F1} play={play}");
                return;
            }

            if (positionSeconds >= 0)
            {
                double target = positionSeconds;
                var duration = VideoView.NaturalDuration;
                if (duration.HasTimeSpan && duration.TimeSpan.TotalSeconds > 1)
                    target = Math.Min(target, duration.TimeSpan.TotalSeconds - 1);

                try { VideoView.Position = TimeSpan.FromSeconds(Math.Max(0, target)); } catch { }
            }

            if (play)
                VideoView.Play();
            else
                VideoView.Pause();

            OutputDiagnostics.Write($"SyncLocalPlayback position={positionSeconds:F1} play={play}");
            if (VideoView.Source != null)
                QueueMediaTransitionReady(VideoView.Source.LocalPath);
        }

        private void VideoView_MediaOpened_ApplyStart(object? sender, RoutedEventArgs e)
        {
            VideoView.MediaOpened -= VideoView_MediaOpened_ApplyStart;
            VideoView.ScrubbingEnabled = VideoView.HasVideo;

            if (_localStartSeconds >= 0)
            {
                double target = _localStartSeconds;
                var duration = VideoView.NaturalDuration;
                if (duration.HasTimeSpan && duration.TimeSpan.TotalSeconds > 1)
                    target = Math.Min(target, duration.TimeSpan.TotalSeconds - 1);

                try { VideoView.Position = TimeSpan.FromSeconds(Math.Max(0, target)); } catch { }
            }

            if (_localStartPaused)
                VideoView.Pause();

            OutputDiagnostics.Write(
                $"Local video start applied start={_localStartSeconds:F1} paused={_localStartPaused}");
            _localStartSeconds = -1;
            _localStartPaused = false;
        }
        public void SeekVideo(TimeSpan offset)
        {
            if(_routedLocalPath!=null) { SetVideoPosition(VideoPosition+offset); return; }
            if (_webVideoReady && WebView.Visibility == Visibility.Visible)
            {
                SendWebPlayerCommand("seek", offset.TotalSeconds);
                return;
            }

            var newPos = VideoView.Position + offset;
            VideoView.Position = newPos < TimeSpan.Zero ? TimeSpan.Zero : newPos;
        }
        public void SetVideoPosition(TimeSpan position)
        {
            if(_routedLocalPath!=null && _vlcMediaPlayer!=null) { _ = SeekRoutedVideoAsync(Math.Max(0,position.TotalSeconds)); return; }
            if (_webVideoReady && WebView.Visibility == Visibility.Visible)
            {
                SendWebPlayerCommand("seekTo", position < TimeSpan.Zero ? 0 : position.TotalSeconds);
                return;
            }

            VideoView.Position = position < TimeSpan.Zero ? TimeSpan.Zero : position;
        }
        public TimeSpan VideoPosition => _routedLocalPath!=null ? TimeSpan.FromSeconds(PlaybackSeconds) : VideoView.Position;

        /// <summary>True while a browser video is the visible content on the output.</summary>
        public bool IsWebVideoActive => _webVideoReady && WebView.Visibility == Visibility.Visible;

        /// <summary>True when a browser video is loaded, even if it is paused behind a picture.</summary>
        public bool HasWebVideo => _webVideoReady;
        public bool WebPlaybackPaused => _webVideoPaused;
        public string? WebSourcePath => _webSourcePath;
        
        /// <summary>Sets the background image behind the text layer.</summary>
        public void SetBackground(ImageSource? source, Stretch stretch = Stretch.UniformToFill)
        {
            DismissMediaTransition();
            HideVideoPreservingWeb();
            BackgroundLayer.Visibility = Visibility.Visible;

            if (source is null)
            {
                BackgroundImage.Visibility = Visibility.Collapsed;
                BackgroundBrush.Color      = Colors.Black;
            }
            else
            {
                BackgroundImage.Source     = source;
                BackgroundImage.Stretch    = stretch;
                BackgroundImage.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// Clears all content layers. The blackout overlay is deliberately left alone:
        /// blackout is toggled independently by the operator and must stay in sync with
        /// the Blackout button state.
        /// </summary>
        public void Clear()
        {
            DismissMediaTransition();
            HideVideoPreservingWeb();
            StopScrolling();
            _slideText = _slideReference = null;
            MainTextBlock.Inlines.Clear();
            MainTextBlock.Text         = string.Empty;
            TextLayer.Visibility       = Visibility.Collapsed;
            BackgroundImage.Visibility = Visibility.Collapsed;
            BackgroundBrush.Color      = Colors.Black;
            VideoView.Visibility       = Visibility.Collapsed;
        }

        /// <summary>Activates the blackout overlay (instant blank screen or custom image/logo).</summary>
        public void Blackout()
        {
            DismissMediaTransition();
            ApplyBlackoutImage();
            BlackoutOverlay.Visibility = Visibility.Visible;

            // WebView2 is a native HWND: WPF cannot draw the overlay above it. Hide the browser
            // layer instead, keeping the page loaded so playback continues underneath.
            if (_webVideoReady && WebView.Visibility == Visibility.Visible)
            {
                _webHiddenByBlackout = true;
                WebView.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>Removes the blackout overlay without changing any content.</summary>
        public void ResumeFromBlackout()
        {
            BlackoutOverlay.Visibility = Visibility.Collapsed;
            BlackoutImage.Source       = null;
            BlackoutImage.Visibility   = Visibility.Collapsed;

            if (_webHiddenByBlackout && _webVideoReady)
            {
                _webHiddenByBlackout = false;
                WebView.Visibility = Visibility.Visible;
            }
        }

        private void ApplyBlackoutImage()
        {
            var imageSource = BlackScreenService.GetBlackoutImageSource();
            if (imageSource != null)
            {
                BlackoutImage.Source     = imageSource;
                BlackoutImage.Stretch    = BlackScreenService.GetStretch();
                BlackoutImage.Visibility = Visibility.Visible;
            }
            else
            {
                BlackoutImage.Source     = null;
                BlackoutImage.Visibility = Visibility.Collapsed;
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        /// <summary>
        /// Stops the local media players and hides any embedded video without navigating the
        /// browser away. A paused YouTube page keeps its position and can be resumed by calling
        /// <see cref="PlayVideo"/> with the same link.
        /// </summary>
        private void HideVideoPreservingWeb()
        {
            ++_routedSeekRequest;_routedSeekPending=false;
            try
            {
                HideLocalVideo();

                if (_webVideoReady)
                {
                    if (!_webVideoPaused)
                    {
                        // Remember the operator's intent: returning to the link resumes playback.
                        _webResumeWhenShown = true;
                        _webVideoPaused = true;
                        SendWebPlayerCommand("pause");
                    }
                    WebView.Visibility = Visibility.Collapsed;
                    _webHiddenByBlackout = false;
                }

                ReparentOverlays(false);
            }
            catch { }
        }

        private void HideLocalVideo()
        {
            try
            {
                VideoView.Stop();
                VideoView.Close();
                VideoView.Source = null;
                VideoView.Visibility = Visibility.Collapsed;

                if (_vlcMediaPlayer != null && _vlcMediaPlayer.IsPlaying)
                {
                    _vlcMediaPlayer.Stop();
                }
                VlcVideoView.Visibility = Visibility.Collapsed;
                ReparentOverlays(false);
            }
            catch { }
        }

        private void StopWebVideo()
        {
            _webPlaybackRequest++;

            try
            {
                if (WebView.CoreWebView2 != null)
                {
                    _ = WebView.CoreWebView2.ExecuteScriptAsync(
                        "window.goPresenterControl && window.goPresenterControl('stop');");
                    WebView.CoreWebView2.Navigate("about:blank");
                }
            }
            catch { }

            WebView.Visibility = Visibility.Collapsed;
            _webSourcePath    = null;
            _webPlayerUri     = null;
            _webNavigatedUri  = null;
            _webLinkIdentity  = null;
            _webVideoReady    = false;
            _webPlaybackReady = false;
            _webVideoPaused   = false;
            _webResumeWhenShown = false;
            _webHiddenByBlackout = false;
            _pendingWebPosition = -1;
            _pendingWebPlay = null;
        }

        private void SendWebPlayerCommand(string command, double seconds = 0)
        {
            if (WebView.CoreWebView2 == null)
                return;

            string amount = double.IsFinite(seconds)
                ? seconds.ToString("0.###", CultureInfo.InvariantCulture)
                : "0";
            _ = WebView.CoreWebView2.ExecuteScriptAsync(
                $"window.goPresenterControl && window.goPresenterControl('{command}', {amount});");
        }

        private void EnsureNotBlackout()
        {
            if (BlackoutOverlay.Visibility == Visibility.Visible)
            {
                BlackoutOverlay.Visibility = Visibility.Collapsed;
                BlackoutImage.Source       = null;
                BlackoutImage.Visibility   = Visibility.Collapsed;
            }

            if (_webHiddenByBlackout && _webVideoReady)
            {
                _webHiddenByBlackout = false;
                WebView.Visibility = Visibility.Visible;
            }
        }

        private void ReparentOverlays(bool toVlc)
        {
            if (OverlayContainer == null) return;
            
            if (toVlc)
            {
                if (OverlayContainer.Parent == RootGrid)
                {
                    RootGrid.Children.Remove(OverlayContainer);
                    VlcVideoView.Content = OverlayContainer;
                }
            }
            else
            {
                if (OverlayContainer.Parent == VlcVideoView)
                {
                    VlcVideoView.Content = null;
                    RootGrid.Children.Add(OverlayContainer);
                    System.Windows.Controls.Panel.SetZIndex(OverlayContainer, 999);
                }
            }
        }
    }
}
