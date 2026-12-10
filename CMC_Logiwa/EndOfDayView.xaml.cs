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
    public enum PushKind { Box, Order, Finish, Local }

    /// <summary>One line of the End of day list: something that is not in Logiwa yet (a box, an order that was never fetched, or an order that is not finished).</summary>
    public sealed class PushRow : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        private bool _isChecked;
        public bool IsChecked
        {
            get { return _isChecked; }
            set
            {
                if (_isChecked == value) return;
                _isChecked = value;
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsChecked)));
            }
        }

        public PushKind Kind { get; set; }
        public bool Ignored { get; set; }
        public DateTime? When { get; set; }
        public string WhenText => When.HasValue ? When.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public DateTime? LastPush { get; set; }
        public string LastPushText => LastPush.HasValue ? LastPush.Value.ToString("dd'/'MM'/'yyyy HH:mm:ss") : "not yet";
        public string What { get; set; }
        public string OrderCode { get; set; }
        public string ClientDisplay { get; set; }
        public string ClientCode { get; set; }
        public string Tracking { get; set; }
        public string Measured { get; set; }
        public int Tries { get; set; }
        public string Why { get; set; }

        public UnsentResultItem Box { get; set; }
        public FailedOrderItem Failed { get; set; }
        public UnmarkedOrderItem Finish { get; set; }
        public LocalUnsentItem Local { get; set; }

        /// <summary>What "Ignore" stores for this line (the same table as ignored boxes): the box key, or ORDER:/FINISH: plus the order code.</summary>
        public string IgnoreTracking { get; set; }
        public int IgnorePackJob { get; set; }
    }

    /// <summary>
    /// End of day: ONE list of everything that is not in Logiwa yet (box weight and size, orders that were never fetched, orders not finished)
    /// and ONE button that pushes all of it again. What works leaves the list; what still fails stays with its reason.
    /// </summary>
    public partial class EndOfDayView : UserControl
    {
        private bool _loading;
        private bool _busy;
        private bool _suppress;          // the Client drop-down is being filled: do not reload
        private bool _clientFiltered;    // a single client is chosen (the totals line still covers every client)

        private List<UnsentResultItem> _boxes = new List<UnsentResultItem>();
        private List<LocalUnsentItem> _local = new List<LocalUnsentItem>();   // finished boxes this PC could not deliver to the web server
        private List<FailedOrderItem> _failed = new List<FailedOrderItem>();
        private List<UnmarkedOrderItem> _unmarked = new List<UnmarkedOrderItem>();
        private HashSet<string> _ignoredKeys = new HashSet<string>();
        private bool _haveData;
        private List<PushRow> _rows = new List<PushRow>();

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

        private void RowCheck_Click(object sender, RoutedEventArgs e) => UpdateButtons();

        private void SelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows) r.IsChecked = true;
            UpdateButtons();
        }

        private void SelectNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var r in _rows) r.IsChecked = false;
            UpdateButtons();
        }

        private void chkShowIgnored_Click(object sender, RoutedEventArgs e)
        {
            Rebuild();
        }

        private void UpdateButtons()
        {
            bool admin = SessionVariables.IsAdmin && !_busy;
            bool anyActive = _rows.Any(r => !r.Ignored);
            btnPushAll.IsEnabled = admin && anyActive && !_pushing;
            btnIgnore.IsEnabled = admin && _rows.Any(r => r.IsChecked && !r.Ignored);
            btnPutBack.IsEnabled = admin && _rows.Any(r => r.IsChecked && r.Ignored);
            btnPutBack.Visibility = chkShowIgnored.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            lblAdmin.Text = SessionVariables.IsAdmin ? "" : "Only an administrator can push again, ignore boxes or put them back.";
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
                catch (Exception) { }   // script 016 not installed yet: the list still works without the client filter
                string client = ClientNames.Selected(cboClient);
                _clientFiltered = client != null;

                // Orders: local database, always available.
                HistoryCounts c = await Task.Run(() => ScreenData.GetHistoryCounts(null, today, today, client));
                int open = c.NotPacked + c.Failed + c.Removed + c.InProgress;
                lblOrders.Text = $"Orders today: {c.Total:N0} received, {c.Completed:N0} completed, {open:N0} not completed "
                    + $"({c.NotPacked:N0} not packed, {c.Failed:N0} failed, {c.Removed:N0} removed, {c.InProgress:N0} in progress). The History tab lists them.";
                lblOrders.Foreground = open > 0 ? danger : muted;

                // Boxes this PC could not deliver to the web server: known locally, so listed even when the web server is down.
                try { _local = await Task.Run(() => ScreenData.GetLocalUnsent()); }
                catch (Exception) { _local = new List<LocalUnsentItem>(); }   // script 023 not installed yet

                DbSettings settings = DbSettingsStore.Load();
                if (settings == null || !settings.HasWebService)
                {
                    ShowProblem("The web service is not set up on this PC (Database settings).");
                    return;
                }

                var ignoredTask = Task.Run(() => ScreenData.GetIgnoredKeys());
                List<UnsentResultItem> items;
                EndOfDaySummaryItem summary = null;
                List<UnmarkedOrderItem> unmarked = null;
                List<FailedOrderItem> failed = null;
                using (var web = new CmcWebClient(settings))
                {
                    items = await web.GetUnsentResultsAsync(null, null, CancellationToken.None);
                    try
                    {
                        summary = await web.GetEndOfDaySummaryAsync(today, today.AddDays(1), CancellationToken.None);
                        unmarked = await web.GetUnmarkedOrdersAsync(CancellationToken.None);
                    }
                    catch (CmcWebException) { }   // the web VM does not have these yet: only the boxes are listed
                    try { failed = await web.GetFailedOrdersAsync(CancellationToken.None); }
                    catch (CmcWebException) { }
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
                    if (failed != null) failed = failed.Where(i => string.Equals(i.ClientCode, client, StringComparison.OrdinalIgnoreCase)).ToList();
                }

                _boxes = items;
                _unmarked = unmarked ?? new List<UnmarkedOrderItem>();
                _failed = failed ?? new List<FailedOrderItem>();
                _haveData = true;
                Rebuild();

                lblTotals.Text = summary == null
                    ? ""
                    : $"Today: {summary.BoxesInLogiwa:N0} box(es) are in Logiwa, {summary.OrdersMarked:N0} order(s) finished in Logiwa."
                      + (_clientFiltered ? " These totals cover all clients; the list shows the chosen client." : "");
                lblTotals.Foreground = muted;
            }
            catch (CmcWebException ex)
            {
                ShowProblem((_local.Count > 0 ? "The web server cannot be reached, so only the boxes this PC has not sent are listed. " : "Cannot read what is not in Logiwa. ") + ex.Message);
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
            _haveData = false;
            _boxes = new List<UnsentResultItem>();
            _failed = new List<FailedOrderItem>();
            _unmarked = new List<UnmarkedOrderItem>();
            Rebuild();
            lblBoxes.Text = text ?? "Not available.";
            lblBoxes.Foreground = (Brush)FindResource("DangerBrush");
        }

        /// <summary>Plain-words title of a box line, from the reason it is not in Logiwa (so the title never contradicts the reason).</summary>
        private static string BoxWhat(string reasonCode)
        {
            return reasonCode == "Waiting"
                ? "Box weight and size (waiting to send)"
                : "Box weight and size (could not update Logiwa)";
        }

        /// <summary>
        /// An order the web server could not fetch is End of day work only when pushing again can help: Logiwa or the network failed.
        /// Not when Logiwa answered that the order does not exist or has no label (a data problem to fix in Logiwa; the web server hears about
        /// the change by itself), nor when the order is cancelled or already shipped.
        /// </summary>
        private static bool IsOrderPushable(FailedOrderItem f)
        {
            string status = (f.LogiwaStatus ?? "").Trim();
            if (status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase) || status.Equals("Shipped", StringComparison.OrdinalIgnoreCase)) return false;
            string why = f.Reason ?? "";
            if (why.StartsWith("Order not found in Logiwa", StringComparison.OrdinalIgnoreCase)) return false;
            if (why.StartsWith("Order has no tracking numbers yet", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        /// <summary>End of day lists only what pushing again can fix: weight/size not updated (Logiwa or the web server could not be reached or refused).
        /// Boxes that are errors (no tracking number, zero measurement, unit not supported, no license plate) belong to the Errors list instead.</summary>
        private static bool IsPushable(UnsentResultItem b)
        {
            return b.ReasonCode == "Waiting" || b.ReasonCode == "LogiwaError";
        }

        /// <summary>Builds the one list from what is already loaded (no new request).</summary>
        private void Rebuild()
        {
            bool showIgnored = chkShowIgnored.IsChecked == true;
            var rows = new List<PushRow>();

            foreach (var b in _boxes.Where(IsPushable))
            {
                bool ignored = _ignoredKeys.Contains(b.Key);
                if (ignored && !showIgnored) continue;
                rows.Add(new PushRow
                {
                    Kind = PushKind.Box, Ignored = ignored, When = b.CompletedAtLocal, LastPush = b.LastAttemptAtLocal,
                    What = (ignored ? "Ignored: " : "") + BoxWhat(b.ReasonCode),
                    OrderCode = b.OrderCode, ClientDisplay = b.ClientDisplay, ClientCode = b.ClientCode, Tracking = b.TrackingNumber,
                    Measured = b.MeasuredText, Tries = b.AttemptCount, Why = b.Reason, Box = b
                });
            }

            // Boxes this PC has finished but not delivered to the web server. A box the web server already knows is listed above, with its own reason.
            var webKeys = new HashSet<string>(_boxes.Select(b => b.TrackingNumber + "|" + b.PackJobId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            foreach (var l in _local.Where(l => !webKeys.Contains(l.Key)))
                rows.Add(new PushRow
                {
                    Kind = PushKind.Local, When = l.CompletedAt, LastPush = l.LastAttemptAt,
                    What = "Box weight and size (not sent to the web server)",
                    OrderCode = l.OrderCode, ClientDisplay = l.ClientDisplay, ClientCode = l.ClientCode, Tracking = l.TrackingNumber,
                    Measured = l.MeasuredText, Tries = l.Attempts, Why = l.Reason, Local = l
                });

            foreach (var f in _failed.Where(IsOrderPushable))
                rows.Add(new PushRow
                {
                    Kind = PushKind.Order, When = f.UpdatedAtLocal, LastPush = f.UpdatedAtLocal,
                    What = "Order never reached the machine (" + (f.Stage ?? "?").ToLowerInvariant() + " not fetched)",
                    OrderCode = f.OrderCode, ClientDisplay = f.ClientDisplay, ClientCode = f.ClientCode,
                    Tries = f.Attempts, Why = f.Reason, Failed = f
                });

            // An order whose boxes are still missing or whose box results are not in Logiwa yet is already explained by the box lines above.
            foreach (var o in _unmarked.Where(o => o.ReasonCode != "BoxesMissing" && o.ReasonCode != "WeightNotSent"))
                rows.Add(new PushRow
                {
                    Kind = PushKind.Finish, When = o.LastPackedAtLocal, LastPush = o.LastAttemptAtLocal,
                    What = "Order not finished in Logiwa",
                    OrderCode = o.OrderCode, ClientDisplay = o.ClientDisplay, ClientCode = o.ClientCode,
                    Tries = o.Attempts, Why = o.Reason, Finish = o
                });

            // Every kind of line can be ignored (cleared from this list without sending anything). Boxes use their own key; orders use the order code.
            foreach (var r in rows)
            {
                switch (r.Kind)
                {
                    case PushKind.Box: r.IgnoreTracking = r.Box.TrackingNumber; r.IgnorePackJob = r.Box.PackJobId; break;
                    case PushKind.Local: r.IgnoreTracking = r.Local.TrackingNumber; r.IgnorePackJob = r.Local.PackJobId; break;
                    case PushKind.Order: r.IgnoreTracking = "ORDER:" + r.OrderCode; r.IgnorePackJob = 0; break;
                    default: r.IgnoreTracking = "FINISH:" + r.OrderCode; r.IgnorePackJob = 0; break;
                }
                r.Ignored = _ignoredKeys.Contains(ScreenData.IgnoreKey(r.IgnoreTracking, r.IgnorePackJob));
                if (r.Ignored && !r.What.StartsWith("Ignored: ")) r.What = "Ignored: " + r.What;
            }
            int ignoredCount = rows.Count(r => r.Ignored);
            rows = rows.Where(r => !r.Ignored || showIgnored).ToList();

            _rows = rows.OrderByDescending(r => r.When ?? DateTime.MinValue).ToList();
            gridPush.ItemsSource = _rows;

            int active = _rows.Count(r => !r.Ignored);
            lblListTitle.Text = $"Not in Logiwa yet ({active:N0})";
            SetEmpty(lblEmpty, active == 0 && _rows.Count == 0 && _haveData, "Everything is in Logiwa.");

            if (_haveData)
            {
                lblBoxes.Text = active == 0
                    ? "Everything is in Logiwa" + (ignoredCount > 0 ? $" ({ignoredCount:N0} line(s) ignored)." : ".")
                    : $"Not in Logiwa yet: {active:N0} ({_rows.Count(r => (r.Kind == PushKind.Box || r.Kind == PushKind.Local) && !r.Ignored):N0} box(es), "
                      + $"{_rows.Count(r => r.Kind == PushKind.Order):N0} order(s) not fetched, {_rows.Count(r => r.Kind == PushKind.Finish):N0} order(s) not finished). "
                      + "Press \"Push everything again\".";
                lblBoxes.Foreground = (Brush)FindResource(active == 0 ? "MutedBrush" : "DangerBrush");
            }

            lblStatus.Text = "";
            UpdateButtons();
        }

        private static void SetEmpty(TextBlock label, bool empty, string text)
        {
            label.Text = empty ? text : "";
            label.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- actions ----

        private bool _pushing;

        private static string RowKey(PushRow r) =>
            r.Kind == PushKind.Box ? "B" + r.Box.Key : r.Kind == PushKind.Local ? "B" + r.Local.Key : r.Kind == PushKind.Order ? "O" + r.Failed.OrderId : "F" + r.Finish.OrderId;

        /// <summary>
        /// Starts the push and returns control at once: the progress bar is updated in the background every few seconds, so the operator can open another
        /// tab meanwhile. A line counts as "tried" when its last push time changed or it left the list (the time comes from the web server, so the PC clock does not matter).
        /// </summary>
        private async void PushAll_Click(object sender, RoutedEventArgs e)
        {
            if (!SessionVariables.IsAdmin || _pushing) return;

            var boxIds = _rows.Where(r => r.Kind == PushKind.Box && !r.Ignored).Select(r => r.Box.Id).ToList();
            var orderIds = _rows.Where(r => r.Kind == PushKind.Order && !r.Ignored).Select(r => r.Failed.OrderId).ToList();
            var finishIds = _rows.Where(r => r.Kind == PushKind.Finish && !r.Ignored).Select(r => r.Finish.OrderId).ToList();
            var localIds = _rows.Where(r => r.Kind == PushKind.Local && !r.Ignored).Select(r => r.Local.PackJobId).ToList();
            int total = boxIds.Count + orderIds.Count + finishIds.Count + localIds.Count;
            if (total == 0) return;

            // One entry per box (same key while it is only on this PC and after it reached the web server), so a box that moves on is not counted as done.
            var baseline = _rows.Where(r => !r.Ignored).ToDictionary(RowKey, r => Tuple.Create(r.Kind, r.LastPush));
            var retriedOnWeb = new HashSet<string>(_rows.Where(r => !r.Ignored && r.Kind == PushKind.Box).Select(RowKey));
            var startedLocal = new HashSet<string>(_rows.Where(r => !r.Ignored && r.Kind == PushKind.Local).Select(RowKey));   // boxes with two steps to go
            var absent = new Dictionary<string, int>();

            _pushing = true;
            UpdateButtons();
            pnlProgress.Visibility = Visibility.Visible;
            barPush.IsIndeterminate = true;
            lblProgress.Text = $"Sending {total:N0} item(s) to the web server ...";
            lblStatus.Text = "";
            try
            {
                DbSettings settings = DbSettingsStore.Load();
                if (settings == null || !settings.HasWebService)
                {
                    lblStatus.Text = "The web service is not set up on this PC.";
                    return;
                }

                if (localIds.Count > 0)
                {
                    await Task.Run(() =>
                    {
                        ScreenData.RetryLocalNow(localIds);   // due at the next sync, within 20 s
                        // The web server logs the retries it receives itself; these boxes are not on it yet, so this PC reports them.
                        foreach (int id in localIds) OperatorLog.Record("PushAgain", packJobId: id, detail: "Box not yet on the web server: sent again.");
                    });
                    OrderSyncService.RequestPoll();
                }

                using (var web = new CmcWebClient(settings))
                {
                    if (boxIds.Count > 0) await web.RetryResultsAsync(boxIds, CancellationToken.None);
                    if (orderIds.Count > 0) await web.RetryFailedOrdersAsync(orderIds, CancellationToken.None);
                    if (finishIds.Count > 0) await web.RetryMarkAsync(finishIds, CancellationToken.None);
                }

                // The web server works through them in the background (a few seconds per round): look every 4 s, for at most 3 minutes.
                barPush.IsIndeterminate = false;
                int worked = 0, failed = 0, waiting = total;
                var until = DateTime.UtcNow.AddMinutes(3);
                int downLooks = 0;
                bool unreachable = false;
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(4));
                    await RefreshAsync();

                    // The web server cannot be reached (the list could not be read twice in a row): nothing more can happen now, so stop here instead of waiting out the 3 minutes.
                    downLooks = _haveData ? 0 : downLooks + 1;
                    if (downLooks >= 2) { unreachable = true; break; }

                    // Stage 2 in the same push: a box this PC just delivered now shows as a web box waiting for Logiwa. Send it on at once,
                    // so one press finishes everything (otherwise it would wait for the web server's own timer and need a second press).
                    var arrived = _rows.Where(r => !r.Ignored && r.Kind == PushKind.Box && baseline.ContainsKey(RowKey(r)) && !retriedOnWeb.Contains(RowKey(r))).ToList();
                    if (arrived.Count > 0)
                    {
                        try
                        {
                            using (var web2 = new CmcWebClient(settings))
                                await web2.RetryResultsAsync(arrived.Select(r => r.Box.Id).ToList(), CancellationToken.None);
                            foreach (var r in arrived)
                            {
                                retriedOnWeb.Add(RowKey(r));
                                baseline[RowKey(r)] = Tuple.Create(PushKind.Box, r.LastPush);   // measure "tried again" from here
                            }
                        }
                        catch (CmcWebException) { }   // the next round tries again
                    }

                    var now = _rows.ToDictionary(RowKey, r => Tuple.Create(r.Kind, r.LastPush));

                    // A line is finished when it has been gone from the list for two looks in a row (it may blink out between the PC and the web server),
                    // or when the web server tried it again and it failed again. A box that is only on this PC is never "failed again": this PC keeps
                    // trying by itself (the web server may still be starting), so it stays "waiting" until it moves on.
                    foreach (var k in baseline.Keys.ToList())
                        absent[k] = now.ContainsKey(k) ? 0 : (absent.ContainsKey(k) ? absent[k] : 0) + 1;
                    worked = baseline.Keys.Count(k => absent[k] >= 2);
                    failed = baseline.Count(kv => absent[kv.Key] < 2 && now.ContainsKey(kv.Key) && kv.Value.Item1 != PushKind.Local
                                                  && now[kv.Key].Item1 == kv.Value.Item1 && now[kv.Key].Item2 != kv.Value.Item2);
                    waiting = total - worked - failed;

                    // Two steps for a box that was only on this PC: 1 = sent to the web server, 2 = written to Logiwa. The bar covers both.
                    int units = 0, done = 0;
                    foreach (var kv in baseline)
                    {
                        bool twoSteps = startedLocal.Contains(kv.Key);
                        bool finished = absent[kv.Key] >= 2 || (now.ContainsKey(kv.Key) && kv.Value.Item1 != PushKind.Local && now[kv.Key].Item1 == kv.Value.Item1 && now[kv.Key].Item2 != kv.Value.Item2);
                        units += twoSteps ? 2 : 1;
                        if (finished) done += twoSteps ? 2 : 1;
                        else if (twoSteps && now.ContainsKey(kv.Key) && now[kv.Key].Item1 != PushKind.Local) done += 1;   // reached the web server
                    }
                    barPush.Value = 100.0 * done / units;
                    int atWeb = startedLocal.Count(k => baseline.ContainsKey(k) && absent[k] < 2 && now.ContainsKey(k) && now[k].Item1 != PushKind.Local);
                    int onPc = startedLocal.Count(k => baseline.ContainsKey(k) && absent[k] < 2 && now.ContainsKey(k) && now[k].Item1 == PushKind.Local);
                    string step = onPc > 0 ? $" Step 1 of 2: {onPc:N0} still to reach the web server." : atWeb > 0 ? $" Step 2 of 2: {atWeb:N0} being written to Logiwa." : "";
                    lblProgress.Text = $"{worked + failed:N0} of {total:N0} done: {worked:N0} worked, {failed:N0} failed again, {waiting:N0} waiting.{step}";
                    if (waiting <= 0 || DateTime.UtcNow > until) break;
                }

                if (unreachable)
                {
                    lblStatus.Text = "The push could not finish: the web server cannot be reached. The item stays in the list and this PC keeps trying by itself. Press Push everything again when the server is back.";
                    lblStatus.Foreground = (Brush)FindResource("DangerBrush");
                    return;
                }

                int left = _rows.Count(r => !r.Ignored);
                lblStatus.Text = left == 0
                    ? $"Pushed {total:N0} item(s) again: everything is in Logiwa now."
                    : $"Pushed {total:N0} item(s) again: {worked:N0} worked, {failed:N0} failed again" + (waiting > 0 ? $", {waiting:N0} not tried yet" : "") + ". See the Why column.";
                if (orderIds.Count > 0) lblStatus.Text += " Orders that were never fetched are tried again in the background; if they fail again they come back to this list.";
                lblStatus.Foreground = (Brush)FindResource(left == 0 ? "MutedBrush" : "DangerBrush");
            }
            catch (Exception ex)
            {
                lblStatus.Text = "Cannot push again: " + ex.Message;
                lblStatus.Foreground = (Brush)FindResource("DangerBrush");
            }
            finally
            {
                _pushing = false;
                pnlProgress.Visibility = Visibility.Collapsed;
                UpdateButtons();
            }
        }

        private async void Ignore_Click(object sender, RoutedEventArgs e)
        {
            var selected = _rows.Where(r => r.IsChecked && !r.Ignored).ToList();
            if (selected.Count == 0 || !SessionVariables.IsAdmin) return;

            if (MessageBox.Show(Window.GetWindow(this),
                    $"Ignore {selected.Count} line(s)?\n\nThey leave this list and are not counted as missing. Nothing is sent to Logiwa for them. You can put them back later (tick \"Show ignored lines\").",
                    "Ignore", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            await ChangeIgnoredAsync(selected, add: true);
        }

        private async void PutBack_Click(object sender, RoutedEventArgs e)
        {
            var selected = _rows.Where(r => r.IsChecked && r.Ignored).ToList();
            if (selected.Count == 0 || !SessionVariables.IsAdmin) return;

            await ChangeIgnoredAsync(selected, add: false);
        }

        private async Task ChangeIgnoredAsync(List<PushRow> items, bool add)
        {
            _busy = true;
            UpdateButtons();
            try
            {
                var pairs = items.Select(i => new KeyValuePair<string, int>(i.IgnoreTracking, i.IgnorePackJob)).ToList();
                string user = SessionVariables.UserName;
                await Task.Run(() =>
                {
                    if (add) ScreenData.AddIgnored(pairs, user);
                    else ScreenData.RemoveIgnored(pairs);
                });

                foreach (var i in items)
                {
                    string key = ScreenData.IgnoreKey(i.IgnoreTracking, i.IgnorePackJob);
                    if (add) _ignoredKeys.Add(key);
                    else _ignoredKeys.Remove(key);
                }
                Rebuild();
                lblStatus.Text = add ? $"{items.Count:N0} line(s) ignored." : $"{items.Count:N0} line(s) put back.";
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

        // ---- export ----

        private void btnExport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export what is not in Logiwa",
                Filter = "CSV file (*.csv)|*.csv",
                FileName = $"CMC-not-in-Logiwa-{DateTime.Now:yyyyMMdd-HHmm}.csv"
            };
            if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("When (local),Last push (local),What,Ignored,Order,Client,Client code,Tracking number,Measured,Tries,Why");
                foreach (var r in _rows)
                    sb.AppendLine(string.Join(",", new[]
                    {
                        Csv(r.WhenText), Csv(r.LastPushText), Csv(r.What), Csv(r.Ignored ? "yes" : ""), Csv(r.OrderCode), Csv(r.ClientDisplay), Csv(r.ClientCode),
                        Csv(r.Tracking), Csv(r.Measured), Csv(r.Tries.ToString()), Csv(r.Why)
                    }));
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
    }
}
