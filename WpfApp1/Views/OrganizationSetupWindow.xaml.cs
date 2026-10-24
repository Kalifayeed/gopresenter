using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GoPresenter.Data;

namespace GoPresenter.Views
{
    /// <summary>
    /// First-run (or re-run from Settings) wizard that connects this installation to an
    /// organization's shared song library — either creating a brand-new organization and its
    /// first branch, or joining one that already exists with a join code.
    /// </summary>
    public partial class OrganizationSetupWindow : Window
    {
        /// <summary>Shown in <see cref="LbBranches"/> to offer registering a brand-new branch instead of an existing one.</summary>
        private sealed record BranchPickItem(Guid? Id, string DisplayName);

        /// <summary>True if the user created or joined an organization before closing; false if they skipped.</summary>
        public bool Completed { get; private set; }

        private string _foundJoinCode = "";

        public OrganizationSetupWindow(Window? owner)
        {
            InitializeComponent();

            if (owner != null)
            {
                Owner = owner;
                WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            TbBranchNameCreate.Text = Environment.MachineName;
        }

        private void RbMode_Checked(object sender, RoutedEventArgs e)
        {
            bool create = RbModeCreate.IsChecked == true;
            PanelCreate.Visibility = create ? Visibility.Visible : Visibility.Collapsed;
            PanelJoin.Visibility   = create ? Visibility.Collapsed : Visibility.Visible;
            if (!create) ResetJoinStep();
            HideError();
        }

        private void ResetJoinStep()
        {
            PanelJoinCodeEntry.Visibility = Visibility.Visible;
            PanelBranchPicker.Visibility = Visibility.Collapsed;
            PanelNewBranchName.Visibility = Visibility.Collapsed;
            LbBranches.ItemsSource = null;
            _foundJoinCode = "";
        }

        private async void BtnCreate_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TbOrgName.Text))
            {
                ShowError("Please enter an organization name.");
                return;
            }
            if (string.IsNullOrWhiteSpace(TbBranchNameCreate.Text))
            {
                ShowError("Please enter a branch name.");
                return;
            }

            SetBusy(true, "Creating organization…");
            var result = await TenantService.CreateOrganizationAsync(TbOrgName.Text, TbBranchNameCreate.Text);
            SetBusy(false);

            if (result.Ok) ShowSuccess(result.Message, TenantService.JoinCode);
            else ShowError(result.Message);
        }

        private async void BtnFindOrg_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TbJoinCode.Text))
            {
                ShowError("Please enter a join code.");
                return;
            }

            SetBusy(true, "Looking up organization…");
            var (result, orgName, branches) = await TenantService.FindOrganizationAsync(TbJoinCode.Text);
            SetBusy(false);

            if (!result.Ok)
            {
                ShowError(result.Message);
                return;
            }

            _foundJoinCode = TbJoinCode.Text.Trim().ToUpperInvariant();
            TbFoundOrgName.Text = $"Joining \"{orgName}\" — choose which branch you're logging in as:";

            var items = branches.Select(b => new BranchPickItem(b.Id, b.Name)).ToList();
            items.Add(new BranchPickItem(null, "+ Register a new branch"));
            LbBranches.ItemsSource = items;
            LbBranches.SelectedIndex = items.Count == 1 ? 0 : -1; // only the "new branch" option exists

            PanelJoinCodeEntry.Visibility = Visibility.Collapsed;
            PanelBranchPicker.Visibility = Visibility.Visible;
        }

        private void LbBranches_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool isNewBranch = LbBranches.SelectedItem is BranchPickItem { Id: null };
            PanelNewBranchName.Visibility = isNewBranch ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void BtnJoin_Click(object sender, RoutedEventArgs e)
        {
            if (LbBranches.SelectedItem is not BranchPickItem selected)
            {
                ShowError("Please choose which branch you're logging in as.");
                return;
            }
            if (selected.Id == null && string.IsNullOrWhiteSpace(TbNewBranchName.Text))
            {
                ShowError("Please enter a name for the new branch.");
                return;
            }

            SetBusy(true, "Logging in…");
            var result = await TenantService.JoinOrganizationAsync(_foundJoinCode, selected.Id, TbNewBranchName.Text);
            SetBusy(false);

            if (result.Ok) ShowSuccess(result.Message, null);
            else ShowError(result.Message);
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
            BtnFindOrg.IsEnabled = !busy;
            BtnJoin.IsEnabled = !busy;
            BtnSkip.IsEnabled = !busy;
            RbModeCreate.IsEnabled = !busy;
            RbModeJoin.IsEnabled = !busy;

            if (busy) HideError();
            TbBusy.Text = message;
            BorderBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
