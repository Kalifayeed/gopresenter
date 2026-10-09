using System.Globalization;
using System.Windows.Data;

namespace GoPresenter.Helpers
{
    /// <summary>
    /// Splits the available width into equal grid columns of at least <see cref="MinTileWidth"/>,
    /// so library tiles fill the panel at any size instead of leaving a ragged gap.
    /// </summary>
    public class TileWidthConverter : IValueConverter
    {
        public double MinTileWidth { get; set; } = 150;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not double width || width <= 0 || double.IsNaN(width)) return double.NaN;
            int columns = Math.Max(1, (int)(width / MinTileWidth));
            return Math.Floor(width / columns);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
