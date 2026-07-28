using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GoPresenter.Helpers;
using GoPresenter.Models;
using Microsoft.Win32;

namespace GoPresenter.Views
{
    /// <summary>
    /// Modal dialog for adding or editing a <see cref="Theme"/>.
    /// • Tracks unsaved changes and warns when the user closes via ✕.
    /// • Ctrl+S saves without clicking the button.
    /// • Live preview panel updates as fields change.
    /// After <see cref="ShowDialog"/> the caller reads <see cref="Result"/>.
    /// </summary>
    public partial class ThemeEditDialog : Window
    {
        /// <summary>The theme produced or modified by this dialog. Null if cancelled.</summary>
        public Theme? Result { get; private set; }

        private readonly Theme _working;

        // Snapshots for dirty tracking
        private string _snapName       = string.Empty;
        private string _snapBgColor    = string.Empty;
        private string _snapBgImage    = string.Empty;
        private string _snapFontFamily = string.Empty;
        private string _snapFontSize   = string.Empty;
        private string _snapFontColor  = string.Empty;
        private bool   _snapIsDefault;

        private bool _isDirty;
        private bool _saveTriggered;

        // ── Construction ──────────────────────────────────────────────────────

        /// <summary>Opens the dialog to add a brand-new theme.</summary>
        public ThemeEditDialog(Window owner)
        {
            InitializeComponent();
            Owner           = owner;
            Title           = "New Theme";
            _working        = new Theme();
            BtnSave.Content = "Add Theme";
        }

        /// <summary>Opens the dialog to edit an existing theme (fields pre-filled).</summary>
        public ThemeEditDialog(Window owner, Theme theme)
        {
            InitializeComponent();
            Owner    = owner;
            Title    = $"Edit Theme — {theme.Name}";
            _working = new Theme
            {
                Id                  = theme.Id,
                Name                = theme.Name,
                BackgroundColor     = theme.BackgroundColor,
                BackgroundImagePath = theme.BackgroundImagePath,
                FontFamily          = theme.FontFamily,
                FontSize            = theme.FontSize,
                FontColor           = theme.FontColor,
                IsDefault           = theme.IsDefault,
            };
            BtnSave.Content = "Save Changes";
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);

            // Populate fields from working copy (no events wired yet)
            TbName.Text        = _working.Name;
            TbBgColor.Text     = _working.BackgroundColor;
            TbFontColor.Text   = _working.FontColor;
            TbFontSize.Text    = _working.FontSize.ToString("G");
            TbBgImage.Text     = _working.BackgroundImagePath ?? string.Empty;
            CbIsDefault.IsChecked = _working.IsDefault;

            // Select current font family in ComboBox
            SelectFontFamily(_working.FontFamily);

            // Draw initial preview before wiring events
            UpdatePreview();

            // Snapshot clean state
            TakeSnapshot();
            _isDirty = false;

            // Wire events for dirty tracking + preview updates
            TbName.TextChanged       += (_, _) => MarkDirty();
            TbBgImage.TextChanged    += (_, _) => MarkDirty();
            CbIsDefault.Checked      += (_, _) => MarkDirty();
            CbIsDefault.Unchecked    += (_, _) => MarkDirty();

            TbBgColor.TextChanged    += (_, _) => { UpdatePreview(); MarkDirty(); };
            TbFontColor.TextChanged  += (_, _) => { UpdatePreview(); MarkDirty(); };
            TbFontSize.TextChanged   += (_, _) => { UpdatePreview(); MarkDirty(); };
            CbFontFamily.SelectionChanged += (_, _) => { UpdatePreview(); MarkDirty(); };
            // Also handle manual typed text in the editable ComboBox
            if (CbFontFamily.Template.FindName("PART_EditableTextBox", CbFontFamily) is System.Windows.Controls.TextBox cbTextBox)
                cbTextBox.TextChanged += (_, _) => { UpdatePreview(); MarkDirty(); };

            // Ctrl+S keyboard shortcut
            var saveCmd = new RelayCommand(_ => TrySave());
            InputBindings.Add(new KeyBinding(saveCmd, Key.S, ModifierKeys.Control));

            TbName.Focus();
            TbName.SelectAll();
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

        // ── Preview ───────────────────────────────────────────────────────────

        private void UpdatePreview()
        {
            // Background
            var bgColor = TryParseColor(TbBgColor.Text, Colors.Black);
            PreviewBorder.Background = new SolidColorBrush(bgColor);
            UpdateColorSwatch(SwatchBg, TbBgColor.Text);

            // Font color
            var fontColor = TryParseColor(TbFontColor.Text, Colors.White);
            PreviewText.Foreground = new SolidColorBrush(fontColor);
            UpdateColorSwatch(SwatchFont, TbFontColor.Text);

            // Font family
            var familyName = GetFontFamilyText();
            try
            {
                PreviewText.FontFamily = new FontFamily(familyName);
            }
            catch
            {
                PreviewText.FontFamily = new FontFamily("Segoe UI");
            }

            // Font size (scaled for preview)
            if (double.TryParse(TbFontSize.Text, out double size) && size > 0)
                PreviewText.FontSize = Math.Max(8, Math.Min(size * 0.38, 48));

            // Settings summary
            PvName.Text      = string.IsNullOrWhiteSpace(TbName.Text) ? "—" : TbName.Text;
            PvBgColor.Text   = TbBgColor.Text;
            PvFont.Text      = familyName;
            PvSize.Text      = TbFontSize.Text + " px";
            PvFontColor.Text = TbFontColor.Text;
        }

        private void UpdateColorSwatch(System.Windows.Controls.Border swatch, string hex)
        {
            swatch.Background = new SolidColorBrush(TryParseColor(hex, Colors.Black));
        }

        private static Color TryParseColor(string hex, Color fallback)
        {
            try
            {
                var obj = ColorConverter.ConvertFromString(hex);
                if (obj is Color c) return c;
            }
            catch { /* swallow */ }
            return fallback;
        }

        // ── Helpers ───────────────────────────────────────────────────────────

        private void SelectFontFamily(string family)
        {
            foreach (System.Windows.Controls.ComboBoxItem item in CbFontFamily.Items)
            {
                if (string.Equals(item.Content?.ToString(), family, StringComparison.OrdinalIgnoreCase))
                {
                    CbFontFamily.SelectedItem = item;
                    return;
                }
            }
            // Not in list — type it into the editable box
            CbFontFamily.Text = family;
        }

        private string GetFontFamilyText()
        {
            if (CbFontFamily.SelectedItem is System.Windows.Controls.ComboBoxItem sel)
                return sel.Content?.ToString() ?? "Segoe UI";
            return CbFontFamily.Text ?? "Segoe UI";
        }

        private void TakeSnapshot()
        {
            _snapName       = TbName.Text;
            _snapBgColor    = TbBgColor.Text;
            _snapBgImage    = TbBgImage.Text;
            _snapFontFamily = GetFontFamilyText();
            _snapFontSize   = TbFontSize.Text;
            _snapFontColor  = TbFontColor.Text;
            _snapIsDefault  = CbIsDefault.IsChecked == true;
        }

        private void MarkDirty()
        {
            _isDirty = TbName.Text         != _snapName
                    || TbBgColor.Text      != _snapBgColor
                    || TbBgImage.Text      != _snapBgImage
                    || GetFontFamilyText() != _snapFontFamily
                    || TbFontSize.Text     != _snapFontSize
                    || TbFontColor.Text    != _snapFontColor
                    || (CbIsDefault.IsChecked == true) != _snapIsDefault;
        }

        private bool Validate()
        {
            if (string.IsNullOrWhiteSpace(TbName.Text))
            {
                MessageBox.Show("Please enter a theme name.", "Validation",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TbName.Focus();
                return false;
            }

            if (!double.TryParse(TbFontSize.Text, out double size) || size <= 0)
            {
                MessageBox.Show("Font size must be a positive number.", "Validation",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                TbFontSize.Focus();
                TbFontSize.SelectAll();
                return false;
            }

            return true;
        }

        /// <summary>Validates and saves. Returns true if saved successfully.</summary>
        private bool TrySave()
        {
            if (!Validate()) return false;

            _working.Name                = TbName.Text.Trim();
            _working.BackgroundColor     = TbBgColor.Text.Trim();
            _working.BackgroundImagePath = string.IsNullOrWhiteSpace(TbBgImage.Text)
                                               ? null
                                               : TbBgImage.Text.Trim();
            _working.FontFamily          = GetFontFamilyText();
            _working.FontSize            = double.Parse(TbFontSize.Text);
            _working.FontColor           = TbFontColor.Text.Trim();
            _working.IsDefault           = CbIsDefault.IsChecked == true;

            Result         = _working;
            _saveTriggered = true;
            DialogResult   = true;
            Close();
            return true;
        }

        // ── Button / event handlers ───────────────────────────────────────────

        private void BtnSave_Click(object sender, RoutedEventArgs e) => TrySave();

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            _isDirty     = false;
            DialogResult = false;
            Close();
        }

        private void BtnBrowseBg_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title  = "Select Background Image",
                Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif|All Files|*.*",
            };
            if (dlg.ShowDialog(this) == true)
                TbBgImage.Text = dlg.FileName;
        }
    }
}
