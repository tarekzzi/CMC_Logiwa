using System;
using System.Collections.Generic;
using System.Globalization;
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
    /// Cartons tab: how much cardboard the CMC used, in total, per client and per box, for a period, client and result of the user's choice.
    /// The area and weight are the CMC's own figures (END message). The per-box list is paged and sorted by the database like the other big lists.
    /// </summary>
    public partial class CartonsView : UserControl
    {
        private const int MaxExport = 1000000;
        private bool _loading;
        private readonly ServerSort _sortBoxes;
        private readonly ServerSort _sortClients;

        public CartonsView()
        {
            InitializeComponent();
            dpFrom.SelectedDate = DateTime.Today.AddDays(-6);
            dpTo.SelectedDate = DateTime.Today;

            _sortBoxes = new ServerSort(gridBoxes, "FinishedAt", true, () => { pager.Reset(); _ = SearchAsync(); });
            _sortClients = new ServerSort(gridClients, "TotalArea", true, () => { _ = SearchAsync(); });
            pager.Changed += async (s, e) => await SearchAsync();

            IsVisibleChanged += async (s, e) => { if (IsVisible) await SearchAsync(); };
        }

        private async void btnSearch_Click(object sender, RoutedEventArgs e) { pager.Reset(); await SearchAsync(); }

        private async void btnClear_Click(object sender, RoutedEventArgs e)
        {
            txtSearch.Clear();
            cboClient.SelectedIndex = 0;
            cboStatus.SelectedIndex = 0;
            dpFrom.SelectedDate = DateTime.Today.AddDays(-6);
            dpTo.SelectedDate = DateTime.Today;
            pager.Reset();
            await SearchAsync();
        }

        private async void Filter_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            pager.Reset();
            await SearchAsync();
        }

        private bool TryGetPeriod(out DateTime from, out DateTime toExclusive)
        {
            from = toExclusive = DateTime.Today;
            if (!dpFrom.SelectedDate.HasValue || !dpTo.SelectedDate.HasValue)
            {
                MessageBox.Show(Window.GetWindow(this), "Choose both dates.", "Cartons", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            from = dpFrom.SelectedDate.Value.Date;
            toExclusive = dpTo.SelectedDate.Value.Date.AddDays(1);
            if (toExclusive <= from)
            {
                MessageBox.Show(Window.GetWindow(this), "The From date is after the To date.", "Cartons", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
            return true;
        }

        private string StatusFilter() => (cboStatus.SelectedItem as ComboBoxItem)?.Tag as string;

        public async Task SearchAsync()
        {
            if (_loading) return;
            if (!TryGetPeriod(out DateTime from, out DateTime to)) return;

            _loading = true;
            btnSearch.IsEnabled = false;
            try
            {
                string search = txtSearch.Text, status = StatusFilter();
                ClientNames.Fill(cboClient, await Task.Run(() => ScreenData.GetClientChoices()));
                string client = ClientNames.Selected(cboClient);
                PageArgs pageArgs = pager.Args(_sortBoxes);
                string clientSort = _sortClients.By; bool clientDesc = _sortClients.Desc;

                var sumTask = Task.Run(() => CartonData.GetSummary(from, to, search, client, status));
                var clientsTask = Task.Run(() => CartonData.GetByClient(from, to, search, client, status, clientSort, clientDesc));
                var boxesTask = Task.Run(() => CartonData.GetBoxes(from, to, search, client, status, 100, pageArgs));

                CartonSummary sum = await sumTask;
                List<CartonClientRow> clients = await clientsTask;
                PagedList<CartonRow> boxes = await boxesTask;

                if (boxes.Count == 0 && pager.Page > 0)
                {
                    pager.Reset();      // the list got shorter than this page: back to the first page
                    _loading = false;
                    btnSearch.IsEnabled = true;
                    await SearchAsync();
                    return;
                }

                ShowSummary(sum);
                gridClients.ItemsSource = clients;
                pager.SetTotal(boxes.Total);
                gridBoxes.ItemsSource = boxes;
                lblEmpty.Text = boxes.Count == 0 ? "No boxes match.\nChange the dates, the client or the result." : "";
                lblEmpty.Visibility = boxes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                lblCount.Text = $"{boxes.Total:N0} box(es) match.  Updated {DateTime.Now:HH:mm:ss}";
                lblCount.Foreground = (Brush)FindResource("MutedBrush");
            }
            catch (Exception ex)
            {
                lblCount.Text = "Cannot read the carton report: " + ex.Message;
                lblCount.Foreground = (Brush)FindResource("DangerBrush");
            }
            finally
            {
                _loading = false;
                btnSearch.IsEnabled = true;
            }
        }

        private void ShowSummary(CartonSummary s)
        {
            numBoxes.Text = s.Boxes.ToString("N0");
            subBoxes.Text = s.Boxes == s.WithArea ? "all reported an area" : $"{s.WithArea:N0} reported an area, {s.Boxes - s.WithArea:N0} did not";
            numArea.Text = s.TotalAreaCm2.ToString("N0", CultureInfo.CurrentCulture) + " cm²";
            subArea.Text = "of cardboard in total";
            numWeight.Text = s.TotalCartonKg.ToString("N2", CultureInfo.CurrentCulture) + " kg";
            subWeight.Text = "of carton in total";
            numAvg.Text = s.AvgAreaMm2.HasValue ? (s.AvgAreaMm2.Value / 100.0).ToString("N0", CultureInfo.CurrentCulture) + " cm²" : "–";
            string size = s.AvgSizeText.Length > 0 ? "average box " + s.AvgSizeText : "";
            string wt = s.AvgCartonG.HasValue ? "about " + s.AvgCartonG.Value.ToString("N0", CultureInfo.CurrentCulture) + " g of carton" : "no weight reported";
            subAvg.Text = size.Length > 0 ? wt + "; " + size : wt;
        }

        // ===== Export =====

        private async void btnExportBoxes_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetPeriod(out DateTime from, out DateTime to)) return;
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export cartons per box", Filter = "CSV file (*.csv)|*.csv", FileName = $"CMC-cartons-boxes-{from:yyyyMMdd}-{to.AddDays(-1):yyyyMMdd}.csv" };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            string search = txtSearch.Text, status = StatusFilter(), client = ClientNames.Selected(cboClient);

            btnExportBoxes.IsEnabled = false;
            try
            {
                var rows = await Task.Run(() => CartonData.GetBoxes(from, to, search, client, status, MaxExport));
                await Task.Run(() =>
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("Finished,Tracking number,Order,Client,Client code,Result,Length mm,Width mm,Height mm,Cardboard area mm2,Carton weight g,Box weight g,Machine,Operator,Archived,Job");
                    foreach (var r in rows)
                        sb.AppendLine(string.Join(",", new[]
                        {
                            Csv(r.FinishedText), Csv(r.TrackingNumber), Csv(r.OrderCode), Csv(r.ClientDisplay), Csv(r.ClientCode), Csv(r.Status),
                            Csv(r.LengthMm?.ToString()), Csv(r.WidthMm?.ToString()), Csv(r.HeightMm?.ToString()), Csv(r.AreaMm2?.ToString()), Csv(r.CartonG?.ToString()), Csv(r.WeightG?.ToString()),
                            Csv(r.MachineId), Csv(r.Operator), Csv(r.Archived ? "yes" : ""), Csv(r.PackJobId.ToString())
                        }));
                    System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
                });
                lblCount.Text = $"Exported {rows.Count:N0} box(es) to {System.IO.Path.GetFileName(dlg.FileName)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), "Cannot export: " + ex.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { btnExportBoxes.IsEnabled = true; }
        }

        private async void btnExportClients_Click(object sender, RoutedEventArgs e)
        {
            if (!TryGetPeriod(out DateTime from, out DateTime to)) return;
            var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Export cartons per client", Filter = "CSV file (*.csv)|*.csv", FileName = $"CMC-cartons-clients-{from:yyyyMMdd}-{to.AddDays(-1):yyyyMMdd}.csv" };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
            string search = txtSearch.Text, status = StatusFilter(), client = ClientNames.Selected(cboClient);

            btnExportClients.IsEnabled = false;
            try
            {
                var rows = await Task.Run(() => CartonData.GetByClient(from, to, search, client, status, _sortClients.By, _sortClients.Desc));
                await Task.Run(() =>
                {
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine("Client,Client code,Boxes,Boxes with area,Total cardboard cm2,Average cardboard cm2,Average box length mm,Average box width mm,Average box height mm,Total carton weight kg,Average carton weight g");
                    foreach (var r in rows)
                        sb.AppendLine(string.Join(",", new[]
                        {
                            Csv(r.ClientDisplay), Csv(r.ClientCode), r.Boxes.ToString(), r.WithArea.ToString(),
                            (r.TotalAreaMm2 / 100.0).ToString("0", CultureInfo.InvariantCulture),
                            r.AvgAreaMm2.HasValue ? (r.AvgAreaMm2.Value / 100.0).ToString("0", CultureInfo.InvariantCulture) : "",
                            r.AvgL.HasValue ? r.AvgL.Value.ToString("0", CultureInfo.InvariantCulture) : "",
                            r.AvgW.HasValue ? r.AvgW.Value.ToString("0", CultureInfo.InvariantCulture) : "",
                            r.AvgH.HasValue ? r.AvgH.Value.ToString("0", CultureInfo.InvariantCulture) : "",
                            (r.TotalCartonG / 1000.0).ToString("0.00", CultureInfo.InvariantCulture),
                            r.AvgCartonG.HasValue ? r.AvgCartonG.Value.ToString("0", CultureInfo.InvariantCulture) : ""
                        }));
                    System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));
                });
                lblCount.Text = $"Exported {rows.Count:N0} client(s) to {System.IO.Path.GetFileName(dlg.FileName)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), "Cannot export: " + ex.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { btnExportClients.IsEnabled = true; }
        }

        /// <summary>Quotes a CSV field; a leading = + - @ is prefixed so Excel does not run it as a formula.</summary>
        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if ("=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }
    }
}
