using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CMC_Logiwa.Models;
using CMC_Logiwa.Services;

namespace CMC_Logiwa
{
    /// <summary>
    /// Not CMC orders tab: scans of orders that are not for the CMC (refused on the machine). Tick one or more (or Select all) and use
    /// Release Shipment after checking Logiwa: the order moves from manual packing to CMC packing. Who and when are recorded
    /// (dbo.WrongScan, and a WrongScanReleased event). The list keeps the last 24 hours only (the open list also only since the app started).
    /// </summary>
    public partial class WrongScansView : UserControl
    {
        private bool _loading;
        private List<WrongScanRow> _rows = new List<WrongScanRow>();
        private static readonly DateTime AppStart = DateTime.Now;

        public WrongScansView()
        {
            InitializeComponent();
            IsVisibleChanged += async (s, e) => { if (IsVisible) await SearchAsync(); };
        }

        private async void btnSearch_Click(object sender, RoutedEventArgs e) => await SearchAsync();

        private async void txtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) await SearchAsync();
        }

        private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateButtons();

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows.Where(r => r.IsOpen)) r.IsChecked = true;
            UpdateButtons();
        }

        private void SelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows) r.IsChecked = false;
            UpdateButtons();
        }

        private void UpdateButtons() => btnRelease.IsEnabled = _rows.Any(r => r.IsChecked && r.IsOpen);

        public async Task SearchAsync()
        {
            if (_loading) return;
            _loading = true;
            try
            {
                string status = (cboStatus.SelectedItem as ComboBoxItem)?.Tag as string;
                if (string.IsNullOrEmpty(status)) status = null;
                // Only the last 24 hours are shown (the records stay in the database); the open list also only since the app started.
                DateTime from = DateTime.Now.AddHours(-24);
                if (status == "Open" && AppStart > from) from = AppStart;
                List<WrongScanRow> rows = await Task.Run(() => ScreenData.GetWrongScans(status, from, null, 500));

                // Partial search on the order number or the scanned value (any part, any case).
                string text = (txtSearch.Text ?? "").Trim();
                if (text.Length > 0)
                    rows = rows.Where(r =>
                        (r.OrderCode ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (r.ScannedValue ?? "").IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

                _rows = rows;
                grid.ItemsSource = _rows;
                UpdateButtons();
                lblInfo.Text = rows.Count + " scan(s), last 24 hours. Tick the shipments and click Release Shipment to let the CMC pack them (any operator; the label is requested from Logiwa; who and when are recorded).";
            }
            catch (Exception ex)
            {
                lblInfo.Text = "Cannot load the list: " + ex.Message;
            }
            finally { _loading = false; }
        }

        private async void btnRelease_Click(object sender, RoutedEventArgs e)
        {
            // One release per scanned value (it releases every open row of that value).
            var selected = _rows.Where(r => r.IsChecked && r.IsOpen).GroupBy(r => r.ScannedValue).Select(g => g.First()).ToList();
            if (selected.Count == 0) return;

            string what = selected.Count == 1 ? selected[0].ScannedValue : selected.Count + " shipments";
            if (MessageBox.Show(Window.GetWindow(this),
                $"Release {what}?\n\nThe order moves from manual packing to CMC packing: the label is requested from Logiwa now (every box of the order). Who and when are recorded.",
                "Release Shipment", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;

            string user = SessionVariables.UserName;
            var failed = new List<string>();
            foreach (var row in selected)
            {
                try
                {
                    int id = row.WrongScanId;
                    await Task.Run(() =>
                    {
                        ScreenData.ReleaseWrongScan(id, user);
                        OperatorLog.Record("ReleaseShipment", trackingNumber: row.ScannedValue, detail: "Moved from manual packing to CMC packing.", user: user);
                    });
                }
                catch (Exception ex) { failed.Add(row.ScannedValue + ": " + ex.Message); }
            }
            if (failed.Count > 0)
                MessageBox.Show(Window.GetWindow(this), "Cannot release:\n" + string.Join("\n", failed), "Release Shipment", MessageBoxButton.OK, MessageBoxImage.Warning);
            await SearchAsync();
        }
    }
}
