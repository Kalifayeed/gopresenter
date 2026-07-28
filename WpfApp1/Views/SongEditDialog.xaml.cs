using System.Windows;
using System.Windows.Input;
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

        // True once the user has actually modified anything.
        private bool _isDirty;
        // True when Save was explicitly triggered – skip the dirty-check on Closing.
        private bool _saveTriggered;

        // ── Construction ──────────────────────────────────────────────────────

        /// <summary>Opens the dialog to add a brand-new song.</summary>
        public SongEditDialog(Window owner)
        {
            InitializeComponent();
            Owner           = owner;
            Title           = "Add Song";
            _working        = new Song();
            BtnSave.Content = "Add Song";
        }

        /// <summary>Opens the dialog to edit an existing song (fields pre-filled).</summary>
        public SongEditDialog(Window owner, Song song)
        {
            InitializeComponent();
            Owner    = owner;
            Title    = $"Edit — {song.Title}";
            _working = new Song
            {
                Id     = song.Id,
                Title  = song.Title,
                Artist = song.Artist,
                Lyrics = song.Lyrics,
                Tags   = song.Tags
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
        }

        private void MarkDirty()
        {
            // Only mark dirty if the content genuinely differs from the snapshot.
            _isDirty = TbTitle.Text  != _snapTitle
                    || TbArtist.Text != _snapArtist
                    || TbLyrics.Text != _snapLyrics
                    || TbTags.Text   != _snapTags;
        }

        private void UpdateSlideCount()
        {
            var temp   = new Song { Lyrics = TbLyrics.Text };
            var slides = temp.GetSlides();
            TbSlideCount.Text = slides.Count == 1
                ? "1 slide"
                : $"{slides.Count} slides";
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

            Result          = _working;
            _saveTriggered  = true;
            DialogResult    = true;
            Close();
            return true;
        }

        // ── Button handlers ───────────────────────────────────────────────────

        private void BtnSave_Click(object sender, RoutedEventArgs e)
            => TrySave();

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

