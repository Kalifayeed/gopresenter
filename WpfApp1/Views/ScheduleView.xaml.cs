using System;
using System.Collections.Generic;
using System.IO;
using GoPresenter.Helpers;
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

        /// <summary>Raised when the user double-clicks a schedule item to send it straight to live.</summary>
        public event Action<ScheduleItem>? GoLiveRequested;

        /// <summary>Raised when the user sets or clears a custom background on a schedule item.</summary>
        public event Action<ScheduleItem>? BackgroundChanged;

        private bool _suspendAutoSave;

        public ScheduleView()
        {
            InitializeComponent();
            ScheduleList.ItemsSource = Schedule;

            // Keep an automatic backup so the running order survives a restart or crash.
            Schedule.CollectionChanged += (_, args) =>
            {
                if (args.NewItems != null)
                    foreach (ScheduleItem item in args.NewItems) item.PropertyChanged += ScheduleItem_PropertyChanged;
                if (args.OldItems != null)
                    foreach (ScheduleItem item in args.OldItems) item.PropertyChanged -= ScheduleItem_PropertyChanged;
                AutoSave();
            };
        }

        private void ScheduleItem_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScheduleItem.BackgroundImagePath)) AutoSave();
        }

        private void AutoSave()
        {
            if (_suspendAutoSave) return;
            try { SchedulePersistence.Save(SchedulePersistence.AutoSavePath, Schedule); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Schedule auto-save failed: {ex.Message}"); }
        }

        /// <summary>Restores the schedule from the automatic backup (called once at startup).</summary>
        public void RestoreAutoSave()
        {
            if (!File.Exists(SchedulePersistence.AutoSavePath)) return;
            try
            {
                var (items, _) = SchedulePersistence.Load(SchedulePersistence.AutoSavePath);
                ReplaceSchedule(items);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Schedule restore failed: {ex.Message}");
            }
        }

        private void ReplaceSchedule(List<ScheduleItem> items)
        {
            _suspendAutoSave = true;
            try
            {
                Schedule.Clear();
                foreach (var item in items) Schedule.Add(item);
            }
            finally
            {
                _suspendAutoSave = false;
            }
            UpdateScheduleUI();
            AutoSave();
        }

        private void BtnSaveSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (Schedule.Count == 0)
            {
                MessageBox.Show("The schedule is empty — add some items first.", "Save Schedule",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title      = "Save Schedule",
                Filter     = SchedulePersistence.FileFilter,
                DefaultExt = ".gpschedule",
                FileName   = $"Service {DateTime.Now:yyyy-MM-dd}"
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            try
            {
                SchedulePersistence.Save(dlg.FileName, Schedule);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not save the schedule.\n\n{ex.Message}", "Save Schedule",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BtnOpenSchedule_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title  = "Open Schedule",
                Filter = SchedulePersistence.FileFilter
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            if (Schedule.Count > 0 &&
                MessageBox.Show("Replace the current schedule with the one you are opening?", "Open Schedule",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                var (items, skipped) = SchedulePersistence.Load(dlg.FileName);
                ReplaceSchedule(items);
                if (skipped > 0)
                    MessageBox.Show($"{skipped} item(s) could not be found in the library and were skipped.",
                        "Open Schedule", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open the schedule.\n\n{ex.Message}", "Open Schedule",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void AddItem(ScheduleItem item)
        {
            Schedule.Add(item);
            UpdateScheduleUI();
        }

        private void BtnClearSchedule_Click(object sender, RoutedEventArgs e)
        {
            if (Schedule.Count == 0) return;
            if (MessageBox.Show($"Remove all {Schedule.Count} item(s) from the schedule?", "Clear Schedule",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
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

        private void ScheduleList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            // Ignore double-clicks on the row's action buttons (reorder, remove, background).
            for (var d = e.OriginalSource as DependencyObject; d != null && d != ScheduleList; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
                if (d is Button) return;

            var item = ItemsControl.ContainerFromElement(ScheduleList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item?.DataContext is ScheduleItem qi)
            {
                GoLiveRequested?.Invoke(qi);
                e.Handled = true;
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
