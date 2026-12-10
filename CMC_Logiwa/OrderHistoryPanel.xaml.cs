using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CMC_Logiwa.Services;

namespace CMC_Logiwa
{
    /// <summary>One line of the merged trail: a step the machine reported, or a line of the web server's history.</summary>
    public sealed class HistoryLine
    {
        public DateTime When { get; set; }
        public string Who { get; set; }
        public string Text { get; set; }
        public string WhenText => When.ToString("dd'/'MM'/'yyyy HH:mm:ss");
    }

    /// <summary>
    /// "History of this order": the web server's trail (Logiwa, web jobs, packing PC, operators) merged with the steps this PC's machine reported.
    /// An order in error shows the error first (red) and the newest line first; any other order shows its progress and Logiwa status first and
    /// reads like a story, oldest line first. The web part is read on demand; when the web server cannot be reached the machine steps still show.
    /// </summary>
    public partial class OrderHistoryPanel : UserControl
    {
        private int _version;

        public OrderHistoryPanel()
        {
            InitializeComponent();
        }

        public void Clear()
        {
            _version++;
            errorCard.Visibility = Visibility.Collapsed;
            txtProgress.Visibility = Visibility.Collapsed;
            txtStatus.Visibility = Visibility.Collapsed;
            txtNote.Visibility = Visibility.Collapsed;
            lst.ItemsSource = null;
            lst.Visibility = Visibility.Collapsed;
        }

        /// <param name="orderCode">The order whose trail is wanted (empty: only the machine steps show).</param>
        /// <param name="machineSteps">The steps this PC recorded for the box (already read; may be null).</param>
        /// <param name="errorText">Why the order is in error, in words; null when it is not in error.</param>
        public async Task ShowAsync(string orderCode, List<JobEvent> machineSteps, string errorText, string trackingNumber = null)
        {
            int version = ++_version;
            bool inError = !string.IsNullOrWhiteSpace(errorText);

            var lines = new List<HistoryLine>();
            if (machineSteps != null)
                foreach (JobEvent e in machineSteps)
                    lines.Add(new HistoryLine
                    {
                        When = e.EventAt,
                        Who = "CMC machine" + (string.IsNullOrWhiteSpace(e.MachineId) ? "" : " " + e.MachineId),
                        Text = e.EventType + (string.IsNullOrWhiteSpace(e.Detail) ? "" : " " + e.Detail)
                    });

            Render(lines, null, inError, errorText, "Reading the web server's history ...");

            // What operators did on this PC. Kept locally too, so it shows even while the web server is down.
            List<OperatorActionItem> mine = await Task.Run(() => OperatorLog.ForOrder(orderCode, trackingNumber));

            List<OrderHistoryEntry> web = null;
            string note = null;
            if (string.IsNullOrWhiteSpace(orderCode))
                note = "No order code: only the machine's steps are shown.";
            else
            {
                try
                {
                    DbSettings settings = DbSettingsStore.Load();
                    if (settings == null || !settings.HasWebService)
                        note = "The web service is not set up on this PC: only the machine's steps are shown.";
                    else
                        using (var client = new CmcWebClient(settings))
                            web = await client.GetOrderHistoryAsync(orderCode, 300, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    note = "The web server's history is not available (" + ex.Message + "). Only the machine's steps are shown.";
                }
            }

            if (version != _version) return;   // another row was selected while this one loaded

            // A local action the web server already has (same type, user and moment) is shown once, from the web server's trail.
            foreach (OperatorActionItem a in mine)
            {
                bool onWeb = web != null && web.Any(h => h.Source == "Operator" && h.EventType == a.Type &&
                    string.Equals(h.Actor, a.User, StringComparison.OrdinalIgnoreCase) && Math.Abs((h.AtLocal - a.AtLocal).TotalSeconds) < 2);
                if (onWeb) continue;
                lines.Add(new HistoryLine
                {
                    When = a.AtLocal,
                    Who = "Operator " + a.User,
                    Text = a.Text + (a.Sent ? "" : " (not on the web server yet)")
                });
            }

            if (web != null)
            {
                if (web.Count == 0) note = "The web server has no history for this order (it may be older than the history).";
                foreach (OrderHistoryEntry h in web)
                    lines.Add(new HistoryLine
                    {
                        When = h.AtLocal,
                        Who = h.Who,
                        Text = h.Detail + (string.IsNullOrWhiteSpace(h.TrackingNumber) ? "" : " [" + h.TrackingNumber + "]")
                    });
            }
            Render(lines, web, inError, errorText, note);
        }

        private void Render(List<HistoryLine> lines, List<OrderHistoryEntry> web, bool inError, string errorText, string note)
        {
            // In error: what went wrong first, newest line first (the cause is on top). Otherwise: progress first, like a story.
            var sorted = inError ? lines.OrderByDescending(l => l.When).ToList() : lines.OrderBy(l => l.When).ToList();

            errorCard.Visibility = inError ? Visibility.Visible : Visibility.Collapsed;
            txtError.Text = errorText ?? "";

            bool showProgress = !inError && web != null && web.Count > 0;
            txtProgress.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
            txtStatus.Visibility = showProgress ? Visibility.Visible : Visibility.Collapsed;
            if (showProgress)
            {
                txtProgress.Text = ProgressText(web);
                OrderHistoryEntry statusLine = web.Where(h => (h.EventType == "StatusChanged" || h.EventType == "OrderReceived") && !string.IsNullOrWhiteSpace(h.ToValue))
                                                  .OrderByDescending(h => h.AtLocal).FirstOrDefault();
                txtStatus.Text = statusLine == null ? "" : "Logiwa status: " + statusLine.ToValue;
            }

            txtNote.Text = note ?? "";
            txtNote.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;

            lst.ItemsSource = sorted;
            lst.Visibility = sorted.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>"✓ Received › ✓ Details fetched › ○ Label ready ...": which steps the web server's trail has reached.</summary>
        internal static string ProgressText(List<OrderHistoryEntry> web)
        {
            bool Has(params string[] types) => web.Any(h => types.Contains(h.EventType));
            var steps = new[]
            {
                new KeyValuePair<string, bool>("Received", Has("OrderReceived", "CatchUpRecovered")),
                new KeyValuePair<string, bool>("Details fetched", Has("OrderFetched")),
                new KeyValuePair<string, bool>("Label ready", Has("LabelFetched")),
                new KeyValuePair<string, bool>("Packed", Has("ResultReceived")),
                new KeyValuePair<string, bool>("Weight and size in Logiwa", Has("ResultSent")),
                new KeyValuePair<string, bool>("Marked SUCCESS", Has("SuccessMarked"))
            };
            return string.Join("  ›  ", steps.Select(s => (s.Value ? "✓ " : "○ ") + s.Key));
        }
    }
}
