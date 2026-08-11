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
        public event Action<string, string, double>? SendToOutputRequested;

        /// <summary>Raised to push text to the primary (preview) monitor.</summary>
        public event Action<string?, string, double>? PreviewNextOutputRequested;

        // ── State ─────────────────────────────────────────────────────────────

        private List<ScriptureVerse>  _currentVerses  = new();
        private bool                  _loading        = false; // prevents re-entrant events
        private bool                  _isSyncing      = false;

        // ── Construction ──────────────────────────────────────────────────────

        public ScriptureView()
        {
            InitializeComponent();
            DataContext = this;

            Loaded += async (_, _) => await InitAsync();
        }

        public void OpenDropdown(UIElement target)
        {
            ScripturePopup.PlacementTarget = target;
            ScripturePopup.IsOpen = true;
        }

        public IReadOnlyList<string> GetAvailableTranslations() => ScriptureRepository.Translations;

        public void SetTranslation(string translation)
        {
            if (CbTranslation != null)
            {
                CbTranslation.SelectedItem = translation;
            }
        }

        public void SetFontSize(double size)
        {
            if (CbFontSize != null)
            {
                foreach (ComboBoxItem item in CbFontSize.Items)
                {
                    if (item.Tag?.ToString() == size.ToString() || item.Content?.ToString() == size.ToString())
                    {
                        CbFontSize.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        public void SetFontColor(string hex)
        {
            if (CbFontColor != null)
            {
                foreach (ComboBoxItem item in CbFontColor.Items)
                {
                    if (item.Tag?.ToString() == hex)
                    {
                        CbFontColor.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        // ── Initialisation ────────────────────────────────────────────────────

        private async Task InitAsync()
        {
            TbStatus.Text = "Checking Bible database…";
            LbAllBooks.ItemsSource = ScriptureRepository.AllBooks;

            // Populate Translations FIRST so the dropdown is never empty
            _loading = true;
            foreach (var t in ScriptureRepository.Translations)
                CbTranslation.Items.Add(t);
            // Default to KJV
            CbTranslation.SelectedItem = CbTranslation.Items.Contains("KJV") ? "KJV" : CbTranslation.Items[0];
            _loading = false;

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

        private void LbAllBooks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbAllBooks.SelectedItem is string book)
            {
                TbBrowseInput.Text = book + " ";
                TbBrowseInput.CaretIndex = TbBrowseInput.Text.Length;
                TbBrowseInput.Focus();
                LbAllBooks.SelectedItem = null;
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
            
            if (!string.IsNullOrEmpty(remainder))
            {
                var numsMatch = System.Text.RegularExpressions.Regex.Matches(remainder, @"\d+");
                if (numsMatch.Count >= 1) chapter = int.Parse(numsMatch[0].Value);
                if (numsMatch.Count >= 2) startVerse = int.Parse(numsMatch[1].Value);
            }
            
            // 3. Validate bounds against DB
            var chapters = ScriptureRepository.GetChapters(book);
            if (!chapters.Contains(chapter))
            {
                chapter = chapters.Count > 0 ? chapters.Last() : 1;
            }
            
            int maxVerse = 1;
            var versesInChapter = ScriptureRepository.GetChapter(book, chapter, CbTranslation.SelectedItem?.ToString() ?? "KJV");
            if (versesInChapter.Count > 0)
            {
                maxVerse = versesInChapter.Last().Verse;
                if (startVerse > maxVerse) startVerse = maxVerse;
                if (startVerse < 1) startVerse = 1;
            }
            
            TbSearch.TextChanged -= TbSearch_TextChanged;
            TbSearch.Text = string.Empty;
            TbSearch.TextChanged += TbSearch_TextChanged;

            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";
            var passage = ScriptureRepository.GetPassage(book, chapter, 1, maxVerse, translation);
            ShowPassage(passage.Verses, $"{book} {chapter}");
            
            var targetVerse = passage.Verses.FirstOrDefault(v => v.Verse == startVerse);
            if (targetVerse != null)
            {
                SlidesListPrimary.SelectedItem = targetVerse;
                SlidesListPrimary.ScrollIntoView(targetVerse);
                PreviewNextOutputRequested?.Invoke(targetVerse.FullText, GetSelectedColor(), GetSelectedFontSize());

                Dispatcher.InvokeAsync(() => {
                    if (SlidesListPrimary.ItemContainerGenerator.ContainerFromItem(targetVerse) is System.Windows.Controls.ListBoxItem item)
                        item.Focus();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            
            // Format the input nicely so they see what was parsed
            TbBrowseInput.Text = $"{book} {chapter}" + 
                (System.Text.RegularExpressions.Regex.Matches(remainder, @"\d+").Count > 1 ? $":{startVerse}" : "");
            TbBrowseInput.CaretIndex = TbBrowseInput.Text.Length;
        }

        private async void CbTranslation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";


            if (_currentVerses.Count == 0) return;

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

            // Remember which verse index was live on the secondary monitor before reloading
            int secondaryIdx = SlidesListSecondary.SelectedIndex;
            bool secondaryWasVisible = SlidesListSecondary.ItemsSource != null && secondaryIdx >= 0;

            ShowPassage(passage.Verses, refStr);

            // If the secondary monitor was already showing a verse, update it to the new translation
            if (secondaryWasVisible && passage.Verses.Count > 0)
            {
                int newIdx = Math.Min(secondaryIdx, passage.Verses.Count - 1);
                SlidesListSecondary.ItemsSource = passage.Verses;
                _isSyncing = true;
                SlidesListSecondary.SelectedIndex = newIdx;
                _isSyncing = false;
                if (SlidesListSecondary.SelectedItem is ScriptureVerse liveVerse)
                {
                    if (SlidesListSecondary.SelectedItem != null)
                        SlidesListSecondary.ScrollIntoView(SlidesListSecondary.SelectedItem);
                    SendToOutputRequested?.Invoke(liveVerse.FullText, GetSelectedColor(), GetSelectedFontSize());
                }
            }
        }

        // ── Tab switching ─────────────────────────────────────────────────────

        private void BtnTabBrowse_Click(object sender, RoutedEventArgs e)
        {
            PanelBrowse.Visibility   = Visibility.Visible;
            PanelSearch.Visibility   = Visibility.Collapsed;
            PanelNoResults.Visibility = Visibility.Collapsed;
            LbAllBooks.Visibility    = Visibility.Visible;
            ResultsList.Visibility   = Visibility.Collapsed;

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
            LbAllBooks.Visibility   = Visibility.Collapsed;
            ResultsList.Visibility  = Visibility.Visible;

            BtnTabSearch.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#3182CE"));
            BtnTabSearch.Foreground = System.Windows.Media.Brushes.White;
            BtnTabBrowse.Background = System.Windows.Media.Brushes.Transparent;
            BtnTabBrowse.Foreground = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#718096"));

            TbSearch.Focus();
        }

        // ── Keyword search ────────────────────────────────────────────────────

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

        private void LoadVerseFromSearchResult(ScriptureVerse v)
        {
            // Show the full chapter around this verse
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";
            
            // Get max verse for the chapter to load the whole chapter
            int maxVerse = 1;
            var versesInChapter = ScriptureRepository.GetChapter(v.Book, v.Chapter, translation);
            if (versesInChapter.Count > 0)
                maxVerse = versesInChapter.Last().Verse;

            var passage = ScriptureRepository.GetPassage(v.Book, v.Chapter, 1, maxVerse, translation);
            ShowPassage(passage.Verses, $"{v.Book} {v.Chapter}");

            // Scroll the main list to show that verse
            var targetVerse = passage.Verses.FirstOrDefault(verse => verse.Verse == v.Verse);
            if (targetVerse != null)
            {
                SlidesListPrimary.SelectedItem = targetVerse;
                SlidesListPrimary.ScrollIntoView(targetVerse);
                PreviewNextOutputRequested?.Invoke(targetVerse.FullText, GetSelectedColor(), GetSelectedFontSize());

                Dispatcher.InvokeAsync(() => {
                    if (SlidesListPrimary.ItemContainerGenerator.ContainerFromItem(targetVerse) is System.Windows.Controls.ListBoxItem item)
                        item.Focus();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private void ResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ResultsList.SelectedItem is ScriptureVerse v)
                LoadVerseFromSearchResult(v);
        }

        private void ResultsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(ResultsList, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is ScriptureVerse v)
            {
                if (ResultsList.SelectedItem == v)
                {
                    LoadVerseFromSearchResult(v);
                }
            }
        }

        // ── Passage display ───────────────────────────────────────────────────

        private void ShowPassage(List<ScriptureVerse> verses, string reference)
        {
            _currentVerses  = verses;

            SlidesListPrimary.ItemsSource = verses;
            if (verses.Count > 0)
            {
                SlidesListPrimary.SelectedIndex = 0;
                PreviewNextOutputRequested?.Invoke(verses[0].FullText, GetSelectedColor(), GetSelectedFontSize());
            }
            // Wait for Enter to load to secondary

            PanelEmpty.Visibility    = Visibility.Collapsed;
            PanelLists.Visibility    = Visibility.Visible;

            TbStatus.Text = $"Loaded {verses.Count} verse(s)";
        }

        public void RefreshPreview()
        {
            if (SlidesListPrimary?.SelectedItem is ScriptureVerse primaryVerse)
            {
                PreviewNextOutputRequested?.Invoke(primaryVerse.FullText, GetSelectedColor(), GetSelectedFontSize());
                return;
            }
            else if (SlidesListPrimary?.Items.Count > 0)
            {
                SlidesListPrimary.SelectedIndex = 0;
                if (SlidesListPrimary.SelectedItem is ScriptureVerse firstVerse)
                {
                    PreviewNextOutputRequested?.Invoke(firstVerse.FullText, GetSelectedColor(), GetSelectedFontSize());
                    return;
                }
            }

            PreviewNextOutputRequested?.Invoke(null, GetSelectedColor(), GetSelectedFontSize());
        }

        // ── Send to screen ────────────────────────────────────────────────────

        private string GetSelectedColor()
        {
            if (CbFontColor?.SelectedItem is ComboBoxItem item && item.Tag is string hex)
                return hex;
            return "#FFFFFF";
        }

        private double GetSelectedFontSize()
        {
            if (CbFontSize?.SelectedItem is ComboBoxItem item)
            {
                string? val = item.Tag as string ?? item.Content?.ToString();
                if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double size))
                    return size;
            }
            else if (CbFontSize != null && !string.IsNullOrWhiteSpace(CbFontSize.Text))
            {
                if (double.TryParse(CbFontSize.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double typedSize))
                    return typedSize;
            }
            return 40.0;
        }

        private void CbFontColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

        private void CbFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

        private void UpdateDisplays()
        {
            if (SlidesListPrimary?.SelectedItem is ScriptureVerse primaryVerse)
            {
                PreviewNextOutputRequested?.Invoke(primaryVerse.FullText, GetSelectedColor(), GetSelectedFontSize());
            }

            if (SlidesListSecondary?.SelectedItem is ScriptureVerse secondaryVerse)
            {
                SendToOutputRequested?.Invoke(secondaryVerse.FullText, GetSelectedColor(), GetSelectedFontSize());
            }
        }

        private void SlidesListPrimary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SlidesListPrimary.SelectedItem is ScriptureVerse verse)
            {
                PreviewNextOutputRequested?.Invoke(verse.FullText, GetSelectedColor(), GetSelectedFontSize());
            }
        }

        private void SlidesListPrimary_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SlidesListPrimary, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is ScriptureVerse verse)
            {
                SlidesListPrimary.SelectedItem = verse;
                PreviewNextOutputRequested?.Invoke(verse.FullText, GetSelectedColor(), GetSelectedFontSize());
            }
        }

        private void SlidesListSecondary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isSyncing)
            {
                if (SlidesListSecondary.SelectedItem is ScriptureVerse verse)
                {
                    SendToOutputRequested?.Invoke(verse.FullText, GetSelectedColor(), GetSelectedFontSize());
                }
            }
        }

        private void SlidesListSecondary_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SlidesListSecondary, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is ScriptureVerse verse)
            {
                SlidesListSecondary.SelectedItem = verse;
                SendToOutputRequested?.Invoke(verse.FullText, GetSelectedColor(), GetSelectedFontSize());
            }
        }
        
        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.OriginalSource is not TextBox)
            {
                if (_currentVerses != null && _currentVerses.Count > 0)
                {
                    if (SlidesListPrimary.SelectedIndex < 0 && SlidesListPrimary.Items.Count > 0)
                    {
                        SlidesListPrimary.SelectedIndex = 0;
                    }
                    
                    if (SlidesListPrimary.SelectedItem != null)
                    {
                        if (SlidesListSecondary.ItemsSource != SlidesListPrimary.ItemsSource)
                        {
                            SlidesListSecondary.ItemsSource = SlidesListPrimary.ItemsSource;
                        }
                        
                        _isSyncing = true;
                        SlidesListSecondary.SelectedIndex = SlidesListPrimary.SelectedIndex;
                        if (SlidesListSecondary.SelectedItem != null)
                            SlidesListSecondary.ScrollIntoView(SlidesListSecondary.SelectedItem);
                        _isSyncing = false;
                        
                        if (SlidesListPrimary.SelectedItem is ScriptureVerse verse)
                        {
                            SendToOutputRequested?.Invoke(verse.FullText, GetSelectedColor(), GetSelectedFontSize());
                        }
                    }
                    e.Handled = true;
                }
            }
        }
    }
}
