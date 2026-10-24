using System.Windows;
using System.Windows.Input;
using GoPresenter.Data;
using GoPresenter.Helpers;
using GoPresenter.Models;

namespace GoPresenter.Views
{
    /// <summary>
    /// Modal dialog for adding or editing a <see cref="Song"/>.
    /// • Tracks unsaved changes and warns when the user closes via ✕.
    /// • Ctrl+S saves without clicking the button.
    /// After <see cref="ShowDialog"/> the caller reads <see cref="Result"/>.
    /// </summary>
    public partial class SongEditDialog : Window
    {
        /// <summary>The song produced or modified by this dialog. Null if cancelled.</summary>
        public Song? Result { get; private set; }

        private readonly Song _working;

        // Snapshots of field values at open-time – used to detect dirty state.
        private string _snapTitle  = string.Empty;
        private string _snapArtist = string.Empty;
        private string _snapLyrics = string.Empty;
        private string _snapTags   = string.Empty;
        private bool   _snapScopeIsBranch;

        // True once the user has actually modified anything.
        private bool _isDirty;
        // True when Save was explicitly triggered – skip the dirty-check on Closing.
        private bool _saveTriggered;

        // ── Construction ──────────────────────────────────────────────────────

        /// <summary>Opens the dialog to add a brand-new song.</summary>
        public SongEditDialog(Window owner)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
            SizeChanged += (_, _) => UpdatePreviewVisibility();
            Owner           = owner;
            Title           = "Add Song";
            _working        = new Song();
            BtnSave.Content = "Add Song";
        }

        /// <summary>Opens the dialog to edit an existing song (fields pre-filled).</summary>
        public SongEditDialog(Window owner, Song song)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
            SizeChanged += (_, _) => UpdatePreviewVisibility();
            Owner    = owner;
            Title    = $"Edit — {song.Title}";
            _working = new Song
            {
                Id     = song.Id,
                Title  = song.Title,
                Artist = song.Artist,
                Lyrics = song.Lyrics,
                Tags   = song.Tags,
                RemoteId = song.RemoteId,
                Status   = song.Status,
                BranchId = song.BranchId
            };
            BtnSave.Content = "Save Changes";
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);

            // Populate fields from the working copy
            TbTitle.Text  = _working.Title;
            TbArtist.Text = _working.Artist;
            TbLyrics.Text = _working.Lyrics;
            TbTags.Text   = _working.Tags;

            // The scope choice only makes sense once this install belongs to an organization with a
            // registered branch; otherwise there's nothing to scope a song to besides "everyone".
            if (TenantService.IsConfigured && TenantService.BranchId != null)
            {
                PanelScope.Visibility = Visibility.Visible;
                RbScopeBranch.Content = $"This Branch Only ({TenantService.BranchName})";
                bool isBranchScoped = _working.BranchId.Length > 0;
                RbScopeBranch.IsChecked = isBranchScoped;
                RbScopeOrg.IsChecked = !isBranchScoped;
            }

            // Snapshot clean state AFTER populating (so programmatic fill doesn't mark dirty)
            TakeSnapshot();
            _isDirty = false;

            UpdateSlideCount();

            // Wire dirty tracking
            TbTitle.TextChanged  += (_, _) => { MarkDirty(); };
            TbArtist.TextChanged += (_, _) => { MarkDirty(); };
            TbLyrics.TextChanged += (_, _) => { UpdateSlideCount(); MarkDirty(); };
            TbTags.TextChanged   += (_, _) => { MarkDirty(); };

            // Ctrl+S keyboard shortcut
            var saveGesture = new KeyBinding(
                new RelayCommand(_ => TrySave()),
                Key.S, ModifierKeys.Control);
            InputBindings.Add(saveGesture);

            TbTitle.Focus();
            TbTitle.SelectAll();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // If save was already triggered, or nothing changed, just close.
            if (_saveTriggered || !_isDirty)
            {
                base.OnClosing(e);
                return;
            }

            // Unsaved changes – ask the user what to do.
            var answer = MessageBox.Show(
                "You have unsaved changes.\n\nSave before closing?",
                "Unsaved Changes",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning);

            if (answer == MessageBoxResult.Yes)
            {
                // Attempt to save; if validation fails, keep dialog open.
                if (!TrySave())
                    e.Cancel = true;
            }
            else if (answer == MessageBoxResult.Cancel)
            {
                // User changed their mind – stay open.
                e.Cancel = true;
            }
            // MessageBoxResult.No → discard, let it close (DialogResult stays false).

            base.OnClosing(e);
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private void TakeSnapshot()
        {
            _snapTitle  = TbTitle.Text;
            _snapArtist = TbArtist.Text;
            _snapLyrics = TbLyrics.Text;
            _snapTags   = TbTags.Text;
            _snapScopeIsBranch = RbScopeBranch.IsChecked == true;
        }

        private void MarkDirty()
        {
            // Only mark dirty if the content genuinely differs from the snapshot.
            _isDirty = TbTitle.Text  != _snapTitle
                    || TbArtist.Text != _snapArtist
                    || TbLyrics.Text != _snapLyrics
                    || TbTags.Text   != _snapTags
                    || RbScopeBranch.IsChecked == true != _snapScopeIsBranch;
        }

        private void RbScope_Checked(object sender, RoutedEventArgs e) => MarkDirty();

        /// <summary>One card in the slide preview.</summary>
        public sealed record SlidePreview(string Number, string Text, string Warning);

        /// <summary>Refreshes the slide count and the preview of how the lyrics split into slides.</summary>
        private void UpdateSlideCount()
        {
            var slides = LyricsTools.SplitSlides(TbLyrics.Text);
            int longSlides = slides.Count(s => LyricsTools.LineCount(s) > LyricsTools.MaxLinesPerSlide);

            SlidePreviewList.ItemsSource = slides.Select((text, i) =>
            {
                int lines = LyricsTools.LineCount(text);
                return new SlidePreview($"#{i + 1}", text,
                    lines > LyricsTools.MaxLinesPerSlide ? $"{lines} lines — may shrink on screen" : "");
            }).ToList();
            TbPreviewEmpty.Visibility = slides.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            TbSlideCount.Text = (slides.Count == 1 ? "1 slide" : $"{slides.Count} slides")
                              + (longSlides > 0 ? $"  ·  {longSlides} long (✂ Split long slides)" : "");
            BtnSplitLong.IsEnabled = longSlides > 0;
        }

        /// <summary>The preview needs room; on narrow windows the editor gets the full width.</summary>
        private void UpdatePreviewVisibility()
        {
            bool show = ActualWidth >= 820;
            PreviewPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            PreviewColumn.Width = show ? new GridLength(300) : new GridLength(0);
            PreviewGap.Width    = show ? new GridLength(20)  : new GridLength(0);
        }

        /// <summary>Replaces the lyrics through the selection so Ctrl+Z can undo the change.</summary>
        private void ReplaceLyrics(string text)
        {
            if (text == TbLyrics.Text) return;
            TbLyrics.Focus();
            TbLyrics.SelectAll();
            TbLyrics.SelectedText = text;
            TbLyrics.CaretIndex = 0;
        }

        private bool Validate()
        {
            if (string.IsNullOrWhiteSpace(TbTitle.Text))
            {
                MessageBox.Show("Please enter a song title.", "Validation",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TbTitle.Focus();
                return false;
            }
            return true;
        }

        /// <summary>
        /// Validates and saves. Returns true if saved successfully.
        /// </summary>
        private bool TrySave()
        {
            if (!Validate()) return false;

            _working.Title  = TbTitle.Text.Trim();
            _working.Artist = TbArtist.Text.Trim();
            _working.Lyrics = TbLyrics.Text;
            _working.Tags   = TbTags.Text.Trim();
            if (PanelScope.Visibility == Visibility.Visible)
                _working.BranchId = RbScopeBranch.IsChecked == true ? (TenantService.BranchId?.ToString() ?? string.Empty) : string.Empty;

            Result          = _working;
            _saveTriggered  = true;
            DialogResult    = true;
            Close();
            return true;
        }

        // ── Button handlers ───────────────────────────────────────────────────

        private void BtnSave_Click(object sender, RoutedEventArgs e)
            => TrySave();

        private void BtnTidy_Click(object sender, RoutedEventArgs e)
            => ReplaceLyrics(LyricsTools.Tidy(TbLyrics.Text));

        private void BtnSplitLong_Click(object sender, RoutedEventArgs e)
            => ReplaceLyrics(LyricsTools.SplitLongSlides(TbLyrics.Text));

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            // BtnCancel sets _isDirty check path → OnClosing will ask if dirty.
            // We want Cancel to mean "discard without asking", so mark clean first.
            _isDirty = false;
            DialogResult = false;
            Close();
        }
    }
}

