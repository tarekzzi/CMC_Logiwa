using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace CMC_Logiwa.Services
{
    /// <summary>
    /// The report tables have more columns than a window can show. Columns marked <c>svc:ColumnVisibility.IsExtra="True"</c> in XAML are
    /// hidden until the "More columns" tick box in the header is ticked; the one setting applies to every report.
    /// </summary>
    public static class ColumnVisibility
    {
        private static readonly List<WeakReference<DataGridColumn>> Extras = new List<WeakReference<DataGridColumn>>();
        private static bool _showExtra;

        public static readonly DependencyProperty IsExtraProperty = DependencyProperty.RegisterAttached(
            "IsExtra", typeof(bool), typeof(ColumnVisibility), new PropertyMetadata(false, OnIsExtraChanged));

        public static bool GetIsExtra(DependencyObject o) => (bool)o.GetValue(IsExtraProperty);
        public static void SetIsExtra(DependencyObject o, bool value) => o.SetValue(IsExtraProperty, value);

        /// <summary>True when the extra columns are shown.</summary>
        public static bool ShowExtra
        {
            get => _showExtra;
            set
            {
                _showExtra = value;
                Extras.RemoveAll(w => !w.TryGetTarget(out _));
                foreach (var w in Extras.ToList())
                    if (w.TryGetTarget(out var c)) Apply(c);
            }
        }

        private static void OnIsExtraChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is DataGridColumn col)) return;
            if ((bool)e.NewValue) Extras.Add(new WeakReference<DataGridColumn>(col));
            Apply(col);
        }

        private static void Apply(DataGridColumn col) =>
            col.Visibility = GetIsExtra(col) && !_showExtra ? Visibility.Collapsed : Visibility.Visible;
    }
}
