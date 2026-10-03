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

        private string _currentImagePath = string.Empty;

        // True once the user has actually modified anything.
        private bool _isDirty;
        // True when Save was explicitly triggered – skip the dirty-check on Closing.
        private bool _saveTriggered;

        // ── Construction ──────────────────────────────────────────────────────

        /// <summary>Opens the dialog to add a brand-new announcement.</summary>
        public AnnouncementEditDialog(Window owner)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
            Owner           = owner;
            Title           = "Add Announcement";
            _working        = new Announcement();
            BtnSave.Content = "Add Announcement";
        }

        /// <summary>Opens the dialog to edit an existing announcement (fields pre-filled).</summary>
        public AnnouncementEditDialog(Window owner, Announcement ann)
        {
            InitializeComponent();
            DialogLayout.KeepOnScreen(this);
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
            CbIsActive.IsChecked = _working.IsActive;

            _currentImagePath = _working.ImagePath ?? string.Empty;
            UpdateImagePreview();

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
            _snapImagePath = _currentImagePath;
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
                    || _currentImagePath != _snapImagePath
                    || (CbIsActive.IsChecked == true) != _snapIsActive
                    || (RbText.IsChecked == true) != _snapIsTextType;
        }

        private void UpdateCharCount()
        {
            TbCharCount.Text = $"{TbBody.Text.Length} chars";
        }

        private bool Validate()
        {
            if (RbText.IsChecked == true)
            {
                if (string.IsNullOrWhiteSpace(TbTitle.Text))
                {
                    MessageBox.Show("Title is required for Text Announcements.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(_currentImagePath))
                {
                    MessageBox.Show("Please upload an image.", "Validation Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }
            
            return true;
        }

        /// <summary>
        /// Validates and saves. Returns true if saved successfully.
        /// </summary>
        private bool TrySave()
        {
            if (!Validate()) return false;

            if (RbText.IsChecked == true)
            {
                _working.Title     = TbTitle.Text.Trim();
                _working.Body      = TbBody.Text;
                _working.ImagePath = null; // Clear image if saving as text
                _working.StartDate = string.IsNullOrWhiteSpace(TbStartDate.Text) ? null : TbStartDate.Text.Trim();
                _working.EndDate   = string.IsNullOrWhiteSpace(TbEndDate.Text)   ? null : TbEndDate.Text.Trim();
                _working.IsActive  = CbIsActive.IsChecked == true;
            }
            else
            {
                _working.Title     = System.IO.Path.GetFileNameWithoutExtension(_currentImagePath);
                _working.Body      = string.Empty; // Clear body if saving as image
                _working.ImagePath = _currentImagePath;
                _working.StartDate = null;
                _working.EndDate   = null;
                _working.IsActive  = true;
            }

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
            if (PanelTextDetails == null || PanelImage == null) return;

            if (RbText.IsChecked == true)
            {
                PanelTextDetails.Visibility = Visibility.Visible;
                PanelImage.Visibility = Visibility.Collapsed;
                TbCharCount.Visibility = Visibility.Visible;
            }
            else
            {
                PanelTextDetails.Visibility = Visibility.Collapsed;
                PanelImage.Visibility = Visibility.Visible;
                TbCharCount.Visibility = Visibility.Collapsed; // a character count means nothing for an image
            }
        }

        private void BtnBrowseImage_Click(object sender, MouseButtonEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Announcement Image",
                Filter = "Image Files|*.jpg;*.jpeg;*.png;*.bmp;*.gif"
            };

            if (dlg.ShowDialog() == true)
            {
                _currentImagePath = dlg.FileName;
                UpdateImagePreview();
                MarkDirty();
            }
        }

        private void BtnClearImage_Click(object sender, RoutedEventArgs e)
        {
            _currentImagePath = string.Empty;
            UpdateImagePreview();
            MarkDirty();
        }

        private void UpdateImagePreview()
        {
            if (!string.IsNullOrWhiteSpace(_currentImagePath))
            {
                try
                {
                    ImgPreview.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(_currentImagePath));
                    TbImagePrompt.Visibility = Visibility.Collapsed;
                    BtnClearImage.Visibility = Visibility.Visible;
                }
                catch
                {
                    ImgPreview.Source = null;
                    TbImagePrompt.Visibility = Visibility.Visible;
                    BtnClearImage.Visibility = Visibility.Collapsed;
                }
            }
            else
            {
                ImgPreview.Source = null;
                TbImagePrompt.Visibility = Visibility.Visible;
                BtnClearImage.Visibility = Visibility.Collapsed;
            }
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
