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
    public partial class ScriptureView : UserControl, IViewProvider
    {
        // ── Events ────────────────────────────────────────────────────────────

        /// <summary>Raised to push text to the secondary (audience) monitor.</summary>
        public event Action<string?, string, double, string?, string?, double>? SendToOutputRequested;

        /// <summary>Raised to push text to the primary (preview) monitor.</summary>
        public event Action<string?, string, double, string?, string?, double>? PreviewNextOutputRequested;

        public event Action<bool>? SelectionStateChanged;
        public event Action<object>? ItemWentLive;

        /// <summary>
        /// Set by MainWindow: true while this view's slide is the text currently on the
        /// audience output. Style/translation changes only re-push to the output when set,
        /// so they can't bring back content that was cleared or replaced.
        /// </summary>
        public bool OwnsLiveOutput { get; set; }

        public ScripturePassage? SelectedPassage
        {
            get
            {
                if (_currentVerses == null || _currentVerses.Count == 0) return null;
                // Capture which slide the user currently has highlighted so the schedule
                // can restore the exact verse when navigating back.
                int selectedVerseNumber = (SlidesListPrimary?.SelectedItem is ScriptureVerse sv)
                    ? sv.Verse
                    : _currentVerses.First().Verse;
                return new ScripturePassage
                {
                    Book = _currentVerses.First().Book,
                    Chapter = _currentVerses.First().Chapter,
                    StartVerse = _currentVerses.First().Verse,
                    EndVerse = _currentVerses.Last().Verse,
                    Translation = _currentVerses.First().Translation,
                    Verses = _currentVerses.ToList(),
                    SelectedVerseNumber = selectedVerseNumber
                };
            }
        }

        // ── State ─────────────────────────────────────────────────────────────

        private List<ScriptureVerse>  _currentVerses  = new();
        private bool                  _loading        = false; // prevents re-entrant events
        private bool                  _isSyncing      = false;
        private CancellationTokenSource? _searchCts  = null;  // for debounced search

        // ── Construction ──────────────────────────────────────────────────────

        public ScriptureView()
        {
            InitializeComponent();
            DataContext = this;
            
            // Extract the preview and live panels so MainWindow can host them globally
            if (PrimaryPanelGrid.Parent is Grid parentGrid1)
            {
                parentGrid1.Children.Remove(PrimaryPanelGrid);
            }
            if (SecondaryPanelGrid.Parent is Grid parentGrid2)
            {
                parentGrid2.Children.Remove(SecondaryPanelGrid);
            }
            // Put PanelEmpty inside PrimaryPanelGrid so it shows up in the global preview when nothing is selected
            if (PanelEmpty.Parent is Grid parentGrid3)
            {
                parentGrid3.Children.Remove(PanelEmpty);
                Grid.SetRow(PanelEmpty, 2);
                Grid.SetColumn(PanelEmpty, 0);
                PrimaryPanelGrid.Children.Add(PanelEmpty);
            }

            Loaded += async (_, _) => await InitAsync();
        }

        public UIElement PreviewPanel => PrimaryPanelGrid;

        /// <summary>Shows which passage is loaded in the preview and live lists.</summary>
        private void UpdateItemNames()
        {
            TbPrimaryItemName.Text   = DescribeVerses(SlidesListPrimary.ItemsSource);
            TbSecondaryItemName.Text = DescribeVerses(SlidesListSecondary.ItemsSource);
        }

        private static string DescribeVerses(System.Collections.IEnumerable? source)
        {
            var verses = source?.OfType<ScriptureVerse>().ToList();
            if (verses == null || verses.Count == 0) return "—";

            var first = verses[0];
            var last  = verses[^1];
            var range = last.Verse > first.Verse ? $"{first.Verse}-{last.Verse}" : $"{first.Verse}";
            return $"{first.Book} {first.Chapter}:{range} ({first.Translation})";
        }
        public UIElement LivePanel => SecondaryPanelGrid;

        public void OpenDropdown(UIElement target)
        {
            ScripturePopup.PlacementTarget = target;
            ScripturePopup.IsOpen = true;
        }

        public void SelectPassage(ScripturePassage passage)
        {
            ShowPassage(passage.Verses, passage.Reference);
            SetTranslation(passage.Translation);

            // Restore the verse that was highlighted when this passage was added to the schedule.
            if (passage.SelectedVerseNumber > 0)
            {
                var targetVerse = passage.Verses.FirstOrDefault(v => v.Verse == passage.SelectedVerseNumber);
                if (targetVerse != null)
                {
                    SlidesListPrimary.SelectedItem = targetVerse;
                    SlidesListPrimary.ScrollIntoView(targetVerse);
                    // Also update the preview to show that verse
                    PreviewNextOutputRequested?.Invoke(
                        targetVerse.MainText,
                        GetSelectedColor(),
                        GetSelectedFontSize(),
                        targetVerse.ReferenceText,
                        GetSelectedReferenceColor(),
                        GetSelectedReferenceFontSize());
                }
            }
        }

        /// <summary>Focuses the verse slide list so keyboard Enter triggers go-live.</summary>
        public void FocusList() { if (SlidesListPrimary != null) GoPresenter.Helpers.ListFocus.FocusSelected(SlidesListPrimary); }

        public IReadOnlyList<string> GetAvailableTranslations() => ScriptureRepository.Translations;

        public void SetTranslation(string translation)
        {
            if (CbTranslation != null)
            {
                CbTranslation.SelectedItem = translation;
            }
        }

        public void MakeLive(string? text = null)
        {
            if (_currentVerses != null && _currentVerses.Count > 0)
            {
                if (SlidesListPrimary.SelectedIndex < 0 && SlidesListPrimary.Items.Count > 0)
                {
                    SlidesListPrimary.SelectedIndex = 0;
                }

                if (SlidesListPrimary.SelectedItem != null)
                {
                    bool isNewPassageLive = (SlidesListSecondary.ItemsSource != SlidesListPrimary.ItemsSource);

                    if (isNewPassageLive)
                    {
                        SlidesListSecondary.ItemsSource = SlidesListPrimary.ItemsSource;
                        UpdateItemNames();
                    }
                    
                    _isSyncing = true;
                    if (text != null)
                    {
                        var match = SlidesListSecondary.Items.Cast<ScriptureVerse>().FirstOrDefault(v => v.MainText == text);
                        if (match != null) SlidesListSecondary.SelectedItem = match;
                    }
                    else 
                    {
                        SlidesListSecondary.SelectedIndex = SlidesListPrimary.SelectedIndex;
                    }
                    
                    if (SlidesListSecondary.SelectedItem != null)
                        SlidesListSecondary.ScrollIntoView(SlidesListSecondary.SelectedItem);
                    _isSyncing = false;
                    
                    var passage = SelectedPassage;
                    if (passage != null)
                    {
                        ItemWentLive?.Invoke(passage);
                    }
                }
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

            string? currentSelection = CbTranslation.SelectedItem as string;
            
            _loading = true;
            // Loaded fires every time the view is re-attached (section switches), so only
            // populate the translation lists once — otherwise they fill with duplicates.
            if (CbTranslation.Items.Count == 0)
            {
                foreach (var t in ScriptureRepository.Translations)
                    CbTranslation.Items.Add(t);
            }
            if (LbQuickVersions.Items.Count == 0)
            {
                foreach (var t in ScriptureRepository.Translations)
                    LbQuickVersions.Items.Add(t);
            }
            
            if (currentSelection != null && CbTranslation.Items.Contains(currentSelection))
            {
                CbTranslation.SelectedItem = currentSelection;
                LbQuickVersions.SelectedItem = currentSelection;
            }
            else
            {
                CbTranslation.SelectedItem = CbTranslation.Items.Contains("KJV") ? "KJV" : CbTranslation.Items[0];
                LbQuickVersions.SelectedItem = CbTranslation.SelectedItem;
            }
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

            // Build the word-search index now so the first search is instant.
            ScriptureRepository.WarmSearchIndex(CbTranslation.SelectedItem?.ToString() ?? "KJV");
            TbStatus.Text = "Ready";
        }

        // ── Smart Input (Browse) ──────────────────────────────────────────────

        private string? _suggestedBook = null;

        private void TbBook_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!IsLoaded || LbBookSuggestions == null) return;
            
            string input = TbBook.Text;
            if (string.IsNullOrWhiteSpace(input))
            {
                LbBookSuggestions.ItemsSource = null;
                LbBookSuggestions.Visibility = Visibility.Collapsed;
                _suggestedBook = null;
                if (RunBookGhostMatch != null) RunBookGhostMatch.Text = "";
                if (RunBookGhostRemainder != null) RunBookGhostRemainder.Text = "";
                return;
            }

            string strippedInput = input.Replace(" ", "").ToLowerInvariant();
            var matches = ScriptureRepository.AllBooks
                .Where(b => b.Replace(" ", "").ToLowerInvariant().StartsWith(strippedInput))
                .ToList();
                
            if (matches.Count > 0)
            {
                LbBookSuggestions.ItemsSource = matches;
                LbBookSuggestions.Visibility = Visibility.Visible;
                _suggestedBook = matches.First();
                
                if (input.Equals(_suggestedBook, StringComparison.OrdinalIgnoreCase))
                {
                    if (RunBookGhostMatch != null) RunBookGhostMatch.Text = "";
                    if (RunBookGhostRemainder != null) RunBookGhostRemainder.Text = "";
                }
                else
                {
                    int inputChars = strippedInput.Length;
                    int actualChars = 0;
                    int prefixLen = 0;
                    for (int i = 0; i < _suggestedBook.Length; i++)
                    {
                        if (_suggestedBook[i] != ' ') actualChars++;
                        if (actualChars == inputChars)
                        {
                            prefixLen = i + 1;
                            break;
                        }
                    }
                    
                    if (RunBookGhostMatch != null) RunBookGhostMatch.Text = _suggestedBook.Substring(0, prefixLen);
                    if (RunBookGhostRemainder != null) RunBookGhostRemainder.Text = _suggestedBook.Substring(prefixLen);
                }
            }
            else
            {
                LbBookSuggestions.ItemsSource = null;
                LbBookSuggestions.Visibility = Visibility.Collapsed;
                _suggestedBook = null;
                if (RunBookGhostMatch != null) RunBookGhostMatch.Text = "";
                if (RunBookGhostRemainder != null) RunBookGhostRemainder.Text = "";
            }
        }

        private void LbBookSuggestions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbBookSuggestions.SelectedItem is string book)
            {
                TbBook.Text = book;
                TbChapter.Focus();
                TbChapter.SelectAll();
                
                LbBookSuggestions.SelectedItem = null;
                LbBookSuggestions.Visibility = Visibility.Collapsed;
            }
        }

        private void LbAllBooks_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LbAllBooks.SelectedItem is string book)
            {
                TbBook.Text = book;
                TbChapter.Focus();
                TbChapter.SelectAll();
                LbAllBooks.SelectedItem = null;
            }
        }

        private void TbBook_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Tab)
            {
                if (!string.IsNullOrEmpty(_suggestedBook))
                {
                    TbBook.Text = _suggestedBook;
                    TbChapter.Focus();
                    TbChapter.SelectAll();
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Right)
            {
                if (TbBook.CaretIndex == TbBook.Text.Length)
                {
                    TbChapter.Focus();
                    TbChapter.SelectAll();
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Enter)
            {
                if (!string.IsNullOrEmpty(_suggestedBook) && TbBook.Text != _suggestedBook)
                {
                    TbBook.Text = _suggestedBook;
                }
                
                string? book = GetCurrentBook();
                int.TryParse(TbChapter.Text, out int chapter);
                if (chapter < 1) chapter = 1;
                int.TryParse(TbVerse.Text, out int startVerse);
                if (startVerse < 1) startVerse = 1;

                if (book != null && SlidesListPrimary.SelectedItem is ScriptureVerse currentVerse && 
                    currentVerse.Book == book && 
                    currentVerse.Chapter == chapter && 
                    currentVerse.Verse == startVerse)
                {
                    MakePrimarySlideLive();
                }
                else
                {
                    LoadPassageFromInput();
                }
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

        private string? GetCurrentBook()
        {
            string bookInput = TbBook.Text.Trim();
            if (string.IsNullOrEmpty(bookInput)) return null;
            
            foreach (var b in ScriptureRepository.AllBooks.OrderByDescending(x => x.Length))
            {
                if (bookInput.StartsWith(b, StringComparison.OrdinalIgnoreCase) ||
                    b.Replace(" ", "").StartsWith(bookInput.Replace(" ", ""), StringComparison.OrdinalIgnoreCase))
                {
                    return b;
                }
            }
            return null;
        }

        private void TbChapter_TextChanged(object sender, TextChangedEventArgs e) 
        {
            if (!IsLoaded || TbChapter == null) return;
            
            string? book = GetCurrentBook();
            if (book == null) return;
            
            if (int.TryParse(TbChapter.Text, out int chapter))
            {
                var chapters = ScriptureRepository.GetChapters(book);
                if (chapters.Count > 0)
                {
                    int max = chapters.Last();
                    if (chapter > max)
                    {
                        TbChapter.Text = max.ToString();
                        TbChapter.CaretIndex = TbChapter.Text.Length;
                    }
                }
            }
        }

        private void TbVerse_TextChanged(object sender, TextChangedEventArgs e) 
        {
            if (!IsLoaded || TbVerse == null) return;
            
            string? book = GetCurrentBook();
            if (book == null) return;
            
            if (int.TryParse(TbChapter.Text, out int chapter) && int.TryParse(TbVerse.Text, out int verse))
            {
                string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";
                var versesInChapter = ScriptureRepository.GetChapter(book, chapter, translation);
                if (versesInChapter.Count > 0)
                {
                    int max = versesInChapter.Last().Verse;
                    if (verse > max)
                    {
                        TbVerse.Text = max.ToString();
                        TbVerse.CaretIndex = TbVerse.Text.Length;
                    }
                }
            }
        }

        private void TbChapter_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                string? book = GetCurrentBook();
                int.TryParse(TbChapter.Text, out int chapter);
                if (chapter < 1) chapter = 1;
                int.TryParse(TbVerse.Text, out int startVerse);
                if (startVerse < 1) startVerse = 1;

                if (book != null && SlidesListPrimary.SelectedItem is ScriptureVerse currentVerse && 
                    currentVerse.Book == book && 
                    currentVerse.Chapter == chapter && 
                    currentVerse.Verse == startVerse)
                {
                    MakePrimarySlideLive();
                }
                else
                {
                    LoadPassageFromInput();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Right)
            {
                if (TbChapter.CaretIndex == TbChapter.Text.Length)
                {
                    TbVerse.Focus();
                    TbVerse.SelectAll();
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Left)
            {
                if (TbChapter.CaretIndex == 0)
                {
                    TbBook.Focus();
                    TbBook.CaretIndex = TbBook.Text.Length;
                    e.Handled = true;
                }
            }
        }

        private void TbVerse_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                string? book = GetCurrentBook();
                int.TryParse(TbChapter.Text, out int chapter);
                if (chapter < 1) chapter = 1;
                int.TryParse(TbVerse.Text, out int startVerse);
                if (startVerse < 1) startVerse = 1;

                if (book != null && SlidesListPrimary.SelectedItem is ScriptureVerse currentVerse && 
                    currentVerse.Book == book && 
                    currentVerse.Chapter == chapter && 
                    currentVerse.Verse == startVerse)
                {
                    MakePrimarySlideLive();
                }
                else
                {
                    LoadPassageFromInput();
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Left)
            {
                if (TbVerse.CaretIndex == 0)
                {
                    TbChapter.Focus();
                    TbChapter.CaretIndex = TbChapter.Text.Length;
                    e.Handled = true;
                }
            }
        }

        private void LoadPassageFromInput()
        {
            string? book = GetCurrentBook();
            if (book == null)
            {
                TbStatus.Text = "Could not recognise Bible book.";
                return;
            }
            
            int.TryParse(TbChapter.Text, out int chapter);
            if (chapter < 1) chapter = 1;
            
            int.TryParse(TbVerse.Text, out int startVerse);
            if (startVerse < 1) startVerse = 1;
            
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
                PreviewNextOutputRequested?.Invoke(targetVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), targetVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());

                Dispatcher.InvokeAsync(() => {
                    if (SlidesListPrimary.ItemContainerGenerator.ContainerFromItem(targetVerse) is System.Windows.Controls.ListBoxItem item)
                        item.Focus();
                }, System.Windows.Threading.DispatcherPriority.Loaded);
            }
            
            // Format the input nicely so they see what was parsed
            TbBook.Text = book;
            TbChapter.Text = chapter.ToString();
            TbVerse.Text = startVerse.ToString();
        }

        private async void CbTranslation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";

            if (LbQuickVersions != null && LbQuickVersions.SelectedItem?.ToString() != translation)
            {
                _loading = true;
                LbQuickVersions.SelectedItem = translation;
                _loading = false;
            }

            ScriptureRepository.WarmSearchIndex(translation);

            // Search results belong to the old translation — search again in the new one.
            var query = TbSearch.Text.Trim();
            if (PanelSearch.Visibility == Visibility.Visible && query.Length >= 2)
            {
                _searchCts?.Cancel();
                _searchCts = new CancellationTokenSource();
                _ = RunSearchAsync(query, _searchCts.Token);
            }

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

            // Remember the current primary selected verse number so we can restore it after the reload
            int primaryVerseNumber = (SlidesListPrimary.SelectedItem is ScriptureVerse pv) ? pv.Verse : -1;

            // Remember which verse number was live on the secondary monitor before reloading
            int secondaryVerseNumber = (SlidesListSecondary.SelectedItem is ScriptureVerse sv) ? sv.Verse : -1;
            bool secondaryWasVisible = SlidesListSecondary.ItemsSource != null && secondaryVerseNumber >= 0;

            ShowPassage(passage.Verses, refStr);

            // Restore the primary selected verse to the same verse number (ShowPassage resets it to 0)
            if (primaryVerseNumber > 0 && passage.Verses.Count > 0)
            {
                var restoreVerse = passage.Verses.FirstOrDefault(v => v.Verse == primaryVerseNumber)
                                   ?? passage.Verses.Last();
                SlidesListPrimary.SelectedItem = restoreVerse;
                SlidesListPrimary.ScrollIntoView(restoreVerse);
                PreviewNextOutputRequested?.Invoke(restoreVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), restoreVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }

            // If the secondary monitor was already showing a verse, update it to the new translation
            if (secondaryWasVisible && passage.Verses.Count > 0)
            {
                var restoreLive = passage.Verses.FirstOrDefault(v => v.Verse == secondaryVerseNumber)
                                  ?? passage.Verses.Last();
                SlidesListSecondary.ItemsSource = passage.Verses;
                UpdateItemNames();
                _isSyncing = true;
                SlidesListSecondary.SelectedItem = restoreLive;
                _isSyncing = false;
                SlidesListSecondary.ScrollIntoView(restoreLive);
                if (OwnsLiveOutput)
                    SendToOutputRequested?.Invoke(restoreLive.MainText, GetSelectedColor(), GetSelectedFontSize(), restoreLive.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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

        /// <summary>Fires debounced auto-search 150 ms after the user stops typing.</summary>
        private async void TbSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            PanelNoResults.Visibility = Visibility.Collapsed;

            var q = TbSearch.Text.Trim();

            // Show/hide the clear button
            if (BtnSearchClear != null)
                BtnSearchClear.Visibility = string.IsNullOrEmpty(q) ? Visibility.Collapsed : Visibility.Visible;

            _searchCts?.Cancel();
            if (q.Length == 0)
            {
                ResultsList.ItemsSource = null;
                TbStatus.Text = "Ready";
                return;
            }

            // Cancel any pending debounce / in-flight search
            _searchCts = new CancellationTokenSource();
            var cts = _searchCts;

            try
            {
                // Wait 150 ms; if the user keeps typing this gets cancelled
                await Task.Delay(150, cts.Token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            if (!cts.IsCancellationRequested)
                await RunSearchAsync(q, cts.Token);
        }

        private void BtnSearchClear_Click(object sender, RoutedEventArgs e)
        {
            TbSearch.Clear();
            TbSearch.Focus();
            ResultsList.ItemsSource = null;
            PanelNoResults.Visibility = Visibility.Collapsed;
            TbStatus.Text = "Ready";
        }

        private void TbSearch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                // Immediate search on Enter — cancel debounce and search now
                _searchCts?.Cancel();
                _searchCts = new CancellationTokenSource();
                _ = RunSearchAsync(TbSearch.Text.Trim(), _searchCts.Token);
            }
            else if (e.Key == System.Windows.Input.Key.Down && ResultsList.Items.Count > 0)
            {
                ResultsList.SelectedIndex = 0;
                if (ResultsList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem item)
                    item.Focus();
                e.Handled = true;
            }
        }

        private async Task RunSearchAsync(string q, CancellationToken ct)
        {
            if (q.Length < 2)
            {
                ResultsList.ItemsSource = null;
                TbStatus.Text = "Ready";
                return;
            }

            TbStatus.Text = "Searching…";
            string translation = CbTranslation.SelectedItem?.ToString() ?? "KJV";

            // Download translation if needed
            if (!ScriptureRepository.IsVersionSeeded(translation))
            {
                TbStatus.Text = $"Downloading {translation} Bible…";
                var progress = new Progress<(int done, int total)>(p =>
                    Dispatcher.Invoke(() =>
                        TbStatus.Text = $"Downloading {translation}… {p.done}/{p.total} verses"));
                try
                {
                    await Task.Run(() => ScriptureRepository.SeedVersionAsync(translation, progress).GetAwaiter().GetResult(), ct);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    TbStatus.Text = $"Download failed: {ex.Message}";
                    return;
                }
            }

            if (ct.IsCancellationRequested) return;

            ScriptureSearchResult search;
            try
            {
                // Run the search off the UI thread so the UI stays responsive
                search = await Task.Run(() => ScriptureRepository.SearchDetailed(q, translation, MaxSearchResults), ct);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                TbStatus.Text = $"Search error: {ex.Message}";
                return;
            }

            if (ct.IsCancellationRequested) return;

            var results = search.Verses;
            ResultsList.ItemsSource = results;
            if (results.Count > 0) ResultsList.ScrollIntoView(results[0]);

            if (results.Count == 0)
            {
                PanelNoResults.Visibility = Visibility.Visible;
                TbNoResultsMsg.Text       = q.StartsWith('"') && q.EndsWith('"')
                    ? $"No verse contains the exact phrase {q}"
                    : $"No verses found for \"{q}\"";
                TbStatus.Text             = "No results";
                return;
            }

            PanelNoResults.Visibility = Visibility.Collapsed;
            string total = search.TotalMatches.ToString("N0");
            string shown = search.TotalMatches > results.Count ? $" (showing the best {results.Count})" : "";
            TbStatus.Text = search.IsPhraseMatch
                ? $"Found {total} exact phrase match{(search.TotalMatches == 1 ? "" : "es")}{shown} — click to preview"
                : search.IsApproximate
                    ? $"No verse has every word — {total} closest match{(search.TotalMatches == 1 ? "" : "es")}{shown}"
                    : q.Contains(' ')
                        ? $"No exact phrase — {total} verse{(search.TotalMatches == 1 ? "" : "s")} contain all words{shown}"
                        : $"Found {total} verse{(search.TotalMatches == 1 ? "" : "s")}{shown} — click to preview";
        }

        private const int MaxSearchResults = 500;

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
                PreviewNextOutputRequested?.Invoke(targetVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), targetVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());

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
            SelectionStateChanged?.Invoke(_currentVerses.Count > 0);

            SlidesListPrimary.ItemsSource = verses;
            UpdateItemNames();
            if (verses.Count > 0)
            {
                SlidesListPrimary.SelectedIndex = 0;
                PreviewNextOutputRequested?.Invoke(verses[0].MainText, GetSelectedColor(), GetSelectedFontSize(), verses[0].ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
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
                PreviewNextOutputRequested?.Invoke(primaryVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), primaryVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
                return;
            }
            else if (SlidesListPrimary?.Items.Count > 0)
            {
                SlidesListPrimary.SelectedIndex = 0;
                if (SlidesListPrimary.SelectedItem is ScriptureVerse firstVerse)
                {
                    PreviewNextOutputRequested?.Invoke(firstVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), firstVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
                    return;
                }
            }

            PreviewNextOutputRequested?.Invoke(null, GetSelectedColor(), GetSelectedFontSize(), null, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
        }

        // ── Send to screen ────────────────────────────────────────────────────

        private string GetSelectedReferenceColor()
        {
            if (CbReferenceColor?.SelectedItem is ComboBoxItem item)
            {
                if (item.Tag != null) return item.Tag.ToString() ?? "#FFFF00";
                if (item.Content != null) return item.Content.ToString() ?? "#FFFF00";
            }
            else if (CbReferenceColor != null && !string.IsNullOrWhiteSpace(CbReferenceColor.Text))
            {
                return CbReferenceColor.Text;
            }
            return "#FFFF00";
        }

        public void SetReferenceColor(string hex)
        {
            if (CbReferenceColor != null)
            {
                foreach (ComboBoxItem item in CbReferenceColor.Items)
                {
                    if (item.Tag?.ToString() == hex)
                    {
                        CbReferenceColor.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        public void SetReferenceFontSize(double size)
        {
            if (CbReferenceFontSize != null)
            {
                foreach (ComboBoxItem item in CbReferenceFontSize.Items)
                {
                    if (item.Tag?.ToString() == size.ToString() || item.Content?.ToString() == size.ToString())
                    {
                        CbReferenceFontSize.SelectedItem = item;
                        break;
                    }
                }
            }
            UpdateDisplays();
        }

        private void CbReferenceFontSize_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

        private double GetSelectedReferenceFontSize()
        {
            if (CbReferenceFontSize?.SelectedItem is ComboBoxItem item)
            {
                string? val = item.Tag?.ToString() ?? item.Content?.ToString();
                if (!string.IsNullOrWhiteSpace(val) && double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double size))
                    return size;
            }
            else if (CbReferenceFontSize != null && !string.IsNullOrWhiteSpace(CbReferenceFontSize.Text))
            {
                if (double.TryParse(CbReferenceFontSize.Text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out double typedSize))
                    return typedSize;
            }
            return 40.0;
        }

        private void CbReferenceColor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDisplays();
        }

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
                PreviewNextOutputRequested?.Invoke(primaryVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), primaryVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }

            if (OwnsLiveOutput && SlidesListSecondary?.SelectedItem is ScriptureVerse secondaryVerse)
            {
                SendToOutputRequested?.Invoke(secondaryVerse.MainText, GetSelectedColor(), GetSelectedFontSize(), secondaryVerse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }
        }

        private void SlidesListPrimary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SlidesListPrimary.SelectedItem is ScriptureVerse verse)
            {
                PreviewNextOutputRequested?.Invoke(verse.MainText, GetSelectedColor(), GetSelectedFontSize(), verse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }
        }

        private void SlidesListPrimary_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SlidesListPrimary, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is ScriptureVerse verse)
            {
                SlidesListPrimary.SelectedItem = verse;
                PreviewNextOutputRequested?.Invoke(verse.MainText, GetSelectedColor(), GetSelectedFontSize(), verse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }
        }

        private void SlidesListSecondary_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isSyncing)
            {
                if (SlidesListSecondary.SelectedItem is ScriptureVerse verse)
                {
                    SendToOutputRequested?.Invoke(verse.MainText, GetSelectedColor(), GetSelectedFontSize(), verse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
                }
            }
        }

        private void SlidesListSecondary_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var item = ItemsControl.ContainerFromElement(SlidesListSecondary, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item != null && item.DataContext is ScriptureVerse verse)
            {
                SlidesListSecondary.SelectedItem = verse;
                SendToOutputRequested?.Invoke(verse.MainText, GetSelectedColor(), GetSelectedFontSize(), verse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
            }
        }
        
        private void SlidesListPrimary_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                MakePrimarySlideLive();
                e.Handled = true;
            }
        }

        private void ResultsList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (ResultsList.SelectedItem is ScriptureVerse v)
                {
                    LoadVerseFromSearchResult(v);
                    MakePrimarySlideLive();
                }
                e.Handled = true;
            }
        }

        private void UserControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && e.OriginalSource is not TextBox)
            {
                MakePrimarySlideLive();
                e.Handled = true;
            }
        }

        private void SlidesListPrimary_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            MakePrimarySlideLive();
            e.Handled = true;
        }

        private void MakePrimarySlideLive()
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
                        UpdateItemNames();
                    }

                    if (SelectedPassage != null)
                    {
                        ItemWentLive?.Invoke(SelectedPassage);
                    }
                    
                    _isSyncing = true;
                    SlidesListSecondary.SelectedIndex = SlidesListPrimary.SelectedIndex;
                    if (SlidesListSecondary.SelectedItem != null)
                        SlidesListSecondary.ScrollIntoView(SlidesListSecondary.SelectedItem);
                    _isSyncing = false;
                    
                    if (SlidesListPrimary.SelectedItem is ScriptureVerse verse)
                    {
                        SendToOutputRequested?.Invoke(verse.MainText, GetSelectedColor(), GetSelectedFontSize(), verse.ReferenceText, GetSelectedReferenceColor(), GetSelectedReferenceFontSize());
                    }
                }
            }
        }

        private void TextBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox tb)
            {
                tb.SelectAll();
            }
        }

        private void TextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is TextBox tb)
            {
                if (!tb.IsKeyboardFocusWithin)
                {
                    e.Handled = true;
                    tb.Focus();
                }
            }
        }

        private void LbQuickVersions_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || LbQuickVersions.SelectedItem == null) return;
            
            if (CbTranslation.SelectedItem != LbQuickVersions.SelectedItem)
            {
                CbTranslation.SelectedItem = LbQuickVersions.SelectedItem;
            }
        }
    }
}
