using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ProcBeacon.App.Views;

public sealed class MatchValueConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values.Length == 2 && values.All(value => value != DependencyProperty.UnsetValue) && Equals(values[0], values[1]);
    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

// The catalog uses a bounded set of single-line choices inside its outer scroll viewport.
// Reserve their minimum row extent when a new workspace replaces the choice collection.
public sealed class CatalogExtentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int count && parameter is double rowHeight ? Math.Max(0, count) * rowHeight : 0d;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
