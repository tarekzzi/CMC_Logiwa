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
                // Orders: local database, always available.
                HistoryCounts c = await Task.Run(() => ScreenData.GetHistoryCounts(null, today, today));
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
                using (var web = new CmcWebClient(settings))
                    items = await web.GetUnsentResultsAsync(null, null, CancellationToken.None);
                _ignoredKeys = await ignoredTask;

                _all = items;
                _haveBoxes = true;
                Repartition();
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
