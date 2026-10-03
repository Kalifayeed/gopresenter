using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Lays out a slide (lyrics / verse text plus an optional reference line) in a <see cref="TextBlock"/>
    /// for a projection screen:
    /// <list type="bullet">
    ///   <item>Text is kept at the requested size when it fits; otherwise the text and the reference
    ///         shrink together just enough to fit — nothing is ever cut off.</item>
    ///   <item>Wrapped lines are balanced: the block is narrowed to the smallest width that keeps the same
    ///         number of lines, so a verse reads as even lines instead of full lines plus a lone last word.</item>
    /// </list>
    /// </summary>
    public static class SlideTextLayout
    {
        /// <param name="box">Space available for the text, in device-independent units.</param>
        /// <param name="maxScale">How far text may grow beyond the requested size to fill the box (1 = never).</param>
        public static void Apply(TextBlock block, string? main, double mainSize,
                                 string? reference, double referenceSize, Brush? referenceBrush,
                                 Size box, double maxScale = 1.0)
        {
            main      = Normalize(main);
            reference = Normalize(reference);

            string separator = main.Length > 0 && reference.Length > 0 ? "\n\n" : "";
            string full = main + separator + reference;
            int referenceStart = main.Length + separator.Length;

            var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
            double pixelsPerDip = VisualTreeHelper.GetDpi(block).PixelsPerDip;

            FormattedText Measure(double scale, double width)
            {
                var ft = new FormattedText(full, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                                           typeface, Math.Max(1, mainSize * scale), Brushes.White, pixelsPerDip)
                {
                    TextAlignment = TextAlignment.Center,
                    MaxTextWidth  = Math.Max(1, width)
                };
                if (reference.Length > 0)
                    ft.SetFontSize(Math.Max(1, referenceSize * scale), referenceStart, reference.Length);
                return ft;
            }

            double scale = 1;
            double width = box.Width;
            if (full.Length > 0 && box.Width > 1 && box.Height > 1)
            {
                bool Fits(double s)
                {
                    var ft = Measure(s, box.Width);
                    return ft.Height <= box.Height && ft.MinWidth <= box.Width;
                }

                // Largest scale (up to maxScale) at which the slide fits the box.
                if (Fits(maxScale))
                {
                    scale = maxScale;
                }
                else
                {
                    double lo = 0.05, hi = maxScale;
                    for (int i = 0; i < 16; i++)
                    {
                        double mid = (lo + hi) / 2;
                        if (Fits(mid)) lo = mid; else hi = mid;
                    }
                    scale = lo;
                }

                // Narrowest width that keeps the same height (= same number of lines) → balanced lines.
                double targetHeight = Measure(scale, box.Width).Height;
                double narrow = box.Width * 0.35, wide = box.Width;
                for (int i = 0; i < 16; i++)
                {
                    double mid = (narrow + wide) / 2;
                    var ft = Measure(scale, mid);
                    if (ft.Height <= targetHeight + 0.5 && ft.MinWidth <= mid) wide = mid; else narrow = mid;
                }
                width = Math.Min(box.Width, Math.Ceiling(wide) + 2); // small slack for rounding in TextBlock
            }

            block.Inlines.Clear();
            block.Text = string.Empty;
            block.FontSize = Math.Max(1, mainSize * scale);
            if (main.Length > 0)
                block.Inlines.Add(new Run(main));
            if (reference.Length > 0)
            {
                var run = new Run(separator + reference) { FontSize = Math.Max(1, referenceSize * scale) };
                if (referenceBrush != null) run.Foreground = referenceBrush;
                block.Inlines.Add(run);
            }
            block.Width = width > 1 ? width : double.NaN;
        }

        private static string Normalize(string? text) =>
            string.IsNullOrWhiteSpace(text) ? string.Empty : text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }
}
