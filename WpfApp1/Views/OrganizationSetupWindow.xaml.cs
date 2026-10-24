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
        /// <summary>One row in <see cref="LbBranches"/>: a real branch, or the null-id "main organization" entry.</summary>
        private sealed record BranchPickItem(Guid? Id, string DisplayName);

        /// <summary>True if the user created or joined an organization before closing; false if they skipped.</summary>
        public bool Completed { get; private set; }

        private string _foundJoinCode = "";

        public OrganizationSetupWindow(Window? owner)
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
            PanelBranchKey.Visibility = Visibility.Collapsed;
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

            SetBusy(true, "Creating organization…");
            var result = await TenantService.CreateOrganizationAsync(TbOrgName.Text);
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
            TbFoundOrgName.Text = $"Joining \"{orgName}\" — pick a branch to log in as, or log in as the main organization:";

            var items = new List<BranchPickItem> { new(null, "🏢 Main Organization (no branch)") };
            items.AddRange(branches.Select(b => new BranchPickItem(b.Id, b.Name)));
            LbBranches.ItemsSource = items;
            LbBranches.SelectedIndex = -1;

            PanelJoinCodeEntry.Visibility = Visibility.Collapsed;
            PanelBranchPicker.Visibility = Visibility.Visible;
        }

        private void LbBranches_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            bool isBranch = LbBranches.SelectedItem is BranchPickItem { Id: not null };
            PanelBranchKey.Visibility = isBranch ? Visibility.Visible : Visibility.Collapsed;
            if (isBranch)
            {
                TbBranchKeyHint.Text = "Leave blank if this branch has no key set.";
                TbBranchKey.Text = "";
            }
        }

        private async void BtnJoin_Click(object sender, RoutedEventArgs e)
        {
            if (LbBranches.SelectedItem is not BranchPickItem selected)
            {
                ShowError("Please choose a branch, or the main organization, to log in as.");
                return;
            }

            SetBusy(true, "Logging in…");
            var result = await TenantService.JoinOrganizationAsync(_foundJoinCode, selected.Id, TbBranchKey.Text);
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
