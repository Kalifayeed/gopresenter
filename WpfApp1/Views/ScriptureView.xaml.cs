using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GoPresenter.Models;
using GoPresenter.Repositories;

namespace GoPresenter.Views
{
    /// <summary>
    /// Scripture view: browse by book/chapter/verse or search by keyword.
    /// Supports sending the full passage or stepping verse-by-verse as a slideshow.
    /// </summary>
    public partial class ScriptureView : UserControl
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>Raised to push text to the secondary (audience) monitor.</summary>
        public event Action<string>? SendToOutputRequested;

        // ── State ─────────────────────────────────────────────────────────────

        private List<ScriptureVerse>  _currentVerses  = new();
        private int                   _slideshowIndex = -1;   // -1 = not in slideshow
        private bool                  _loading        = false; // prevents re-entrant events

        // ICommand shim so slide cards can bind a click
        public ICommand SelectSlideCommand { get; }

        // ── Construction ──────────────────────────────────────────────────────

        public ScriptureView()
        {
            InitializeComponent();
            DataContext = this;

            SelectSlideCommand = new RelayCommand<ScriptureVerse>(v =>
            {
                if (v != null) SendVerse(v);
            });

            Loaded += async (_, _) => await InitAsync();
        }

        // ── Initialisation ────────────────────────────────────────────────────

        private async Task InitAsync()
        {
            TbStatus.Text = "Checking Bible database…";

            if (!ScriptureRepository.IsSeeded())
            {
                TbStatus.Text = "Downloading KJV Bible (first run)…";

                var progress = new Progress<(int done, int total)>(p =>
                    Dispatcher.Invoke(() =>
                        TbStatus.Text = $"Downloading… {p.done}/{p.total} verses"));

                try
                {
                    await Task.Run(() => ScriptureRepository.SeedKjvAsync(progress).GetAwaiter().GetResult());
                }
                catch (Exception ex)
                {
                    TbStatus.Text = $"Download failed: {ex.Message}";
                    return;
                }
            }

            // Populate book list
            _loading = true;
            foreach (var book in ScriptureRepository.AllBooks)
                CbBook.Items.Add(book);
            _loading = false;

            TbStatus.Text = "Ready";
        }

        // ── Reference pickers ─────────────────────────────────────────────────

        private void CbBook_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || CbBook.SelectedItem is not string book) return;

            _loading = true;
            CbChapter.Items.Clear();
            foreach (var ch in ScriptureRepository.GetChapters(book))
                CbChapter.Items.Add(ch);

            CbChapter.SelectedIndex = 0;
            _loading = false;

            UpdateVerseRangeFromChapter();
        }

        private void CbChapter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            UpdateVerseRangeFromChapter();
        }

        private void UpdateVerseRangeFromChapter()
        {
            if (CbBook.SelectedItem is not string book ||
                CbChapter.SelectedItem is not int chapter) return;

            var verses = ScriptureRepository.GetChapter(book, chapter);
            int count  = verses.Count;
            TbVerseFrom.Text = "1";
            TbVerseTo.Text   = count.ToString();
        }

        private void BtnLoadPassage_Click(object sender, RoutedEventArgs e)
        {
            if (CbBook.SelectedItem    is not string book)    return;
            if (CbChapter.SelectedItem is not int    chapter) return;

            if (!int.TryParse(TbVerseFrom.Text.Trim(), out int from) || from < 1) from = 1;
            if (!int.TryParse(TbVerseTo.Text.Trim(),   out int to)   || to < from) to = from;

            TbSearch.TextChanged -= TbSearch_TextChanged;
            TbSearch.Text = string.Empty;
            TbSearch.TextChanged += TbSearch_TextChanged;

            var passage = ScriptureRepository.GetPassage(book, chapter, from, to);
            ShowPassage(passage.Verses, $"{book} {chapter}:{from}" + (to > from ? $"–{to}" : ""));
        }

        // ── Tab switching ─────────────────────────────────────────────────────

        private void BtnTabBrowse_Click(object sender, RoutedEventArgs e)
        {
            PanelBrowse.Visibility   = Visibility.Visible;
            PanelSearch.Visibility   = Visibility.Collapsed;
            PanelNoResults.Visibility = Visibility.Collapsed;

            BtnTabBrowse.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3182CE"));
            BtnTabBrowse.Foreground = System.Windows.Media.Brushes.White;
            BtnTabSearch.Background = System.Windows.Media.Brushes.Transparent;
            BtnTabSearch.Foreground = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#718096"));
        }

        private void BtnTabSearch_Click(object sender, RoutedEventArgs e)
        {
            PanelSearch.Visibility  = Visibility.Visible;
            PanelBrowse.Visibility  = Visibility.Collapsed;

            BtnTabSearch.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3182CE"));
            BtnTabSearch.Foreground = System.Windows.Media.Brushes.White;
            BtnTabBrowse.Background = System.Windows.Media.Brushes.Transparent;
            BtnTabBrowse.Foreground = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#718096"));

            TbSearch.Focus();
        }

        // ── Keyword search ────────────────────────────────────────────────────

        private void BtnSearch_Click(object sender, RoutedEventArgs e) => RunSearch();

        private void TbSearch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) RunSearch();
        }

        /// <summary>Auto-search after a short delay while the user is typing.</summary>
        private void TbSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Hide no-results state while user is editing
            PanelNoResults.Visibility = Visibility.Collapsed;

            var q = TbSearch.Text.Trim();
            if (q.Length == 0)
            {
                ResultsList.ItemsSource = null;
                TbStatus.Text = "Ready";
            }
        }

        private void RunSearch()
        {
            var q = TbSearch.Text.Trim();
            if (q.Length == 0)
            {
                TbStatus.Text = "Type something to search";
                return;
            }

            if (!ScriptureRepository.IsSeeded())
            {
                TbStatus.Text = "Bible not loaded yet — please wait";
                return;
            }

            TbStatus.Text = "Searching…";
            var results = ScriptureRepository.Search(q, limit: 100);
            ResultsList.ItemsSource = results;

            if (results.Count == 0)
            {
                PanelNoResults.Visibility  = Visibility.Visible;
                TbNoResultsMsg.Text        = $"No verses found for \"{q}\"";
                TbStatus.Text              = "No results";
            }
            else
            {
                PanelNoResults.Visibility = Visibility.Collapsed;
                TbStatus.Text = $"{results.Count} verse(s) matched \"{q}\"";
            }
        }

        private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ResultsList.SelectedItem is not ScriptureVerse v) return;

            // Show the full chapter around this verse
            var passage = ScriptureRepository.GetPassage(v.Book, v.Chapter, v.Verse, v.Verse);
            ShowPassage(passage.Verses, v.Reference);

            // Scroll the main list to show that verse
            Dispatcher.InvokeAsync(() => SlidesScroller.ScrollToTop(), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        // ── Passage display ───────────────────────────────────────────────────

        private void ShowPassage(List<ScriptureVerse> verses, string reference)
        {
            _currentVerses  = verses;
            _slideshowIndex = -1;

            TbPassageRef.Text         = reference;
            TbVerseCount.Text         = verses.Count == 1 ? "1 verse" : $"{verses.Count} verses";
            VerseCountBadge.Visibility = Visibility.Visible;

            SlidesList.ItemsSource = verses;

            PanelEmpty.Visibility    = Visibility.Collapsed;
            SlidesScroller.Visibility = Visibility.Visible;

            BtnSendPassage.IsEnabled   = verses.Count > 0;
            BtnSendSlideshow.IsEnabled = verses.Count > 0;
            TbSlideshowPos.Visibility  = Visibility.Collapsed;

            TbStatus.Text = $"Loaded {verses.Count} verse(s)";
        }

        // ── Send to screen ────────────────────────────────────────────────────

        /// <summary>Sends a single verse to the output.</summary>
        private void SendVerse(ScriptureVerse v)
        {
            SendToOutputRequested?.Invoke(v.FullText);
        }

        private void BtnSendVerse_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.Tag is ScriptureVerse v)
                SendVerse(v);
        }

        /// <summary>Sends all verses concatenated as one block.</summary>
        private void BtnSendPassage_Click(object sender, RoutedEventArgs e)
        {
            if (_currentVerses.Count == 0) return;

            var lines  = _currentVerses.Select(v => $"[{v.Verse}] {v.Text}");
            var text   = string.Join(" ", lines);
            var first  = _currentVerses.First();
            var last   = _currentVerses.Last();
            var refStr = first.Verse == last.Verse
                ? first.Reference
                : $"{first.Book} {first.Chapter}:{first.Verse}–{last.Verse}";

            SendToOutputRequested?.Invoke($"{text}\n\n— {refStr} (KJV)");
        }

        /// <summary>
        /// Steps verse-by-verse: each click sends the next verse.
        /// Resets when it reaches the end.
        /// </summary>
        private void BtnSendSlideshow_Click(object sender, RoutedEventArgs e)
        {
            if (_currentVerses.Count == 0) return;

            _slideshowIndex++;
            if (_slideshowIndex >= _currentVerses.Count)
            {
                _slideshowIndex = -1;
                TbSlideshowPos.Visibility = Visibility.Collapsed;
                BtnSendSlideshow.Content = "🎞  Verse-by-Verse Slideshow";
                return;
            }

            var v = _currentVerses[_slideshowIndex];
            SendToOutputRequested?.Invoke(v.FullText);

            TbSlideshowPos.Text       = $"Verse {_slideshowIndex + 1} of {_currentVerses.Count}";
            TbSlideshowPos.Visibility = Visibility.Visible;
            BtnSendSlideshow.Content  = _slideshowIndex < _currentVerses.Count - 1
                ? "▶  Next Verse"
                : "↩  Restart";

            // Scroll slide into view
            if (SlidesList.ItemContainerGenerator.ContainerFromIndex(_slideshowIndex) is FrameworkElement fe)
                fe.BringIntoView();
        }
    }

    // ── Minimal relay command ──────────────────────────────────────────────────

    internal sealed class RelayCommand<T> : ICommand
    {
        private readonly Action<T?> _execute;

        public RelayCommand(Action<T?> execute) => _execute = execute;

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => _execute(parameter is T t ? t : default);

        public event EventHandler? CanExecuteChanged
        {
            add    { }
            remove { }
        }
    }
}
