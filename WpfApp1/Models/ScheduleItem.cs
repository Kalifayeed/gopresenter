using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace GoPresenter.Models
{
    /// <summary>
    /// A live schedule entry wrapping an item (Song, ScripturePassage, Announcement, MediaItem, etc.).
    /// Implements <see cref="INotifyPropertyChanged"/> so the UI stays in sync.
    /// </summary>
    public class ScheduleItem : INotifyPropertyChanged
    {
        private bool    _isActive;
        private bool    _isNext;
        private string? _backgroundImagePath;

        public object Item { get; }

        public ScheduleItem(object item)
        {
            Item = item;
        }

        /// <summary>Optional per-item background image path. Overrides the global theme when set.</summary>
        public string? BackgroundImagePath
        {
            get => _backgroundImagePath;
            set
            {
                _backgroundImagePath = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasCustomBackground));
                OnPropertyChanged(nameof(BackgroundLabel));
            }
        }

        /// <summary>True when this item has a custom background assigned.</summary>
        public bool HasCustomBackground => !string.IsNullOrWhiteSpace(_backgroundImagePath);

        /// <summary>Short label shown in the schedule row when a custom background is set.</summary>
        public string BackgroundLabel => HasCustomBackground ? "🖼" : string.Empty;

        public string Title
        {
            get
            {
                return Item switch
                {
                    Song s => s.Title,
                    ScriptureVerse v => v.Reference,
                    ScripturePassage p => p.Reference,
                    Announcement a => a.Title,
                    MediaItem m => m.Label,
                    _ => "Unknown"
                };
            }
        }

        public string Artist
        {
            get
            {
                return Item switch
                {
                    Song s => s.Artist,
                    ScriptureVerse v => v.Translation,
                    ScripturePassage p => p.Translation,
                    Announcement a => "Announcement",
                    MediaItem m => char.ToUpper(m.MediaType[0]) + m.MediaType.Substring(1),
                    _ => string.Empty
                };
            }
        }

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

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
