using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoPresenter.Models;

namespace GoPresenter.Views
{
    public partial class ScheduleView : UserControl
    {
        public ObservableCollection<ScheduleItem> Schedule { get; } = new();

        private Point _dragStart;
        private bool _isDragging;
        private ScheduleItem? _dragItem;
        
        public event Action<ScheduleItem>? ItemSelected;

        /// <summary>Raised when the user sets or clears a custom background on a schedule item.</summary>
        public event Action<ScheduleItem>? BackgroundChanged;

        public ScheduleView()
        {
            InitializeComponent();
            ScheduleList.ItemsSource = Schedule;
        }

        public void AddItem(ScheduleItem item)
        {
            Schedule.Add(item);
            UpdateScheduleUI();
        }

        private void BtnClearSchedule_Click(object sender, RoutedEventArgs e)
        {
            Schedule.Clear();
            UpdateScheduleUI();
        }

        private void BtnScheduleMoveUp_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not ScheduleItem item) return;
            int idx = Schedule.IndexOf(item);
            if (idx <= 0) return;
            Schedule.Move(idx, idx - 1);
            UpdateScheduleMarkers();
        }

        private void BtnScheduleMoveDown_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not ScheduleItem item) return;
            int idx = Schedule.IndexOf(item);
            if (idx < 0 || idx >= Schedule.Count - 1) return;
            Schedule.Move(idx, idx + 1);
            UpdateScheduleMarkers();
        }

        private void BtnScheduleRemove_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not ScheduleItem item) return;
            Schedule.Remove(item);
            UpdateScheduleUI();
        }

        // ── Per-item background ───────────────────────────────────────────────

        private void BtnScheduleSetBg_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not ScheduleItem item) return;

            var dlg = new ThemePickerDialog
            {
                Owner = Window.GetWindow(this)
            };

            if (dlg.ShowDialog() == true)
            {
                if (dlg.Cleared)
                {
                    // User chose "Use global theme" — clear the override
                    item.BackgroundImagePath = null;
                }
                else
                {
                    item.BackgroundImagePath = dlg.SelectedImagePath;
                }
                BackgroundChanged?.Invoke(item);
            }

            e.Handled = true;
        }

        private void BtnScheduleClearBg_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is not ScheduleItem item) return;
            item.BackgroundImagePath = null;
            BackgroundChanged?.Invoke(item);
            e.Handled = true;
        }

        // ── Markers / UI ──────────────────────────────────────────────────────

        public void UpdateScheduleMarkers(int liveIndex = -1)
        {
            for (int i = 0; i < Schedule.Count; i++)
            {
                Schedule[i].IsActive = (i == liveIndex);
                Schedule[i].IsNext   = (i == liveIndex + 1);
            }
        }

        public void UpdateScheduleUI()
        {
            TbScheduleCount.Text = Schedule.Count.ToString();
            UpdateScheduleMarkers(Schedule.ToList().FindIndex(q => q.IsActive));
        }

        private void ScheduleList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ScheduleList.SelectedItem is ScheduleItem qi)
                ItemSelected?.Invoke(qi);
        }

        private void ScheduleList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStart  = e.GetPosition(null);
            _isDragging = false;
            _dragItem   = (ScheduleList.SelectedItem as ScheduleItem);

            var item = ItemsControl.ContainerFromElement(ScheduleList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is ScheduleItem qi)
            {
                if (ScheduleList.SelectedItem == qi)
                {
                    ItemSelected?.Invoke(qi);
                }
            }
        }

        private void ScheduleList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _isDragging)
                return;

            var pos   = e.GetPosition(null);
            var delta = _dragStart - pos;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _isDragging = true;
            DragDrop.DoDragDrop(ScheduleList, _dragItem, DragDropEffects.Move);
            _isDragging = false;
        }

        private void ScheduleList_Drop(object sender, DragEventArgs e)
        {
            if (_dragItem == null) return;

            var target = (e.OriginalSource as FrameworkElement)?.DataContext as ScheduleItem;
            if (target == null || target == _dragItem) return;

            int oldIdx = Schedule.IndexOf(_dragItem);
            int newIdx = Schedule.IndexOf(target);
            if (oldIdx < 0 || newIdx < 0) return;

            Schedule.Move(oldIdx, newIdx);
            UpdateScheduleMarkers(Schedule.ToList().FindIndex(q => q.IsActive));
            _dragItem = null;
        }
    }
}
