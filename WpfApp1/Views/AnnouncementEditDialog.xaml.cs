using System.Windows;
using System.Windows.Input;
using GoPresenter.Helpers;
using GoPresenter.Models;

namespace GoPresenter.Views
{
    /// <summary>
    /// Modal dialog for adding or editing an <see cref="Announcement"/>.
    /// • Tracks unsaved changes and warns when the user closes via ✕.
    /// • Ctrl+S saves without clicking the button.
    /// After <see cref="ShowDialog"/> the caller reads <see cref="Result"/>.
    /// </summary>
    public partial class AnnouncementEditDialog : Window
    {
        /// <summary>The announcement produced or modified by this dialog. Null if cancelled.</summary>
        public Announcement? Result { get; private set; }

        private readonly Announcement _working;

        // Snapshots of field values at open-time – used to detect dirty state.
        private string _snapTitle     = string.Empty;
        private string _snapBody      = string.Empty;
        private string _snapStartDate = string.Empty;
        private string _snapEndDate   = string.Empty;
        private string _snapImagePath = string.Empty;
        private bool   _snapIsActive  = true;
        private bool   _snapIsTextType = true;

        // True once the user has actually modified anything.
        private bool _isDirty;
        // True when Save was explicitly triggered – skip the dirty-check on Closing.
        private bool _saveTriggered;

        // ── Construction ──────────────────────────────────────────────────────

        /// <summary>Opens the dialog to add a brand-new announcement.</summary>
        public AnnouncementEditDialog(Window owner)
        {
            InitializeComponent();
            Owner           = owner;
            Title           = "Add Announcement";
            _working        = new Announcement();
            BtnSave.Content = "Add Announcement";
        }

        /// <summary>Opens the dialog to edit an existing announcement (fields pre-filled).</summary>
        public AnnouncementEditDialog(Window owner, Announcement ann)
        {
            InitializeComponent();
            Owner    = owner;
            Title    = $"Edit — {ann.Title}";
            _working = new Announcement
            {
                Id        = ann.Id,
                Title     = ann.Title,
                Body      = ann.Body,
                StartDate = ann.StartDate,
                EndDate   = ann.EndDate,
                ImagePath = ann.ImagePath,
                IsActive  = ann.IsActive,
            };
            BtnSave.Content = "Save Changes";
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);

            // Populate fields from the working copy
            TbTitle.Text     = _working.Title;
            TbBody.Text      = _working.Body;
            TbStartDate.Text = _working.StartDate ?? string.Empty;
            TbEndDate.Text   = _working.EndDate   ?? string.Empty;
            TbImagePath.Text = _working.ImagePath ?? string.Empty;
            CbIsActive.IsChecked = _working.IsActive;

            bool isImage = !string.IsNullOrWhiteSpace(_working.ImagePath);
            RbImage.IsChecked = isImage;
            RbText.IsChecked = !isImage;
            UpdateVisibility();

            // Snapshot clean state AFTER populating (so programmatic fill doesn't mark dirty)
            TakeSnapshot();
            _isDirty = false;

            UpdateCharCount();

            // Wire dirty tracking
            TbTitle.TextChanged     += (_, _) => MarkDirty();
            TbBody.TextChanged      += (_, _) => { UpdateCharCount(); MarkDirty(); };
            TbStartDate.TextChanged += (_, _) => MarkDirty();
            TbEndDate.TextChanged   += (_, _) => MarkDirty();
            TbImagePath.TextChanged += (_, _) => MarkDirty();
            CbIsActive.Checked      += (_, _) => MarkDirty();
            CbIsActive.Unchecked    += (_, _) => MarkDirty();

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
            _snapTitle     = TbTitle.Text;
            _snapBody      = TbBody.Text;
            _snapStartDate = TbStartDate.Text;
            _snapEndDate   = TbEndDate.Text;
            _snapImagePath = TbImagePath.Text;
            _snapIsActive  = CbIsActive.IsChecked == true;
            _snapIsTextType = RbText.IsChecked == true;
        }

        private void MarkDirty()
        {
            // Only mark dirty if the content genuinely differs from the snapshot.
            _isDirty = TbTitle.Text     != _snapTitle
                    || TbBody.Text      != _snapBody
                    || TbStartDate.Text != _snapStartDate
                    || TbEndDate.Text   != _snapEndDate
                    || TbImagePath.Text != _snapImagePath
                    || (CbIsActive.IsChecked == true) != _snapIsActive
                    || (RbText.IsChecked == true) != _snapIsTextType;
        }

        private void UpdateCharCount()
        {
            TbCharCount.Text = $"{TbBody.Text.Length} chars";
        }

        private bool Validate()
        {
            if (string.IsNullOrWhiteSpace(TbTitle.Text))
            {
                MessageBox.Show("Please enter an announcement title.", "Validation",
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

            _working.Title     = TbTitle.Text.Trim();
            
            if (RbText.IsChecked == true)
            {
                _working.Body      = TbBody.Text;
                _working.ImagePath = null; // Clear image if saving as text
            }
            else
            {
                _working.Body      = string.Empty; // Clear body if saving as image
                _working.ImagePath = string.IsNullOrWhiteSpace(TbImagePath.Text) ? null : TbImagePath.Text.Trim();
            }

            _working.StartDate = string.IsNullOrWhiteSpace(TbStartDate.Text) ? null : TbStartDate.Text.Trim();
            _working.EndDate   = string.IsNullOrWhiteSpace(TbEndDate.Text)   ? null : TbEndDate.Text.Trim();
            _working.IsActive  = CbIsActive.IsChecked == true;

            Result         = _working;
            _saveTriggered = true;
            DialogResult   = true;
            Close();
            return true;
        }

        // ── Button handlers ───────────────────────────────────────────────────

        private void RbType_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            UpdateVisibility();
            MarkDirty();
        }

        private void UpdateVisibility()
        {
            if (PanelBody == null || PanelImage == null) return;
            
            if (RbText.IsChecked == true)
            {
                PanelBody.Visibility = Visibility.Visible;
                PanelImage.Visibility = Visibility.Collapsed;
            }
            else
            {
                PanelBody.Visibility = Visibility.Collapsed;
                PanelImage.Visibility = Visibility.Visible;
            }
        }

        private void BtnBrowseImage_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Announcement Image",
                Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp|All Files|*.*"
            };

            if (dlg.ShowDialog(this) == true)
            {
                TbImagePath.Text = dlg.FileName;
                MarkDirty();
            }
        }

        private void BtnClearImage_Click(object sender, RoutedEventArgs e)
        {
            TbImagePath.Text = string.Empty;
            MarkDirty();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
            => TrySave();

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            // Cancel means "discard without asking", so mark clean first.
            _isDirty     = false;
            DialogResult = false;
            Close();
        }
    }
}
