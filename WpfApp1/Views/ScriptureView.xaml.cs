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

            if (!ScriptureRepository.IsVersionSeeded("KJV"))
            {
                TbStatus.Text = "Downloading KJV (first run)…";

                var progress = new Progress<(int done, int total)>(p =>
                    Dispatcher.Invoke(() =>
                        TbStatus.Text = $"Downloading… {p.done}/{p.total} verses"));

                try
                {
                    await Task.Run(() => ScriptureRepository.SeedVersionAsync("KJV", progress).GetAwaiter().GetResult());
                }
                catch (Exception ex)
                {
                    TbStatus.Text = $"Download failed: {ex.Message}";
                    return;
                }
            }

            // Populate Translations
            _loading = true;
            foreach (var t in ScriptureRepository.Translations)
                CbTranslation.Items.Add(t);
            CbTranslation.SelectedIndex = 0;
            _loading = false;

            TbStatus.Text = "Ready";
        }

        // ── Smart Input (Browse) ──────────────────────────────────────────────

        private string? _suggestedBook = null;

        private void TbBrowseInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            string input = TbBrowseInput.Text;
            if (string.IsNullOrWhiteSpace(input))
            {
                LbBookSuggestions.ItemsSource = null;
                LbBookSuggestions.Visibility = Visibility.Collapsed;
                _suggestedBook = null;
                return;
            }

            // Don't auto-suggest if they've already typed numbers for chapter/verse
            if (System.Text.RegularExpressions.Regex.IsMatch(input, @"\d") && 
                !input.StartsWith("1") && !input.StartsWith("2") && !input.StartsWith("3"))
            {
                LbBookSuggestions.ItemsSource = null;
                LbBookSuggestions.Visibility = Visibility.Collapsed;
                _suggestedBook = null;
                return;
            }

            string strippedInput = input.Replace(" ", "").ToLowerInvariant();
            var matches = ScriptureRepository.AllBooks
                .Where(b => b.Replace(" ", "").ToLowerInvariant().StartsWith(strippedInput))
                .ToList();
                
            // If input ends with space, user is likely typing chapters
            if (matches.Count > 0 && input.Trim().Length == input.Length)
            {
                LbBookSuggestions.ItemsSource = matches;
                LbBookSuggestions.Visibility = Visibility.Visible;
                _suggestedBook = matches.First();
            }
            else
            {
                LbBookSuggestions.ItemsSource = null;
                LbBookSuggestions.Visibility = Visibility.Collapsed;
                _suggestedBook = null;
            }
        }

        private void LbBookSuggestions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbBookSuggestions.SelectedItem is string book)
            {
                TbBrowseInput.Text = book + " ";
                TbBrowseInput.CaretIndex = TbBrowseInput.Text.Length;
                TbBrowseInput.Focus();
                
                // Unselect so they can click it again if they backspace
                LbBookSuggestions.SelectedItem = null;
            }
        }

        private void TbBrowseInput_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Tab)
            {
                if (!string.IsNullOrEmpty(_suggestedBook))
                {
                    TbBrowseInput.Text = _suggestedBook + " ";
                    TbBrowseInput.CaretIndex = TbBrowseInput.Text.Length;
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter)
            {
                LoadPassageFromInput();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && LbBookSuggestions.Visibility == Visibility.Visible && LbBookSuggestions.Items.Count > 0)
            {
                LbBookSuggestions.SelectedIndex = 0;
                if (LbBookSuggestions.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item)
                    item.Focus();
                e.Handled = true;
            }
        }

        private void LoadPassageFromInput()
        {
            string input = TbBrowseInput.Text.Trim();
            if (string.IsNullOrEmpty(input)) return;
            
            // 1. Extract book and remainder
            string? book = null;
            string remainder = "";
            
            // Try to match exact book names from longest to shortest
            foreach (var b in ScriptureRepository.AllBooks.OrderByDescending(x => x.Length))
            {
                if (input.StartsWith(b, StringComparison.OrdinalIgnoreCase))
                {
                    // Ensure the match is a full word (next char is space, colon, or end)
                    if (input.Length == b.Length || !char.IsLetter(input[b.Length]))
                    {
                        book = b;
                        remainder = input.Substring(b.Length).Trim();
                        break;
                    }
                }
            }
            
            // Fallback for fuzzy inputs like "gen 1 2" without tabbing
            if (book == null)
            {
                var match = System.Text.RegularExpressions.Regex.Match(input, @"^(\d\s*[a-zA-Z]+|[a-zA-Z]+)\s*(.*)$");
                if (match.Success)
                {
                    string prefix = match.Groups[1].Value.Replace(" ", "");
                    book = ScriptureRepository.AllBooks.FirstOrDefault(b => 
                        b.Replace(" ", "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                    remainder = match.Groups[2].Value.Trim();
                }
            }
            
            if (book == null)
            {
                TbStatus.Text = "Could not recognise Bible book.";
                return;
            }
            
            // 2. Parse chapter and verses
            int chapter = 1;
            int startVerse = 1;
            int endVerse = -1;
            
            if (!string.IsNullOrEmpty(remainder))
            {
                var numsMatch = System.Text.RegularExpressions.Regex.Matches(remainder, @"\d+");
                if (numsMatch.Count >= 1) chapter = int.Parse(numsMatch[0].Value);
                if (numsMatch.Count >= 2) startVerse = int.Parse(numsMatch[1].Value);
                if (numsMatch.Count >= 3) endVerse = int.Parse(numsMatch[2].Value);
            }
            
            // 3. Validate bounds against DB
            var chapters = ScriptureRepository.GetChapters(book);
            if (!chapters.Contains(chapter))
            {
                chapter = chapters.Count > 0 ? chapters.Last() : 1;
            }
            
            var versesInChapter = ScriptureRepository.GetChapter(book, chapter, CbTranslation.SelectedItem?.ToString() ?? "KJV");
            if (versesInChapter.Count > 0)
            {
                int maxVerse = versesInChapter.Last().Verse;
                if (startVerse > maxVerse) startVerse = maxVerse;
                if (startVerse < 1) startVerse = 1;
                
                if (endVerse == -1) 
                {
                    // If they typed "Gen 1", load whole chapter. If "Gen", load whole chapter 1.
                    if (System.Text.RegularExpressions.Regex.Matches(remainder, @"\d+").Count <= 1)
                    {
                        startVerse = 1;
                        endVerse = maxVerse;
                    }
                    else
                    {
                        endVerse = startVerse;
                    }
                }
                else
                {
                    if (endVerse > maxVerse) endVerse = maxVerse;
                    if (endVerse < startVerse) endVerse = startVerse;
                }
            }
            else
            {
                endVerse = startVerse;
            }
            
            TbSearch.TextChanged -= TbSearch_TextChanged;
            TbSearch.Text = string.Empty;
            TbSearch.TextChanged += TbSearch_TextChanged;

            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";
            var passage = ScriptureRepository.GetPassage(book, chapter, startVerse, endVerse, translation);
            ShowPassage(passage.Verses, $"{book} {chapter}:{startVerse}" + (endVerse > startVerse ? $"–{endVerse}" : ""));
            
            // Format the input nicely so they see what was parsed
            TbBrowseInput.Text = $"{book} {chapter}" + 
                (System.Text.RegularExpressions.Regex.Matches(remainder, @"\d+").Count > 1 ? $":{startVerse}" : "") +
                (endVerse > startVerse && System.Text.RegularExpressions.Regex.Matches(remainder, @"\d+").Count > 2 ? $"-{endVerse}" : "");
            TbBrowseInput.CaretIndex = TbBrowseInput.Text.Length;
        }

        private async void CbTranslation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _currentVerses.Count == 0) return;
            
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";

            if (!ScriptureRepository.IsVersionSeeded(translation))
            {
                TbStatus.Text = $"Downloading {translation} Bible…";
                var progress = new Progress<(int done, int total)>(p =>
                    Dispatcher.Invoke(() =>
                        TbStatus.Text = $"Downloading {translation}… {p.done}/{p.total} verses"));

                try
                {
                    await Task.Run(() => ScriptureRepository.SeedVersionAsync(translation, progress).GetAwaiter().GetResult());
                }
                catch (Exception ex)
                {
                    TbStatus.Text = $"Download failed: {ex.Message}";
                    return;
                }
                TbStatus.Text = "Ready";
            }

            // Reload the currently showing passage in the new translation
            var first = _currentVerses.First();
            var last = _currentVerses.Last();
            var passage = ScriptureRepository.GetPassage(first.Book, first.Chapter, first.Verse, last.Verse, translation);
            
            string refStr = $"{first.Book} {first.Chapter}:{first.Verse}" + (last.Verse > first.Verse ? $"–{last.Verse}" : "");
            ShowPassage(passage.Verses, refStr);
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

        private async void RunSearch()
        {
            string q = TbSearch.Text.Trim();
            if (q.Length < 3)
            {
                ResultsList.ItemsSource = null;
                TbStatus.Text = "Ready";
                return;
            }

            TbStatus.Text = "Searching…";
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";

            if (!ScriptureRepository.IsVersionSeeded(translation))
            {
                TbStatus.Text = $"Downloading {translation} Bible…";
                var progress = new Progress<(int done, int total)>(p =>
                    Dispatcher.Invoke(() =>
                        TbStatus.Text = $"Downloading {translation}… {p.done}/{p.total} verses"));
                try
                {
                    await Task.Run(() => ScriptureRepository.SeedVersionAsync(translation, progress).GetAwaiter().GetResult());
                }
                catch (Exception ex)
                {
                    TbStatus.Text = $"Download failed: {ex.Message}";
                    return;
                }
            }

            var results = ScriptureRepository.Search(q, translation, 100);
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
                TbStatus.Text = $"Found {results.Count} verses (showing up to 100).";
            }
        }

        private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ResultsList.SelectedItem is not ScriptureVerse v) return;

            // Show the full chapter around this verse
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";
            var passage = ScriptureRepository.GetPassage(v.Book, v.Chapter, v.Verse, v.Verse, translation);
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

            SendToOutputRequested?.Invoke($"{text}\n\n— {refStr} ({first.Translation})");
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
