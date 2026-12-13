using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GoPresenter.Helpers;
using GoPresenter.Models;
using Microsoft.Win32;

namespace GoPresenter.Views
{
    /// <summary>
    /// Modal dialog for adding or editing a <see cref="MediaItem"/>.
    /// • Tracks unsaved changes and warns when the user closes via ✕.
    /// • Ctrl+S saves without clicking the button.
    /// After <see cref="ShowDialog"/> the caller reads <see cref="Result"/>.
    /// </summary>
    public partial class MediaEditDialog : Window
    {
        /// <summary>The item produced or modified by this dialog. Null if cancelled.</summary>
        public MediaItem? Result { get; private set; }

        private readonly MediaItem _working;
        private readonly bool      _isEditMode;

        // Snapshots of field values at open-time – dirty tracking.
        private string _snapFilePath    = string.Empty;
        private string _snapDisplayName = string.Empty;

        private bool _isDirty;
        private bool _saveTriggered;

        // ── Construction ──────────────────────────────────────────────────────

        // True when opened from the PPT section: wording and the file picker target presentations.
        private readonly bool _forPresentation;

        /// <summary>Opens the dialog to add a brand-new media item (or presentation).</summary>
        public MediaEditDialog(Window owner, bool forPresentation = false)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
            Owner            = owner;
            _forPresentation = forPresentation;
            Title            = forPresentation ? "Add Presentation" : "Add Media";
            _isEditMode      = false;
            _working         = new MediaItem();
            BtnSave.Content  = forPresentation ? "Add Presentation" : "Add Media";
            if (forPresentation)
                RunTip.Text = "Click Browse to choose a PowerPoint presentation (.pptx or .ppt).";
        }

        /// <summary>Opens the dialog to edit an existing media item (fields pre-filled).</summary>
        public MediaEditDialog(Window owner, MediaItem item, bool forPresentation = false)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
            Owner            = owner;
            _forPresentation = forPresentation;
            if (forPresentation)
                RunTip.Text = "Click Browse to choose a PowerPoint presentation (.pptx or .ppt).";
            Title       = $"Edit — {item.Label}";
            _isEditMode = true;
            _working    = new MediaItem
            {
                Id            = item.Id,
                FilePath      = item.FilePath,
                DisplayName   = item.DisplayName,
                MediaType     = item.MediaType,
                FileSizeBytes = item.FileSizeBytes,
                AddedAt       = item.AddedAt
            };
            BtnSave.Content = "Save Changes";
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);

            // Populate fields from the working copy
            TbFilePath.Text    = _working.FilePath;
            if (_working.MediaType == "link" || (_working.FilePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || _working.FilePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                TbFilePath.IsReadOnly = true;
            TbDisplayName.Text = _working.DisplayName;

            // In edit mode: populate info panel and enable Save immediately
            if (_isEditMode && !string.IsNullOrEmpty(_working.FilePath))
            {
                TbFullPath.Text = _working.FilePath;
                UpdateTypeDisplay(_working.MediaType);
                if (_working.MediaType == "link")
                    TbFileSize.Text = "—";
                else
                    UpdateSizeDisplay(_working.FileSizeBytes);
                BtnSave.IsEnabled = true;
            }

            // Snapshot AFTER population so programmatic fill doesn't mark dirty
            TakeSnapshot();
            _isDirty = false;

            // Wire dirty tracking
            TbDisplayName.TextChanged += (_, _) => MarkDirty();
            TbFilePath.TextChanged += (_, _) => { MarkDirty(); };

            // Ctrl+S keyboard shortcut
            var saveCmd = new RelayCommand(_ => TrySave());
            InputBindings.Add(new KeyBinding(saveCmd, Key.S, ModifierKeys.Control));

            TbDisplayName.Focus();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_saveTriggered || !_isDirty)
            {
                base.OnClosing(e);
                return;
            }

            var answer = MessageBox.Show(
                "You have unsaved changes.\n\nSave before closing?",
                "Unsaved Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (answer == MessageBoxResult.Yes)
            {
                if (!TrySave())
                    e.Cancel = true;
            }
            else if (answer == MessageBoxResult.Cancel)
            {
                e.Cancel = true;
            }

            base.OnClosing(e);
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private void TakeSnapshot()
        {
            _snapFilePath    = TbFilePath.Text;
            _snapDisplayName = TbDisplayName.Text;
        }

        private void MarkDirty()
        {
            _isDirty = TbFilePath.Text    != _snapFilePath
                    || TbDisplayName.Text != _snapDisplayName;
        }

        /// <summary>Updates the type badge (text + background colour).</summary>
        private void UpdateTypeDisplay(string mediaType)
        {
            var item = new MediaItem { MediaType = mediaType };
            TbDetectedType.Text = item.TypeIcon + "  " + mediaType.ToUpper();

            BorderType.Background = mediaType switch
            {
                "image" => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x27, 0x67, 0x49)),  // #276749
                "audio" => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x1A, 0x36, 0x5D)),  // #1A365D
                "presentation" => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x7B, 0x2C, 0xBF)),  // Purple
                "link"  => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0xC5, 0x30, 0x2B)),  // Red
                "feed"  => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x31, 0x82, 0xCE)),  // Blue
                _       => new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromRgb(0x0F, 0x34, 0x60))   // #0F3460
            };
        }

        private void UpdateSizeDisplay(long bytes)
        {
            var tmp = new MediaItem { FileSizeBytes = bytes };
            TbFileSize.Text = tmp.FileSizeDisplay;
        }

        private bool Validate()
        {
            if (string.IsNullOrWhiteSpace(TbFilePath.Text))
            {
                MessageBox.Show("Please select a media file or add a video link.", "Validation",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        /// <summary>Validates and saves. Returns true if saved successfully.</summary>
        private bool TrySave()
        {
            if (!Validate()) return false;

            var path = TbFilePath.Text.Trim();
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                _working.FilePath = path;
                if (_working.MediaType != "link")
                    _working.MediaType = "link";
                _working.FileSizeBytes = 0;
            }
            else
            {
                _working.FilePath = path;
            }
            _working.DisplayName = TbDisplayName.Text.Trim();

            Result         = _working;
            _saveTriggered = true;
            DialogResult   = true;
            Close();
            return true;
        }

        // ── Button handlers ───────────────────────────────────────────────────

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = _forPresentation
                ? new OpenFileDialog
                {
                    Title  = "Select a Presentation",
                    Filter = "PowerPoint Presentations|*.pptx;*.ppt|All Files|*.*"
                }
                : new OpenFileDialog
                {
                    Title  = "Select a Media File",
                    Filter = "Media Files|*.mp4;*.avi;*.mkv;*.mov;*.wmv;*.flv;*.webm;" +
                             "*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp;*.tiff;" +
                             "*.mp3;*.wav;*.ogg;*.flac;*.aac;*.m4a;*.ppt;*.pptx|All Files|*.*"
                };

            if (dlg.ShowDialog(this) != true) return;

            var path = dlg.FileName;

            // Detect type & size
            var type     = MediaItem.DetectType(path);
            var fileInfo = new FileInfo(path);
            var size     = fileInfo.Exists ? fileInfo.Length : 0L;

            // Update working copy
            _working.FilePath      = path;
            _working.MediaType     = type;
            _working.FileSizeBytes = size;
            _working.AddedAt       = DateTime.UtcNow;

            // Update UI
            TbFilePath.IsReadOnly = true;
            TbFilePath.Text = path;
            TbFullPath.Text = path;
            UpdateTypeDisplay(type);
            UpdateSizeDisplay(size);

            // Auto-fill display name only if currently empty
            if (string.IsNullOrWhiteSpace(TbDisplayName.Text))
                TbDisplayName.Text = Path.GetFileNameWithoutExtension(path);

            BtnSave.IsEnabled = true;
            MarkDirty();
        }

        private void BtnAddLink_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Simple input dialog for video link
                string input = "";
                try
                {
                    input = Microsoft.VisualBasic.Interaction.InputBox(
                        "Paste a video link (YouTube, Vimeo, direct video URL, etc.):",
                        "Add Video Link",
                        "https://");
                }
                catch
                {
                    // Fallback for environments where VB InputBox is not supported
                    var dlg = new Window
                    {
                        Title = "Add Video Link",
                        Width = 450,
                        Height = 150,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Owner = this,
                        ResizeMode = ResizeMode.NoResize,
                        Background = System.Windows.Media.Brushes.White
                    };
                    var stack = new StackPanel { Margin = new Thickness(10) };
                    stack.Children.Add(new TextBlock { Text = "Paste a video link:", Margin = new Thickness(0,0,0,5) });
                    var tb = new TextBox { Text = "https://", Margin = new Thickness(0,0,0,10) };
                    stack.Children.Add(tb);
                    var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                    var ok = new Button { Content = "OK", Width = 60, Margin = new Thickness(0,0,5,0), IsDefault = true };
                    var cancel = new Button { Content = "Cancel", Width = 60, IsCancel = true };
                    ok.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
                    cancel.Click += (_, _) => { dlg.DialogResult = false; dlg.Close(); };
                    panel.Children.Add(ok);
                    panel.Children.Add(cancel);
                    stack.Children.Add(panel);
                    dlg.Content = stack;
                    tb.Focus();
                    tb.SelectAll();
                    if (dlg.ShowDialog() == true)
                        input = tb.Text;
                    else
                        input = "";
                }
                if (string.IsNullOrWhiteSpace(input)) return;
                var url = input.Trim();

                // Basic validation
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    MessageBox.Show("Please enter a valid http(s) URL.", "Invalid Link", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // For YouTube and other streaming links, store as link type
                _working.FilePath = url;
                _working.MediaType = "link";
                _working.FileSizeBytes = 0;
                _working.AddedAt = DateTime.UtcNow;

                TbFilePath.IsReadOnly = true;
                TbFilePath.Text = url;
                TbFullPath.Text = url;
                UpdateTypeDisplay("link");

                TbFileSize.Text = "—";

                if (string.IsNullOrWhiteSpace(TbDisplayName.Text))
                {
                    // Try to extract video ID for nicer name
                    string name = "Video Link";
                    if (url.Contains("youtube.com/watch") || url.Contains("youtu.be/"))
                        name = "YouTube Video";
                    else if (url.Contains("vimeo.com"))
                        name = "Vimeo Video";
                    TbDisplayName.Text = name;
                }

                BtnSave.IsEnabled = true;
                MarkDirty();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error adding link: {ex.Message}", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
            => TrySave();

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            _isDirty     = false;
            DialogResult = false;
            Close();
        }
    }
}
