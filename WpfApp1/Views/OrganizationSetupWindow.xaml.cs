using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GoPresenter.Data;

namespace GoPresenter.Views
{
    /// <summary>
    /// First-run (or re-run from Settings) wizard that connects this installation to an
    /// organization's shared song library — either creating a brand-new organization (logging in
    /// as its main organization), or joining one that already exists: pick the organization by name,
    /// pick a branch (or the main organization), then enter the organization's code to actually log in.
    /// </summary>
    public partial class OrganizationSetupWindow : Window
    {
        /// <summary>One row in <see cref="LbOrganizations"/>.</summary>
        private sealed record OrganizationPickItem(Guid Id, string DisplayName);

        /// <summary>One row in <see cref="LbBranches"/>: a real branch, or the null-id "main organization" entry.</summary>
        private sealed record BranchPickItem(Guid? Id, string DisplayName);

        /// <summary>True if the user created or joined an organization before closing; false if they skipped.</summary>
        public bool Completed { get; private set; }

        private Guid? _selectedOrgId;

        public OrganizationSetupWindow(Window? owner, bool required = false)
        {
            InitializeComponent();

            // Set after InitializeComponent (not via XAML's IsChecked="True") so the Checked handler
            // it fires runs once every named element below it in the tree is actually connected —
            // doing it from XAML crashed with a NullReferenceException on PanelCreate mid-parse.
            RbModeCreate.IsChecked = true;

            if (owner != null)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            // required: this install has nowhere else to go without completing setup (first run, or
            // right after logging out) — GoPresenter has no "work offline" mode in that case, so the
            // skip button is relabelled to make clear it exits instead of deferring setup. The caller
            // (not this dialog) is what actually enforces that, by checking TenantService.IsConfigured
            // once ShowDialog() returns and exiting if it's still false.
            if (required)
            {
                BtnSkip.Content = "Exit GoPresenter — an organization or branch is required";
            }
        }

        private async void RbMode_Checked(object sender, RoutedEventArgs e)
        {
            bool create = RbModeCreate.IsChecked == true;
            PanelCreate.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
            PanelJoin.Visibility   = create ? Visibility.Collapsed : Visibility.Visible;
            HideError();

            if (!create)
            {
                ResetJoinStep();
                await LoadOrganizationsAsync();
            }
        }

        private void ResetJoinStep()
        {
            PanelBranchPicker.Visibility = Visibility.Collapsed;
            PanelCodeEntry.Visibility = Visibility.Collapsed;
            PanelBranchKey.Visibility = Visibility.Collapsed;
            LbBranches.ItemsSource = null;
            _selectedOrgId = null;
        }

        private async void BtnCreate_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TbOrgName.Text))
            {
                ShowError("Please enter an organization name.");
                return;
            }

            SetBusy(true, "Creating organization…");
            var result = await TenantService.CreateOrganizationAsync(TbOrgName.Text);
            SetBusy(false);

            if (result.Ok) ShowSuccess(result.Message, TenantService.JoinCode);
            else ShowError(result.Message);
        }

        private async System.Threading.Tasks.Task LoadOrganizationsAsync()
        {
            SetBusy(true, "Loading organizations…");
            var (result, organizations) = await TenantService.ListOrganizationsAsync();
            SetBusy(false);

            if (!result.Ok)
            {
                ShowError(result.Message);
                return;
            }

            LbOrganizations.ItemsSource = organizations.Select(o => new OrganizationPickItem(o.Id, o.Name)).ToList();
            LbOrganizations.SelectedIndex = -1;
        }

        private async void LbOrganizations_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            PanelCodeEntry.Visibility = Visibility.Collapsed;

            if (LbOrganizations.SelectedItem is not OrganizationPickItem selected)
            {
                PanelBranchPicker.Visibility = Visibility.Collapsed;
                _selectedOrgId = null;
                return;
            }

            _selectedOrgId = selected.Id;

            SetBusy(true, "Loading branches…");
            var (result, branches) = await TenantService.ListBranchesAsync(selected.Id);
            SetBusy(false);

            if (!result.Ok)
            {
                ShowError(result.Message);
                return;
            }

            var items = new List<BranchPickItem> { new(null, "🏢 Main Organization (no branch)") };
            items.AddRange(branches.Select(b => new BranchPickItem(b.Id, b.Name)));
            LbBranches.ItemsSource = items;
            LbBranches.SelectedIndex = -1;

            PanelBranchPicker.Visibility = Visibility.Visible;
        }

        private void LbBranches_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbBranches.SelectedItem is not BranchPickItem selected)
            {
                PanelCodeEntry.Visibility = Visibility.Collapsed;
                return;
            }

            bool isBranch = selected.Id != null;
            PanelBranchKey.Visibility = isBranch ? Visibility.Visible : Visibility.Collapsed;
            TbBranchKey.Text = "";
            PanelCodeEntry.Visibility = Visibility.Visible;
        }

        private async void BtnJoin_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedOrgId == null)
            {
                ShowError("Please choose an organization.");
                return;
            }
            if (LbBranches.SelectedItem is not BranchPickItem selected)
            {
                ShowError("Please choose a branch, or the main organization, to log in as.");
                return;
            }
            if (string.IsNullOrWhiteSpace(TbOrgCode.Text))
            {
                ShowError("Please enter the organization's code.");
                return;
            }

            SetBusy(true, "Logging in…");
            var result = await TenantService.JoinOrganizationAsync(_selectedOrgId.Value, TbOrgCode.Text, selected.Id, TbBranchKey.Text);
            SetBusy(false);

            if (!result.Ok)
            {
                ShowError(result.Message);
                return;
            }

            // Straight into GoPresenter — no intermediate screen, unlike Create (which must show the
            // generated join code to copy).
            Completed = true;
            DialogResult = true;
            Close();
        }

        private void BtnContinue_Click(object sender, RoutedEventArgs e)
        {
            Completed = true;
            DialogResult = true;
            Close();
        }

        private void BtnCopyCode_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TbJoinCodeDisplay.Text); } catch { /* clipboard can be locked by another app; not critical */ }
        }

        private void BtnSkip_Click(object sender, RoutedEventArgs e)
        {
            Completed = false;
            DialogResult = false;
            Close();
        }

        // ── UI state helpers ─────────────────────────────────────────────────

        private void ShowSuccess(string message, string? joinCodeToShow)
        {
            PanelModeToggle.Visibility = Visibility.Collapsed;
            PanelCreate.Visibility = Visibility.Collapsed;
            PanelJoin.Visibility = Visibility.Collapsed;
            BtnSkip.Visibility = Visibility.Collapsed;
            HideError();

            TbSuccessMessage.Text = message;

            if (!string.IsNullOrWhiteSpace(joinCodeToShow))
            {
                PanelJoinCodeDisplay.Visibility = Visibility.Visible;
                TbJoinCodeDisplay.Text = joinCodeToShow;
            }
            else
            {
                PanelJoinCodeDisplay.Visibility = Visibility.Collapsed;
            }

            PanelSuccess.Visibility = Visibility.Visible;
        }

        private void ShowError(string message)
        {
            TbError.Text = message;
            BorderError.Visibility = Visibility.Visible;
        }

        private void HideError() => BorderError.Visibility = Visibility.Collapsed;

        private void SetBusy(bool busy, string message = "")
        {
            BtnCreate.IsEnabled = !busy;
            BtnJoin.IsEnabled = !busy;
            BtnSkip.IsEnabled = !busy;
            RbModeCreate.IsEnabled = !busy;
            RbModeJoin.IsEnabled = !busy;
            LbOrganizations.IsEnabled = !busy;
            LbBranches.IsEnabled = !busy;

            if (busy) HideError();
            TbBusy.Text = message;
            BorderBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
