using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GoPresenter.Models
{
    /// <summary>
    /// A live schedule entry wrapping a <see cref="Song"/>.
    /// Implements <see cref="INotifyPropertyChanged"/> so the UI stays in sync.
    /// </summary>
    public class ScheduleItem : INotifyPropertyChanged
    {
        private bool _isActive;
        private bool _isNext;

        public Song Song { get; }

        /// <summary>Displayed title (delegated to the wrapped song).</summary>
        public string Title  => Song.Title;
        public string Artist => Song.Artist;

        /// <summary>True when this item is currently live on the secondary monitor.</summary>
        public bool IsActive
        {
            get => _isActive;
            set { _isActive = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusLabel)); }
        }

        /// <summary>True when this item is the next-up song shown on the primary monitor.</summary>
        public bool IsNext
        {
            get => _isNext;
            set { _isNext = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusLabel)); }
        }

        public string StatusLabel =>
            IsActive ? "LIVE" :
            IsNext   ? "NEXT" :
            string.Empty;

        public ScheduleItem(Song song)
        {
            Song = song;
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
