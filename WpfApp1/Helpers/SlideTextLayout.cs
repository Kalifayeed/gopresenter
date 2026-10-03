using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Lays out a slide (lyrics / verse text plus an optional reference line) in a <see cref="TextBlock"/>
    /// for a projection screen. The text always stays inside an invisible safe box:
    /// <list type="bullet">
    ///   <item>The box is the screen minus a title-safe margin (projectors often crop the edges).</item>
    ///   <item>Text keeps the requested size when it fits; otherwise text and reference shrink together
    ///         just enough to fit — however large the chosen font, nothing spills past the box.</item>
    ///   <item>Wrapped lines are balanced: the block is narrowed to the smallest width that keeps the same
    ///         number of lines, so a verse reads as even lines instead of full lines plus a lone last word.</item>
    /// </list>
    /// </summary>
    public static class SlideTextLayout
    {
        /// <summary>Share of the screen width / height kept free on each side.</summary>
        public const double SafeMarginX = 0.05, SafeMarginY = 0.06;

        /// <summary>
        /// Fraction of the box the text may fill. The few percent left over absorb rounding differences
        /// between measuring and rendering and glyphs that overhang their measured width, so no line or
        /// letter can land outside the box.
        /// </summary>
        private const double HeightTolerance = 0.97, WidthTolerance = 0.98;

        public static Thickness SafeArea(Size screen) => new(
            screen.Width * SafeMarginX, screen.Height * SafeMarginY,
            screen.Width * SafeMarginX, screen.Height * SafeMarginY);

        public static Size SafeBox(Size screen) => new(
            screen.Width  * (1 - 2 * SafeMarginX),
            screen.Height * (1 - 2 * SafeMarginY));

        /// <summary>Fits the slide into <paramref name="box"/> and renders it into <paramref name="block"/>.</summary>
        /// <param name="box">Space available for the text, in device-independent units.</param>
        /// <param name="maxScale">How far text may grow beyond the requested size to fill the box (1 = never).</param>
        public static void Apply(TextBlock block, string? main, double mainSize,
                                 string? reference, double referenceSize, Brush? referenceBrush,
                                 Size box, double maxScale = 1.0)
        {
            var (scale, width) = Fit(block, main, mainSize, reference, referenceSize, box, maxScale);
            SetContent(block, main, mainSize * scale, reference, referenceSize * scale, referenceBrush);
            block.Width = width > 1 ? width : double.NaN;
        }

        /// <summary>
        /// Works out the text scale (≤ <paramref name="maxScale"/>) at which the slide fits the box and the
        /// balanced line width at that scale, using <paramref name="block"/>'s font family / weight.
        /// </summary>
        public static (double Scale, double Width) Fit(TextBlock block, string? main, double mainSize,
                                                       string? reference, double referenceSize,
                                                       Size box, double maxScale = 1.0)
        {
            main      = Normalize(main);
            reference = Normalize(reference);
            string separator = Separator(main, reference);
            string full = main + separator + reference;
            int referenceStart = main.Length + separator.Length;

            if (full.Length == 0 || box.Width <= 1 || box.Height <= 1)
                return (1, box.Width);

            var typeface = new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch);
            double pixelsPerDip = VisualTreeHelper.GetDpi(block).PixelsPerDip;
            double maxHeight = box.Height * HeightTolerance;
            double maxWidth  = box.Width  * WidthTolerance;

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

            bool Fits(double s)
            {
                var ft = Measure(s, maxWidth);
                return ft.Height <= maxHeight && ft.MinWidth <= maxWidth; // MinWidth = longest unbreakable word
            }

            // Largest scale (up to maxScale) at which the slide fits the box.
            double scale;
            if (Fits(maxScale))
            {
                scale = maxScale;
            }
            else
            {
                double lo = 0.02, hi = maxScale;
                for (int i = 0; i < 18; i++)
                {
                    double mid = (lo + hi) / 2;
                    if (Fits(mid)) lo = mid; else hi = mid;
                }
                scale = lo;
            }

            // Narrowest width that keeps the same height (= same number of lines) → balanced lines.
            double targetHeight = Measure(scale, maxWidth).Height;
            double narrow = maxWidth * 0.35, wide = maxWidth;
            for (int i = 0; i < 16; i++)
            {
                double mid = (narrow + wide) / 2;
                var ft = Measure(scale, mid);
                if (ft.Height <= targetHeight + 0.5 && ft.MinWidth <= mid) wide = mid; else narrow = mid;
            }
            return (scale, Math.Min(box.Width, Math.Ceiling(wide) + 2)); // slack so TextBlock wraps exactly as measured
        }

        /// <summary>Puts the slide text into <paramref name="block"/> at the given (already fitted) sizes.</summary>
        public static void SetContent(TextBlock block, string? main, double mainSize,
                                      string? reference, double referenceSize, Brush? referenceBrush)
        {
            main      = Normalize(main);
            reference = Normalize(reference);

            block.Inlines.Clear();
            block.Text = string.Empty;
            block.FontSize = Math.Max(1, mainSize);
            if (main.Length > 0)
                block.Inlines.Add(new Run(main));
            if (reference.Length > 0)
            {
                var run = new Run(Separator(main, reference) + reference) { FontSize = Math.Max(1, referenceSize) };
                if (referenceBrush != null) run.Foreground = referenceBrush;
                block.Inlines.Add(run);
            }
        }

        private static string Separator(string main, string reference) =>
            main.Length > 0 && reference.Length > 0 ? "\n\n" : "";

        private static string Normalize(string? text) =>
            string.IsNullOrWhiteSpace(text) ? string.Empty : text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
    }
}
