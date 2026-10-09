using System.Windows.Controls;

namespace GoPresenter.Helpers
{
    public static class ListFocus
    {
        /// <summary>
        /// Focuses the selected row of a list (falling back to the list itself), so the arrow keys
        /// step from the current selection and Enter reaches the list's go-live handler.
        /// </summary>
        public static void FocusSelected(ListBox list)
        {
            if (list.SelectedItem != null)
            {
                list.ScrollIntoView(list.SelectedItem);
                if (list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is ListBoxItem row && row.Focus())
                    return;
            }
            list.Focus();
        }
    }
}
