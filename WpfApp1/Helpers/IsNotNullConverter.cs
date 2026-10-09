using System.Globalization;
using System.Windows.Data;

namespace GoPresenter.Helpers
{
    /// <summary>True when the bound value is not null — e.g. enable Edit/Delete only while a list item is selected.</summary>
    public class IsNotNullConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) => value != null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
