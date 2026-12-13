using System.Globalization;
using System.Text;
using GoPresenter.Models;

namespace GoPresenter.Repositories
{
    /// <summary>Outcome of a scripture word search.</summary>
    /// <param name="Verses">Matching verses, best first (capped at the requested limit).</param>
    /// <param name="TotalMatches">Number of verses that matched before the limit was applied.</param>
    /// <param name="IsApproximate">True when no verse contained every word and the closest verses are shown instead.</param>
    public sealed record ScriptureSearchResult(List<ScriptureVerse> Verses, int TotalMatches, bool IsApproximate, bool IsPhraseMatch = false)
    {
        public static readonly ScriptureSearchResult Empty = new(new List<ScriptureVerse>(), 0, false);
    }

    /// <summary>
    /// In-memory word index over a single translation, used by the Scripture word search.
    /// Matching is on whole words only (never substrings), case-, accent- and punctuation-insensitive.
    /// A verse matches only when it contains every searched word. Results are ranked:
    /// <list type="number">
    ///   <item>The exact phrase, word for word</item>
    ///   <item>The phrase with other word forms (love → loveth, loved, loving)</item>
    ///   <item>Every exact word, in any order</item>
    ///   <item>Every word, allowing other word forms</item>
    /// </list>
    /// and within a tier in canonical Bible order.
    /// </summary>
    public sealed class ScriptureSearchIndex
    {
        private readonly ScriptureVerse[] _verses;               // canonical order
        private readonly int[][] _tokens;                        // per verse: word ids in reading order
        private readonly string[] _vocab;                        // word id → word
        private readonly Dictionary<string, int> _wordIds;       // word → word id
        private readonly Dictionary<string, List<int>> _looseIds; // word without apostrophes → word ids (lords → lords, lord's)
        private readonly int[][] _postings;                      // word id → ascending verse indices

        /// <summary>Common words that do not count towards "closest match" scoring.</summary>
        private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
        {
            "a","an","and","are","as","at","be","but","by","for","from","he","her","him","his","i",
            "in","is","it","me","my","not","of","on","or","our","she","so","that","the","thee","their",
            "them","they","this","thou","thy","to","unto","was","we","were","which","with","ye","you","your"
        };

        public int Count => _verses.Length;

        public ScriptureSearchIndex(IEnumerable<ScriptureVerse> verses, Func<string, int> bookOrder)
        {
            _verses = verses
                .OrderBy(v => bookOrder(v.Book)).ThenBy(v => v.Chapter).ThenBy(v => v.Verse)
                .ToArray();

            _wordIds = new Dictionary<string, int>(StringComparer.Ordinal);
            var vocab    = new List<string>();
            var postings = new List<List<int>>();
            _tokens = new int[_verses.Length][];
            var buffer = new List<int>(64);

            for (int i = 0; i < _verses.Length; i++)
            {
                buffer.Clear();
                foreach (var word in Tokenize(ScriptureVerse.CleanForDisplay(_verses[i].Text)))
                {
                    if (!_wordIds.TryGetValue(word, out int id))
                    {
                        id = vocab.Count;
                        _wordIds[word] = id;
                        vocab.Add(word);
                        postings.Add(new List<int>());
                    }
                    buffer.Add(id);
                    var list = postings[id];
                    if (list.Count == 0 || list[^1] != i) list.Add(i);
                }
                _tokens[i] = buffer.ToArray();
            }

            _vocab    = vocab.ToArray();
            _postings = postings.Select(p => p.ToArray()).ToArray();

            _looseIds = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int id = 0; id < _vocab.Length; id++)
            {
                var key = Loose(_vocab[id]);
                if (!_looseIds.TryGetValue(key, out var ids)) _looseIds[key] = ids = new List<int>();
                ids.Add(id);
            }
        }

        // ── Search ────────────────────────────────────────────────────────────

        public ScriptureSearchResult Search(string query, int limit)
        {
            var trimmedQuery = query.Trim();
            bool exactPhraseOnly = trimmedQuery.Length >= 2 && trimmedQuery[0] == '"' && trimmedQuery[^1] == '"';
            var terms = Tokenize(query);
            int n = terms.Count;
            if (n == 0 || _verses.Length == 0) return ScriptureSearchResult.Empty;

            var exact = new int[n];              // -1 when the word never occurs in this translation
            var forms = new HashSet<int>[n];
            for (int t = 0; t < n; t++)
            {
                exact[t] = _wordIds.TryGetValue(terms[t], out int id) ? id : -1;
                // Only the last word may still be half-typed, so only it is expanded as a prefix.
                forms[t] = WordForms(terms[t], allowPrefix: t == n - 1);
            }

            var hits = CountTermHits(forms, Enumerable.Range(0, n));

            var ranked = new List<(int tier, int index)>();
            for (int v = 0; v < hits.Length; v++)
                if (hits[v] == n) ranked.Add((Tier(_tokens[v], exact, forms), v));

            if (n > 1)
            {
                var phraseMatches = ranked.Where(hit => hit.tier == 0).ToList();
                if (phraseMatches.Count > 0)
                    return BuildResult(phraseMatches, limit, isApproximate: false, isPhraseMatch: true);
                if (exactPhraseOnly) return ScriptureSearchResult.Empty;
            }

            if (ranked.Count > 0)
                return BuildResult(ranked, limit, isApproximate: false);

            if (exactPhraseOnly) return ScriptureSearchResult.Empty;
            return ClosestMatches(terms, forms, limit);
        }

        /// <summary>
        /// When no verse holds every word (a misremembered verse), rank verses by how many of the
        /// meaningful words they contain. Requires at least two such words so results stay relevant.
        /// </summary>
        private ScriptureSearchResult ClosestMatches(List<string> terms, HashSet<int>[] forms, int limit)
        {
            var content = Enumerable.Range(0, terms.Count).Where(t => !StopWords.Contains(terms[t])).ToList();
            if (content.Count < 2) return ScriptureSearchResult.Empty;

            var hits = CountTermHits(forms, content);
            int required = Math.Max(2, (content.Count + 1) / 2);

            var ranked = new List<(int tier, int index)>();
            for (int v = 0; v < hits.Length; v++)
                if (hits[v] >= required) ranked.Add((content.Count - hits[v], v)); // more words matched ranks higher

            return BuildResult(ranked, limit, isApproximate: true);
        }

        /// <summary>For every verse, counts how many of the given terms it contains (any form).</summary>
        private int[] CountTermHits(HashSet<int>[] forms, IEnumerable<int> termIndexes)
        {
            var hits = new int[_verses.Length];
            var seen = new int[_verses.Length];
            int stamp = 0;
            foreach (int t in termIndexes)
            {
                stamp++;
                foreach (int wordId in forms[t])
                    foreach (int v in _postings[wordId])
                        if (seen[v] != stamp) { seen[v] = stamp; hits[v]++; }
            }
            return hits;
        }

        private static int Tier(int[] words, int[] exact, HashSet<int>[] forms)
        {
            bool allExact = exact.All(id => id >= 0 && Array.IndexOf(words, id) >= 0);
            if (allExact && ContainsSequence(words, exact.Length, (w, k) => w == exact[k])) return 0;
            if (ContainsSequence(words, forms.Length, (w, k) => forms[k].Contains(w)))     return 1;
            return allExact ? 2 : 3;
        }

        private static bool ContainsSequence(int[] words, int length, Func<int, int, bool> matches)
        {
            for (int start = 0; start + length <= words.Length; start++)
            {
                int k = 0;
                while (k < length && matches(words[start + k], k)) k++;
                if (k == length) return true;
            }
            return false;
        }

        private ScriptureSearchResult BuildResult(List<(int tier, int index)> ranked, int limit, bool isApproximate, bool isPhraseMatch = false)
        {
            ranked.Sort((a, b) => a.tier != b.tier ? a.tier.CompareTo(b.tier) : a.index.CompareTo(b.index));
            var verses = ranked.Take(limit).Select(r => Clone(_verses[r.index])).ToList();
            return new ScriptureSearchResult(verses, ranked.Count, isApproximate, isPhraseMatch);
        }

        private static ScriptureVerse Clone(ScriptureVerse v) => new()
        {
            Id = v.Id, Book = v.Book, Chapter = v.Chapter, Verse = v.Verse, Text = v.Text, Translation = v.Translation
        };

        // ── Word forms ────────────────────────────────────────────────────────

        /// <summary>
        /// Word ids of every form of <paramref name="term"/> found in this translation: the word itself plus
        /// regular inflections (s, es, ed, eth, est, ing …). A term that is not a word in this translation
        /// is first reduced to its base form ("believes" → "believe" → believeth), and if it is the last
        /// word being typed it is also matched as a prefix ("righteou" → righteous, righteousness).
        /// </summary>
        private HashSet<int> WordForms(string term, bool allowPrefix)
        {
            var result = new HashSet<int>();
            var loose  = Loose(term);
            bool isWord = _looseIds.ContainsKey(loose);

            var bases = new HashSet<string>(StringComparer.Ordinal) { loose };
            if (!isWord) bases.UnionWith(BaseForms(loose));

            // Each form also brings its possessive spellings: lord → lord's, lords → lords'.
            foreach (var b in bases)
                foreach (var form in Inflections(b))
                    if (_looseIds.TryGetValue(form, out var ids)) result.UnionWith(ids);

            if (!isWord && allowPrefix && loose.Length >= 2)
                for (int id = 0; id < _vocab.Length; id++)
                    if (Loose(_vocab[id]).StartsWith(loose, StringComparison.Ordinal)) result.Add(id);

            return result;
        }

        private static string Loose(string word) => word.Contains('\'') ? word.Replace("'", "") : word;

        private static IEnumerable<string> Inflections(string w)
        {
            yield return w;
            yield return w + "s";
            yield return w + "es";
            yield return w + "ed";
            yield return w + "eth";
            yield return w + "ing";
            // "est" is only safe on longer stems or vowel endings (goest, doest) — "for" must not reach "forest".
            if (w.Length >= 4 || IsVowel(w[^1])) yield return w + "est";

            if (w.EndsWith('e'))
            {
                var stem = w[..^1];
                yield return w + "d";          // love → loved
                yield return w + "th";         // love → loveth
                yield return w + "st";         // love → lovest
                yield return w + "dst";        // love → lovedst
                yield return stem + "ing";     // love → loving
            }
            else if (w.Length >= 3 && w.EndsWith('y') && !IsVowel(w[^2]))
            {
                var stem = w[..^1];
                yield return stem + "ies";     // carry → carries
                yield return stem + "ied";     // carry → carried
                yield return stem + "ieth";    // carry → carrieth
                yield return stem + "iest";    // carry → carriest
            }
            else if (w.Length >= 3 && !IsVowel(w[^1]) && IsVowel(w[^2]) && !IsVowel(w[^3]) && w[^1] is not ('w' or 'x' or 'y'))
            {
                var doubled = w + w[^1];
                yield return doubled + "ed";   // sin → sinned
                yield return doubled + "eth";  // sin → sinneth
                yield return doubled + "ing";  // sin → sinning
                yield return doubled + "est";  // sin → sinnest
            }
        }

        /// <summary>Possible base forms of an inflected word that does not exist in this translation.</summary>
        private static IEnumerable<string> BaseForms(string w)
        {
            string[] suffixes = { "ies", "ied", "ieth", "iest", "ing", "eth", "est", "edst", "ed", "es", "s", "d", "th", "st" };
            foreach (var suffix in suffixes)
            {
                if (!w.EndsWith(suffix, StringComparison.Ordinal) || w.Length - suffix.Length < 2) continue;
                var stem = w[..^suffix.Length];

                if (suffix.StartsWith('i')) { yield return stem + "y"; continue; }
                yield return stem;
                yield return stem + "e";
                if (stem.Length >= 3 && stem[^1] == stem[^2]) yield return stem[..^1];  // sinned → sin
            }
        }

        private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';

        // ── Tokenizing ────────────────────────────────────────────────────────

        /// <summary>
        /// Splits text into lower-case words with accents removed. An apostrophe inside a word is
        /// kept (as a straight quote) so "Lord's" stays distinct from "Lords"; any other
        /// non-letter/digit (quotes, KJV {italic} braces, hyphens) separates words.
        /// </summary>
        public static List<string> Tokenize(string? text)
        {
            var words = new List<string>();
            if (string.IsNullOrEmpty(text)) return words;

            if (!text.All(char.IsAscii)) text = RemoveDiacritics(text);

            var sb = new StringBuilder(16);
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToLowerInvariant(ch));
                else if (ch is '\'' or '’' or 'ʼ' && sb.Length > 0
                         && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]))
                    sb.Append('\'');
                else if (sb.Length > 0)
                {
                    words.Add(sb.ToString());
                    sb.Clear();
                }
            }
            if (sb.Length > 0) words.Add(sb.ToString());
            return words;
        }

        private static string RemoveDiacritics(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char ch in text.Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }
    }
}
