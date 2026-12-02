using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CMC_Logiwa.Models;
using CMC_Logiwa.Services;

namespace CMC_Logiwa
{
    /// <summary>
    /// End of day tab: what is not finished. Top line: today's orders that are not completed (local history). Below, boxes the machine
    /// measured whose weight and size did not reach Logiwa (asked from the web service) in three lists on one screen:
    /// Today, Older, and Ignored (boxes the operator chose to ignore; remembered in the local database). A box that reaches Logiwa
    /// disappears from every list. Tick boxes (or Select all) and use the buttons. Send again, Ignore and Put back are for administrators.
    /// </summary>
    public partial class EndOfDayView : UserControl
    {
        private bool _loading;
        private bool _busy;
        private bool _suppress;          // the Client drop-down is being filled: do not reload
        private bool _clientFiltered;    // a single client is chosen (the web service totals still cover every client)

        private List<UnsentResultItem> _all = new List<UnsentResultItem>();
        private HashSet<string> _ignoredKeys = new HashSet<string>();
        private bool _haveBoxes;

        private List<UnsentResultItem> _today = new List<UnsentResultItem>();
        private List<UnsentResultItem> _older = new List<UnsentResultItem>();
        private List<UnsentResultItem> _ignored = new List<UnsentResultItem>();

        public EndOfDayView()
        {
            InitializeComponent();
            IsVisibleChanged += async (s, e) =>
            {
                if (IsVisible)
                    await RefreshAsync();
            };
        }

        private async void btnRefresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

        private async void cboClient_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress || !IsLoaded) return;
            await RefreshAsync();
        }

        // ---- the three lists, found by the Tag of the button ----

        private static string TagOf(object sender) => (sender as FrameworkElement)?.Tag as string;

        private List<UnsentResultItem> ListFor(string tag) => tag == "today" ? _today : tag == "older" ? _older : _ignored;

        private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateButtons();

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var i in ListFor(TagOf(sender))) i.IsChecked = true;
            UpdateButtons();
        }

        private void SelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var i in ListFor(TagOf(sender))) i.IsChecked = false;
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool admin = SessionVariables.IsAdmin && !_busy;
            btnTodaySend.IsEnabled = admin && _today.Any(i => i.IsChecked);
            btnTodayIgnore.IsEnabled = admin && _today.Any(i => i.IsChecked);
            btnOlderSend.IsEnabled = admin && _older.Any(i => i.IsChecked);
            btnOlderIgnore.IsEnabled = admin && _older.Any(i => i.IsChecked);
            btnIgnoredSend.IsEnabled = admin && _ignored.Any(i => i.IsChecked);
            btnIgnoredBack.IsEnabled = admin && _ignored.Any(i => i.IsChecked);
            btnMarkAgain.IsEnabled = admin && _unmarked.Any(i => i.IsChecked);
            lblAdmin.Text = SessionVariables.IsAdmin ? "" : "Only an administrator can send boxes again, ignore them or put them back.";
        }

        // ---- loading ----

        public async Task RefreshAsync()
        {
            if (_loading) return;

            _loading = true;
            btnRefresh.IsEnabled = false;
            Brush muted = (Brush)FindResource("MutedBrush");
            Brush danger = (Brush)FindResource("DangerBrush");
            DateTime today = DateTime.Today;

            try
            {
                // Client drop-down (names), then the choice
                try { ClientNames.Fill(cboClient, await Task.Run(() => ScreenData.GetClientChoices()), s => _suppress = s); }
                catch (Exception) { }   // script 016 not installed yet: the lists still work without the client filter
                string client = ClientNames.Selected(cboClient);
                _clientFiltered = client != null;

                // Orders: local database, always available.
                HistoryCounts c = await Task.Run(() => ScreenData.GetHistoryCounts(null, today, today, client));
                int open = c.NotPacked + c.Failed + c.Removed + c.InProgress;
                lblOrders.Text = $"Orders today: {c.Total:N0} received, {c.Completed:N0} completed, {open:N0} not completed "
                    + $"({c.NotPacked:N0} not packed, {c.Failed:N0} failed, {c.Removed:N0} removed, {c.InProgress:N0} in progress). The History tab lists them.";
                lblOrders.Foreground = open > 0 ? danger : muted;

                // Boxes: the web service (everything not in Logiwa, any day), and what this PC chose to ignore.
                DbSettings settings = DbSettingsStore.Load();
                if (settings == null || !settings.HasWebService)
                {
                    ShowProblem("Boxes: the web service is not set up on this PC (Database settings).");
                    return;
                }

                var ignoredTask = Task.Run(() => ScreenData.GetIgnoredKeys());
                List<UnsentResultItem> items;
                EndOfDaySummaryItem summary = null;
                List<UnmarkedOrderItem> unmarked = null;
                string newPartProblem = null;
                using (var web = new CmcWebClient(settings))
                {
                    items = await web.GetUnsentResultsAsync(null, null, CancellationToken.None);
                    try
                    {
                        summary = await web.GetEndOfDaySummaryAsync(today, today.AddDays(1), CancellationToken.None);
                        unmarked = await web.GetUnmarkedOrdersAsync(CancellationToken.None);
                    }
                    catch (CmcWebException ex)
                    {
                        newPartProblem = ex.Message;   // for example the web VM does not have the totals yet
                    }
                }
                _ignoredKeys = await ignoredTask;

                // The client of every box / order (this PC knows it by order code), then the chosen client's only.
                try
                {
                    var boxesCopy = items; var ordersCopy = unmarked ?? new List<UnmarkedOrderItem>();
                    await Task.Run(() => ScreenData.AttachClients(boxesCopy, ordersCopy));
                }
                catch (Exception) { }   // script 016 not installed yet: no client names
                if (client != null)
                {
                    items = items.Where(i => string.Equals(i.ClientCode, client, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (unmarked != null) unmarked = unmarked.Where(i => string.Equals(i.ClientCode, client, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                _all = items;
                _haveBoxes = true;
                Repartition();
                ShowTotals(summary, unmarked, newPartProblem);
            }
            catch (CmcWebException ex)
            {
                ShowProblem("Boxes: cannot read the unsent boxes. " + ex.Message);
            }
            catch (Exception ex)
            {
                lblOrders.Text = "Cannot read the orders: " + ex.Message;
                lblOrders.Foreground = danger;
                ShowProblem(null);
            }
            finally
            {
                _loading = false;
                btnRefresh.IsEnabled = true;
            }
        }

        private void ShowProblem(string text)
        {
            _haveBoxes = false;
            _all = new List<UnsentResultItem>();
            Repartition();
            lblBoxes.Text = text ?? "Boxes: not available.";
            lblBoxes.Foreground = (Brush)FindResource("DangerBrush");
        }

        /// <summary>Splits the boxes into Today, Older and Ignored from what is already loaded (no new request).</summary>
        private void Repartition()
        {
            DateTime today = DateTime.Today;
            foreach (var i in _all) i.IsChecked = false;

            _ignored = _all.Where(i => _ignoredKeys.Contains(i.Key)).ToList();
            var rest = _all.Where(i => !_ignoredKeys.Contains(i.Key)).ToList();
            _today = rest.Where(i => i.CompletedAtLocal.HasValue && i.CompletedAtLocal.Value.Date == today).ToList();
            _older = rest.Where(i => !i.CompletedAtLocal.HasValue || i.CompletedAtLocal.Value.Date != today).ToList();

            gridToday.ItemsSource = _today;
            gridOlder.ItemsSource = _older;
            gridIgnored.ItemsSource = _ignored;

            lblTodayTitle.Text = $"Today ({_today.Count:N0})";
            lblOlderTitle.Text = $"Older ({_older.Count:N0})";
            lblIgnoredTitle.Text = $"Ignored ({_ignored.Count:N0})";

            SetEmpty(lblTodayEmpty, _today.Count == 0 && _haveBoxes, "Every box measured today is in Logiwa.");
            SetEmpty(lblOlderEmpty, _older.Count == 0 && _haveBoxes, "No older box is waiting.");
            SetEmpty(lblIgnoredEmpty, _ignored.Count == 0 && _haveBoxes, "Nothing is ignored.");

            if (_haveBoxes)
            {
                int active = _today.Count + _older.Count;
                lblBoxes.Text = active == 0
                    ? "Boxes: every measured box is in Logiwa" + (_ignored.Count > 0 ? $" ({_ignored.Count:N0} ignored)." : ".")
                    : $"Boxes not in Logiwa: {active:N0} ({_today.Count:N0} today, {_older.Count:N0} older); {_ignored.Count:N0} ignored.";
                lblBoxes.Foreground = (Brush)FindResource(active == 0 ? "MutedBrush" : "DangerBrush");
            }

            lblStatus.Text = "";
            UpdateButtons();
        }

        private void ShowTotals(EndOfDaySummaryItem s, List<UnmarkedOrderItem> unmarked, string problem)
        {
            Brush muted = (Brush)FindResource("MutedBrush");
            Brush danger = (Brush)FindResource("DangerBrush");

            if (s == null || unmarked == null)
            {
                _unmarked = new List<UnmarkedOrderItem>();
                gridMark.ItemsSource = _unmarked;
                lblMarkTitle.Text = "Packed orders not marked SUCCESS";
                SetEmpty(lblMarkEmpty, false, "");
                lblTotals.Text = "Totals: not available. " + (problem ?? "");
                lblTotals.Foreground = danger;
                UpdateButtons();
                return;
            }

            _unmarked = unmarked;
            gridMark.ItemsSource = _unmarked;
            lblMarkTitle.Text = $"Packed orders not marked SUCCESS ({_unmarked.Count:N0})";
            SetEmpty(lblMarkEmpty, _unmarked.Count == 0, "Every packed order is marked SUCCESS in Logiwa.");

            lblTotals.Text = $"Today: {s.BoxesInLogiwa:N0} box(es) in Logiwa, {s.BoxesPending:N0} pending, {s.BoxesFailed:N0} gave up; "
                + $"{s.OrdersMarked:N0} order(s) marked SUCCESS. Packed orders not marked yet (any day): {s.OrdersNotMarked:N0}."
                + (_clientFiltered ? " These totals cover all clients; the lists show the chosen client." : "");
            lblTotals.Foreground = (s.BoxesPending + s.BoxesFailed > 0 || s.OrdersNotMarked > 0) ? danger : muted;
            UpdateButtons();
        }

        private List<UnmarkedOrderItem> _unmarked = new List<UnmarkedOrderItem>();

        private void MarkRowCheck_Click(object sender, RoutedEventArgs e) => UpdateButtons();

        private void MarkSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var i in _unmarked) i.IsChecked = true;
            UpdateButtons();
        }

        private void MarkSelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var i in _unmarked) i.IsChecked = false;
            UpdateButtons();
        }

        private async void MarkAgain_Click(object sender, RoutedEventArgs e)
        {
            var selected = _unmarked.Where(i => i.IsChecked).ToList();
            if (selected.Count == 0 || !SessionVariables.IsAdmin) return;

            int notReady = selected.Count(i => i.ReasonCode == "BoxesMissing" || i.ReasonCode == "WeightNotSent");
            string warn = notReady > 0
                ? $"\n\n{notReady} of them are waiting for boxes to be packed or for their weight and size to reach Logiwa. They are marked after that, not now."
                : "";
            if (MessageBox.Show(Window.GetWindow(this), $"Try marking {selected.Count} order(s) SUCCESS in Logiwa again?{warn}", "Try marking again",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            _busy = true;
            UpdateButtons();
            string message;
            try
            {
                DbSettings settings = DbSettingsStore.Load();
                if (settings == null || !settings.HasWebService)
                {
                    lblStatus.Text = "The web service is not set up on this PC.";
                    return;
                }

                int reset;
                using (var web = new CmcWebClient(settings))
                    reset = await web.RetryMarkAsync(selected.Select(i => i.OrderId), CancellationToken.None);

                await Task.Delay(TimeSpan.FromSeconds(8));
                message = $"{reset:N0} order(s) were queued to be marked again. The list shows what is still not marked.";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Cannot try again: " + ex.Message;
                lblStatus.Foreground = (Brush)FindResource("DangerBrush");
                return;
            }
            finally
            {
                _busy = false;
                UpdateButtons();
            }

            await RefreshAsync();
            lblStatus.Text = message;
            lblStatus.Foreground = (Brush)FindResource("MutedBrush");
        }

        // ---- export ----

        private void btnExport_Click(object sender, RoutedEventArgs e)
        {
            bool marks = tabsEod.SelectedIndex == 1;
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = marks ? "Export orders not marked SUCCESS" : "Export boxes not in Logiwa",
                Filter = "CSV file (*.csv)|*.csv",
                FileName = (marks ? "CMC-orders-not-marked-" : "CMC-boxes-not-in-Logiwa-") + $"{DateTime.Now:yyyyMMdd-HHmm}.csv"
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            try
            {
                var sb = new System.Text.StringBuilder();
                if (marks)
                {
                    sb.AppendLine("Last packed (local),Order,Client,Client code,Boxes,Packed,In Logiwa,State,Tries,Reason code,Reason");
                    foreach (var o in _unmarked)
                        sb.AppendLine(string.Join(",", new[]
                        {
                            Csv(o.PackedText), Csv(o.OrderCode), Csv(o.ClientDisplay), Csv(o.ClientCode), Csv(o.Boxes.ToString()), Csv(o.BoxesPacked.ToString()), Csv(o.BoxesInLogiwa.ToString()),
                            Csv(o.StateText), Csv(o.Attempts.ToString()), Csv(o.ReasonCode), Csv(o.Reason)
                        }));
                }
                else
                {
                    sb.AppendLine("List,Packed (local),Tracking number,Order,Client,Client code,Job,Weight g,Length mm,Width mm,Height mm,State,Tries,Reason code,Reason");
                    foreach (var pair in new[] { Tuple.Create("Today", _today), Tuple.Create("Older", _older), Tuple.Create("Ignored", _ignored) })
                        foreach (var r in pair.Item2)
                            sb.AppendLine(string.Join(",", new[]
                            {
                                Csv(pair.Item1), Csv(r.CompletedText), Csv(r.TrackingNumber), Csv(r.OrderCode), Csv(r.ClientDisplay), Csv(r.ClientCode), Csv(r.PackJobId.ToString()),
                                Csv(r.BoxWeightG.ToString()), Csv(r.LengthMm.ToString()), Csv(r.WidthMm.ToString()), Csv(r.HeightMm.ToString()),
                                Csv(r.StatusText), Csv(r.AttemptCount.ToString()), Csv(r.ReasonCode), Csv(r.Reason)
                            }));
                }
                System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new System.Text.UTF8Encoding(true));   // BOM so Excel reads it as UTF-8
                lblStatus.Text = "Saved " + System.IO.Path.GetFileName(dlg.FileName);
                lblStatus.Foreground = (Brush)FindResource("MutedBrush");
            }
            catch (Exception ex)
            {
                MessageBox.Show(Window.GetWindow(this), "Cannot export: " + ex.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>Quotes a CSV field; a leading = + - @ is prefixed so Excel does not run it as a formula.</summary>
        private static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if ("=+-@".IndexOf(s[0]) >= 0) s = "'" + s;
            return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        private static void SetEmpty(TextBlock label, bool empty, string text)
        {
            label.Text = empty ? text : "";
            label.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- actions ----

        private async void SendAgain_Click(object sender, RoutedEventArgs e)
        {
            var selected = ListFor(TagOf(sender)).Where(i => i.IsChecked).ToList();
            if (selected.Count == 0) return;

            int hopeless = selected.Count(i => !i.RetryMayHelp);
            int noPlate = selected.Count(i => i.ReasonCode == "NoPlate");
            string warn = "";
            if (noPlate > 0) warn += $"\n\n{noPlate} of them have no plate in Logiwa: they will fail again until Logiwa has the plate.";
            if (hopeless > 0) warn += $"\n\n{hopeless} of them cannot be fixed by sending again (zero measurement or unknown unit).";

            if (MessageBox.Show(Window.GetWindow(this), $"Send {selected.Count} box(es) to Logiwa again?{warn}", "Send again",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            await RetryAsync(selected.Select(i => i.Id).ToList());
        }

        private async Task RetryAsync(List<long> ids)
        {
            if (!SessionVariables.IsAdmin) return;

            _busy = true;
            UpdateButtons();
            string message;
            try
            {
                DbSettings settings = DbSettingsStore.Load();
                if (settings == null || !settings.HasWebService)
                {
                    lblStatus.Text = "The web service is not set up on this PC.";
                    return;
                }

                int queued;
                using (var web = new CmcWebClient(settings))
                    queued = await web.RetryResultsAsync(ids, CancellationToken.None);

                // The web service writes to Logiwa within seconds; give it a moment before the lists are read again.
                await Task.Delay(TimeSpan.FromSeconds(8));
                message = $"{queued:N0} box(es) were queued to be sent again. The lists show what is still not in Logiwa.";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Cannot send again: " + ex.Message;
                lblStatus.Foreground = (Brush)FindResource("DangerBrush");
                return;
            }
            finally
            {
                _busy = false;
                UpdateButtons();
            }

            await RefreshAsync();
            lblStatus.Text = message;
            lblStatus.Foreground = (Brush)FindResource("MutedBrush");
        }

        private async void Ignore_Click(object sender, RoutedEventArgs e)
        {
            var selected = ListFor(TagOf(sender)).Where(i => i.IsChecked).ToList();
            if (selected.Count == 0 || !SessionVariables.IsAdmin) return;

            if (MessageBox.Show(Window.GetWindow(this),
                    $"Ignore {selected.Count} box(es)?\n\nThey move to the Ignored list below and are not counted as missing. They are not sent to Logiwa. You can put them back later.",
                    "Ignore", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            await ChangeIgnoredAsync(selected, add: true);
        }

        private async void PutBack_Click(object sender, RoutedEventArgs e)
        {
            var selected = _ignored.Where(i => i.IsChecked).ToList();
            if (selected.Count == 0 || !SessionVariables.IsAdmin) return;

            await ChangeIgnoredAsync(selected, add: false);
        }

        private async Task ChangeIgnoredAsync(List<UnsentResultItem> items, bool add)
        {
            _busy = true;
            UpdateButtons();
            try
            {
                var pairs = items.Select(i => new KeyValuePair<string, int>(i.TrackingNumber, i.PackJobId)).ToList();
                string user = SessionVariables.UserName;
                await Task.Run(() =>
                {
                    if (add) ScreenData.AddIgnored(pairs, user);
                    else ScreenData.RemoveIgnored(pairs);
                });

                foreach (var i in items)
                {
                    if (add) _ignoredKeys.Add(i.Key);
                    else _ignoredKeys.Remove(i.Key);
                }
                Repartition();
                lblStatus.Text = add ? $"{items.Count:N0} box(es) moved to Ignored." : $"{items.Count:N0} box(es) put back.";
                lblStatus.Foreground = (Brush)FindResource("MutedBrush");
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Cannot save the change: " + ex.Message + " (Is database script 015 installed on this PC?)";
                lblStatus.Foreground = (Brush)FindResource("DangerBrush");
            }
            finally
            {
                _busy = false;
                UpdateButtons();
            }
        }
    }
}
