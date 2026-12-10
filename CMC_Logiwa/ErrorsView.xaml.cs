using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CMC_Logiwa.Services;

namespace CMC_Logiwa
{
    /// <summary>
    /// Errors tab: boxes that did not pack (Failed or Removed) with the reason the machine reported, filtered by
    /// tracking number / job number / order code and by date. The newest first; a click shows every step of that job.
    /// </summary>
    public partial class ErrorsView : UserControl
    {
        private const int MaxRows = 500;
        private bool _loading;
        private ServerSort _sort;

        public ErrorsView()
        {
            InitializeComponent();
            _sort = new ServerSort(gridErrors, "EventAt", true, () => { pager.Reset(); _ = SearchAsync(); });
            pager.Changed += async (s, e) => await SearchAsync();

            // The last 7 days to start with: the errors that matter are usually recent.
            dpFrom.SelectedDate = DateTime.Today.AddDays(-6);
            dpTo.SelectedDate = DateTime.Today;

            // Load every time the tab is shown (new errors appear without pressing Search), not at start-up.
            IsVisibleChanged += async (s, e) =>
            {
                if (IsVisible)
                    await SearchAsync();
            };
        }

        private async void btnSearch_Click(object sender, RoutedEventArgs e) { pager.Reset(); await SearchAsync(); }

        private async void btnClear_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Clear();
            cboClient.SelectedIndex = 0;
            dpFrom.SelectedDate = null;
            dpTo.SelectedDate = null;
            pager.Reset();
            await SearchAsync();
        }

        private async void Filter_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                pager.Reset();
                await SearchAsync();
            }
        }

        public async Task SearchAsync()
        {
            if (_loading) return;

            DateTime? from = dpFrom.SelectedDate, to = dpTo.SelectedDate;
            if (from.HasValue && to.HasValue && from.Value > to.Value)
            {
                MessageBox.Show(Window.GetWindow(this), "The From date is after the To date.", "Errors", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            _loading = true;
            btnSearch.IsEnabled = false;
            try
            {
                string search = txtSearch.Text;
                bool showCleared = chkShowCleared.IsChecked == true;
                ClientNames.Fill(cboClient, await Task.Run(() => ScreenData.GetClientChoices()));
                string client = ClientNames.Selected(cboClient);
                PageArgs pageArgs = pager.Args(_sort);
                PagedList<ErrorRow> rows = await Task.Run(() => ScreenData.GetErrors(search, from, to, MaxRows, client, pageArgs, showCleared));
                if (rows.Count == 0 && pager.Page > 0)
                {
                    pager.Reset();      // the list got shorter than this page: back to the first page
                    _loading = false;
                    await SearchAsync();
                    return;
                }
                pager.SetTotal(rows.Total);
                gridErrors.ItemsSource = rows;
                chkAll.IsChecked = false;
                UpdateClearButton();
                lblEmpty.Text = rows.Count == 0 ? "No errors match.\nChange the tracking number or the dates." : "";
                lblEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                lblCount.Text = $"{rows.Total:N0} error(s) match.";
                lblCount.Foreground = (Brush)FindResource("MutedBrush");
                ShowHistory(null);
            }
            catch (Exception ex)
            {
                lblCount.Text = "Cannot read the errors: " + ex.Message;
                lblCount.Foreground = (Brush)FindResource("DangerBrush");
            }
            finally
            {
                _loading = false;
                btnSearch.IsEnabled = true;
            }
        }

        private List<ErrorRow> Rows => (gridErrors.ItemsSource as IEnumerable<ErrorRow>)?.ToList() ?? new List<ErrorRow>();

        private void UpdateClearButton()
        {
            int n = Rows.Count(r => r.IsChecked && !r.Cleared);
            btnClearSelected.IsEnabled = n > 0;
            btnClearSelected.Content = n > 0 ? $"Clear selected errors ({n:N0})" : "Clear selected errors";
        }

        private void RowCheck_Click(object sender, RoutedEventArgs e) { UpdateClearButton(); }

        private void chkAll_Click(object sender, RoutedEventArgs e)
        {
            bool on = chkAll.IsChecked == true;
            foreach (var r in Rows) r.IsChecked = on && !r.Cleared;
            UpdateClearButton();
        }

        private async void chkShowCleared_Click(object sender, RoutedEventArgs e) { pager.Reset(); await SearchAsync(); }

        private async void btnClearSelected_Click(object sender, RoutedEventArgs e)
        {
            var ids = Rows.Where(r => r.IsChecked && !r.Cleared).Select(r => r.PackJobId).ToList();
            if (ids.Count == 0) return;

            var answer = MessageBox.Show(Window.GetWindow(this),
                $"Clear {ids.Count:N0} error(s)?\n\nThey will no longer show in this list or in the Errors tile. Nothing is deleted: tick \"Show cleared errors\" to see them again.",
                "Clear errors", MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;

            btnClearSelected.IsEnabled = false;
            try
            {
                string user = CMC_Logiwa.Models.SessionVariables.UserName;
                int cleared = await Task.Run(() => ScreenData.ClearErrors(ids, user));
                await SearchAsync();
                lblCount.Text = $"Cleared {cleared:N0} error(s). " + lblCount.Text;
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), "Cannot clear the errors: " + ex.Message, "Clear errors", MessageBoxButton.OK, MessageBoxImage.Error);
                UpdateClearButton();
            }
        }

        private async void btnExport_Click(object sender, RoutedEventArgs e)
        {
            DateTime? from = dpFrom.SelectedDate, to = dpTo.SelectedDate;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export errors",
                Filter = "CSV file (*.csv)|*.csv",
                FileName = $"CMC-errors-{DateTime.Now:yyyyMMdd-HHmm}.csv"
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            string search = txtSearch.Text, client = ClientNames.Selected(cboClient);
            bool showCleared = chkShowCleared.IsChecked == true;
            btnExport.IsEnabled = false;
            try
            {
                var rows = await Task.Run(() => ScreenData.GetErrors(search, from, to, 100000, client, null, showCleared));
                await Task.Run(() =>
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("When,Tracking number,Order,Client,Client code,Result,Code,Received (local),Received (UTC),Logiwa (UTC),Reason from the machine,Length mm,Width mm,Height mm,Weight g,Machine,Operator,Archived,Job");
                    foreach (var r in rows)
                        sb.AppendLine(string.Join(",", new[]
                        {
                            Csv(r.EventAtText), Csv(r.TrackingNumber), Csv(r.OrderCode), Csv(r.ClientDisplay), Csv(r.ClientCode), Csv(r.Status), Csv(r.EventCode),
                            Csv(r.ReceivedText), Csv(r.ReceivedUtcText), Csv(r.LogiwaText), Csv(r.Reason),
                            Csv(r.LengthMm?.ToString()), Csv(r.WidthMm?.ToString()), Csv(r.HeightMm?.ToString()), Csv(r.WeightG?.ToString()),
                            Csv(r.MachineId), Csv(r.Operator), Csv(r.Archived ? "yes" : ""), Csv(r.PackJobId.ToString())
                        }));
                    System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));   // BOM so Excel reads it as UTF-8
                });
                lblCount.Text = $"Exported {rows.Count:N0} error(s) to {System.IO.Path.GetFileName(dlg.FileName)}";
                lblCount.Foreground = (Brush)FindResource("MutedBrush");
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), "Cannot export: " + ex.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                btnExport.IsEnabled = true;
            }
        }

        /// <summary>Quotes a CSV field; a leading = + - @ is prefixed so Excel does not run it as a formula.</summary>
        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if ("=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        private async void gridErrors_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = gridErrors.SelectedItem as ErrorRow;
            if (row == null)
            {
                ShowHistory(null);
                return;
            }

            try
            {
                List<JobEvent> events = await Task.Run(() => ScreenData.GetJobEvents(row.PackJobId));
                if (!ReferenceEquals(gridErrors.SelectedItem, row)) return;   // the selection moved on while loading
                ShowHistory(row, events);
            }
            catch (Exception ex)
            {
                lblHistoryTitle.Text = "Cannot read the history: " + ex.Message;
                historyPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowHistory(ErrorRow row, List<JobEvent> events = null)
        {
            if (row == null)
            {
                lblHistoryTitle.Text = "Select a row to see every step the machine reported for it.";
                historyPanel.Clear();
                historyPanel.Visibility = Visibility.Collapsed;
                return;
            }

            bool any = events != null && events.Count > 0;
            lblHistoryTitle.Text = any
                ? $"History of {row.TrackingNumber} (job {row.PackJobId}){(row.Archived ? ", archived" : "")}"
                : $"No steps were recorded for {row.TrackingNumber} (job {row.PackJobId}).";
            historyPanel.Visibility = Visibility.Visible;
            string reason = string.IsNullOrWhiteSpace(row.Reason) ? "no reason given" : row.Reason;
            var ignored = historyPanel.ShowAsync(row.OrderCode, events,
                (string.IsNullOrWhiteSpace(row.ErrorSource) ? "CMC" : row.ErrorSource) + " error (" + row.Status + "): " + reason +
                (row.Cleared ? " [cleared]" : "") + ".", row.TrackingNumber);
        }
    }
}
