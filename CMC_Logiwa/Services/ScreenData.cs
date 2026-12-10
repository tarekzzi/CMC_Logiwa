using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Windows.Controls;

namespace CMC_Logiwa.Services
{
    /// <summary>The figures on the Overview tab.</summary>
    public sealed class DashboardCounts
    {
        public int ProcessedToday { get; set; }
        public int ProcessedWeek { get; set; }
        public int ProcessedMonth { get; set; }
        public int ProblemsToday { get; set; }
        public int ProblemsWeek { get; set; }
        public int ProblemsMonth { get; set; }
        public int Available { get; set; }
        public int NoLabel { get; set; }
        public int InProgress { get; set; }
    }

    /// <summary>Totals of the dashboard for the chosen period and filters.</summary>
    public sealed class DashboardSummary
    {
        public int Completed { get; set; }
        public int Failed { get; set; }
        public int Removed { get; set; }
        public double? AvgSec { get; set; }      // average processing time (scan to END) of completed boxes
        public int? MinSec { get; set; }
        public int? MaxSec { get; set; }
        public DateTime? FirstAt { get; set; }
        public DateTime? LastAt { get; set; }
        public int ActiveHours { get; set; }     // clock hours in which at least one box was completed
        public DateTime? PeakHour { get; set; }
        public int PeakCount { get; set; }
        public int Problems => Failed + Removed;
    }

    /// <summary>One hour or one day of the dashboard charts.</summary>
    public sealed class SeriesPoint
    {
        public DateTime Start { get; set; }
        public int Completed { get; set; }
        public int Problems { get; set; }
        public double? AvgSec { get; set; }
    }

    /// <summary>One operator's share of the period.</summary>
    public sealed class OperatorRow
    {
        public string Operator { get; set; }
        public int Completed { get; set; }
        public int Problems { get; set; }
        public double? AvgSec { get; set; }
    }

    /// <summary>A quiet spell between two finished boxes.</summary>
    public sealed class StopRow
    {
        public DateTime StoppedAt { get; set; }
        public DateTime ResumedAt { get; set; }
        public int Seconds { get; set; }

        public string StoppedText => StoppedAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");
        public string ResumedText => ResumedAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");
        public string LengthText => Seconds >= 3600 ? $"{Seconds / 3600} h {Seconds % 3600 / 60} min" : $"{Seconds / 60} min {Seconds % 60} s";
    }

    /// <summary>One finished box in the dashboard list.</summary>
    public sealed class ProcessedRow
    {
        public int PackJobId { get; set; }
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public string Status { get; set; }
        public DateTime FinishedAt { get; set; }
        public int? DurationSec { get; set; }
        public string MachineId { get; set; }
        public string Operator { get; set; }
        public int? LengthMm { get; set; }
        public int? WidthMm { get; set; }
        public int? HeightMm { get; set; }
        public int? WeightG { get; set; }

        public string FinishedText => FinishedAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");
        public string DurationText => DurationSec.HasValue ? DurationSec.Value + " s" : "";
        public string SizeText => LengthMm > 0 && WidthMm > 0 && HeightMm > 0 ? $"{LengthMm} x {WidthMm} x {HeightMm}" : "";
        public string WeightText => WeightG > 0 ? WeightG + " g" : "";
    }

    /// <summary>
    /// Client names for the screens (db\016_client_names_dev.sql). The packing PC only ever receives a client CODE (a Logiwa number); the web service also sends the client NAME,
    /// which is kept in dbo.ClientName. Screens show the name and still filter by the code. A client with no name yet shows its code. Refresh() runs when the Overview loads;
    /// if script 016 is not installed yet it quietly keeps the codes.
    /// </summary>
    public static class ClientNames
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, string> _display = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // code -> shown text
        private static Dictionary<string, string> _code = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);      // shown text -> code

        public static void Refresh()
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Client_Names", null);
                foreach (DataRow r in dt.Rows)
                {
                    string code = (r["ClientCode"] as string ?? "").Trim(), name = (r["ClientName"] as string ?? "").Trim();
                    if (code.Length > 0 && name.Length > 0) names[code] = name;
                }
            }
            catch (Exception)
            {
                return;   // script 016 not installed (or the database is unreachable): keep what we have, the codes show
            }

            // two clients with the same name stay apart: "Name (code)"
            var display = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names.Values) if (!seen.Add(n)) dup.Add(n);
            foreach (var kv in names) display[kv.Key] = dup.Contains(kv.Value) ? kv.Value + " (" + kv.Key + ")" : kv.Value;
            var reverse = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in display) reverse[kv.Value] = kv.Key;
            lock (Gate) { _display = display; _code = reverse; }
        }

        /// <summary>The name of the client, or the code when no name is known (or the code is empty).</summary>
        public static string Display(string code)
        {
            if (string.IsNullOrEmpty(code)) return code;
            lock (Gate) return _display.TryGetValue(code, out string d) ? d : code;
        }

        /// <summary>Fills a Client drop-down: "All clients" first, then the names. Keeps the chosen client when it is still in the list. Selecting does not fire SelectionChanged handlers.</summary>
        public static void Fill(ComboBox box, IEnumerable<string> shownNames, Action<bool> suppress = null)
        {
            string selected = box.SelectedItem as string;
            var wanted = new List<string> { AllClients };
            wanted.AddRange(shownNames);
            if (box.Items.Cast<object>().Select(o => o.ToString()).SequenceEqual(wanted)) return;
            suppress?.Invoke(true);
            box.Items.Clear();
            foreach (var c in wanted) box.Items.Add(c);
            box.SelectedItem = selected != null && wanted.Contains(selected) ? selected : AllClients;
            suppress?.Invoke(false);
        }

        public const string AllClients = "All clients";

        /// <summary>The client CODE chosen in a drop-down filled by Fill, or null for all clients.</summary>
        public static string Selected(ComboBox box) => box.SelectedIndex > 0 ? CodeOf(box.SelectedItem as string) : null;

        /// <summary>The code behind a shown name (the filter value); a text that is not a known name is already a code.</summary>
        public static string CodeOf(string shown)
        {
            if (string.IsNullOrEmpty(shown)) return shown;
            lock (Gate) return _code.TryGetValue(shown, out string c) ? c : shown;
        }
    }

    /// <summary>The same moment is shown three ways: local time on this PC, UTC, and the time Logiwa recorded (UTC). Blank when unknown (boxes stored before the Logiwa time was kept).</summary>
    public static class TimeText
    {
        public static string Minutes(DateTime? t) => t.HasValue ? t.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
    }

    /// <summary>One job that a scan would accept right now.</summary>
    public sealed class AvailableJob
    {
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public DateTime ReceivedAt { get; set; }
        public DateTime? ReceivedUtc { get; set; }
        public DateTime? LogiwaAt { get; set; }
        public string ReceivedText => ReceivedAt.ToString("dd'/'MM'/'yyyy HH:mm");
        public string ReceivedUtcText => TimeText.Minutes(ReceivedUtc);
        public string LogiwaText => TimeText.Minutes(LogiwaAt);
    }

    /// <summary>One box that did not pack (Failed or Removed), with the reason the machine gave.</summary>
    public sealed class LocalUnsentItem
    {
        public int PackJobId { get; set; }
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public DateTime? CompletedAt { get; set; }
        public int BoxWeightG { get; set; }
        public int LengthMm { get; set; }
        public int WidthMm { get; set; }
        public int HeightMm { get; set; }
        public int Attempts { get; set; }
        public string LastError { get; set; }
        public DateTime? LastAttemptAt { get; set; }
        public DateTime? NextAttemptAt { get; set; }
        public string Key => TrackingNumber + "|" + PackJobId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public string MeasuredText => $"{LengthMm} x {WidthMm} x {HeightMm} mm, {BoxWeightG} g";
        public string Reason => Attempts == 0 || string.IsNullOrWhiteSpace(LastError)
            ? "Waiting to be sent to the web server."
            : "The web server could not be reached or answered with an error (" + LastError.Trim() + "). This PC tries again by itself"
              + (NextAttemptAt.HasValue ? " (next try " + NextAttemptAt.Value.ToString("HH:mm:ss") + ")." : ".");
    }

    public sealed class ErrorCounts
    {
        public int Total { get; set; }
        public int Today { get; set; }
        public int Week { get; set; }
        public int Month { get; set; }
    }

    public sealed class ErrorRow : System.ComponentModel.INotifyPropertyChanged
    {
        public int PackJobId { get; set; }
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public string Status { get; set; }
        /// <summary>Who the problem belongs to: CMC (the machine failed or removed the box) or Logiwa (Logiwa rejected the weight and size).</summary>
        public string ErrorSource { get; set; }
        public bool Cleared { get; set; }
        public string ClearedText => Cleared ? "cleared" : "";
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        private bool _isChecked;
        public bool IsChecked
        {
            get { return _isChecked; }
            set { if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsChecked))); }
        }
        public DateTime EventAt { get; set; }
        public DateTime? ReceivedAt { get; set; }
        public DateTime? ReceivedUtc { get; set; }
        public DateTime? LogiwaAt { get; set; }
        public string ReceivedText => TimeText.Minutes(ReceivedAt);
        public string ReceivedUtcText => TimeText.Minutes(ReceivedUtc);
        public string LogiwaText => TimeText.Minutes(LogiwaAt);
        public string EventCode { get; set; }
        public string Reason { get; set; }
        public string MachineId { get; set; }
        public string Operator { get; set; }
        public int? LengthMm { get; set; }
        public int? WidthMm { get; set; }
        public int? HeightMm { get; set; }
        public int? WeightG { get; set; }
        public bool IsCurrent { get; set; }
        public bool Archived { get; set; }

        public string EventAtText => EventAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");

        /// <summary>"300 x 200 x 100 mm, 3200 g", or empty when the machine measured nothing (a zero size is not a measurement).</summary>
        public string MeasuredText
        {
            get
            {
                bool hasSize = LengthMm > 0 && WidthMm > 0 && HeightMm > 0;
                bool hasWeight = WeightG > 0;
                if (!hasSize && !hasWeight) return "";
                string size = hasSize ? $"{LengthMm} x {WidthMm} x {HeightMm} mm" : "";
                string weight = hasWeight ? $"{WeightG} g" : "";
                return hasSize && hasWeight ? size + ", " + weight : size + weight;
            }
        }
    }

    /// <summary>One step in the history of a job.</summary>
    public sealed class JobEvent
    {
        public DateTime EventAt { get; set; }
        public string EventType { get; set; }
        public string Detail { get; set; }
        public string UserName { get; set; }
        public string MachineId { get; set; }
        public string EventAtText => EventAt.ToString("HH:mm:ss.fff");
        public string DateText => EventAt.ToString("dd'/'MM'/'yyyy");
        public string DateTimeText => EventAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");
    }

    /// <summary>One box in the History tab: what the machine did and what Logiwa says.</summary>
    public sealed class HistoryRow
    {
        public int PackJobId { get; set; }
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public string LocalStatus { get; set; }
        public string MachineResult { get; set; }
        public string LogiwaStatus { get; set; }
        public string LogiwaState { get; set; }
        public string Difference { get; set; }
        public DateTime ReceivedAt { get; set; }
        public DateTime? ReceivedUtc { get; set; }
        public DateTime? LogiwaAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public DateTime? LogiwaCheckedAt { get; set; }
        public int? LengthMm { get; set; }
        public int? WidthMm { get; set; }
        public int? HeightMm { get; set; }
        public int? WeightG { get; set; }
        public string MachineReason { get; set; }
        public string MachineId { get; set; }
        public string Operator { get; set; }
        public bool Archived { get; set; }
        public string ReleasedBy { get; set; }
        public DateTime? ReleasedAt { get; set; }
        public string ReleasedText => ReleasedAt.HasValue ? ReleasedAt.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";

        public bool HasDifference => !string.IsNullOrEmpty(Difference);
        public string ReceivedText => ReceivedAt.ToString("dd'/'MM'/'yyyy HH:mm");
        public string ReceivedUtcText => TimeText.Minutes(ReceivedUtc);
        public string LogiwaText => TimeText.Minutes(LogiwaAt);
        public string CompletedText => CompletedAt.HasValue ? CompletedAt.Value.ToString("dd'/'MM'/'yyyy HH:mm:ss") : "";
        public string MachineText => MachineResult == "NotPacked" ? "Not packed" : MachineResult == "InProgress" ? "In progress" : MachineResult;
        public string MeasuredText
        {
            get
            {
                bool hasSize = LengthMm > 0 && WidthMm > 0 && HeightMm > 0;
                bool hasWeight = WeightG > 0;
                string size = hasSize ? $"{LengthMm} x {WidthMm} x {HeightMm} mm" : "";
                string weight = hasWeight ? $"{WeightG} g" : "";
                return hasSize && hasWeight ? size + ", " + weight : size + weight;
            }
        }
    }

    /// <summary>One order of another Logiwa type (not for the CMC) in the History tab.</summary>
    public sealed class OtherOrderRow
    {
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public string OrderType { get; set; }
        public string WarehouseCode { get; set; }
        public string LogiwaStatus { get; set; }
        public DateTime? FirstSeenLocal { get; set; }
        public DateTime? StatusLocal { get; set; }
        public DateTime? FirstSeenUtc { get; set; }
        public DateTime? StatusUtc { get; set; }
        public string FirstSeenText => FirstSeenLocal.HasValue ? FirstSeenLocal.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string StatusText => StatusLocal.HasValue ? StatusLocal.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string FirstSeenUtcText => TimeText.Minutes(FirstSeenUtc);
        public string StatusUtcText => TimeText.Minutes(StatusUtc);
    }

    /// <summary>One release (Not CMC orders tab, Release Shipment) as listed in History: who moved the order to CMC packing, when, and what the machine did after.</summary>
    public sealed class ReleasedScanRow
    {
        public DateTime? ReleasedAt { get; set; }
        public string ReleasedBy { get; set; }
        public DateTime? ScannedAt { get; set; }
        public string ScannedValue { get; set; }
        public string ScannedBy { get; set; }
        public string MachineId { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => string.IsNullOrEmpty(ClientCode) ? "" : ClientNames.Display(ClientCode);
        public string OrderType { get; set; }
        public string LogiwaStatus { get; set; }
        public string MachineResult { get; set; }
        public DateTime? CompletedAt { get; set; }
        public string ReleasedText => ReleasedAt.HasValue ? ReleasedAt.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string ScannedText => ScannedAt.HasValue ? ScannedAt.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string CompletedText => CompletedAt.HasValue ? CompletedAt.Value.ToString("dd'/'MM'/'yyyy HH:mm:ss") : "";
        public string MachineText => MachineResult == "NotPacked" ? "Not packed yet" : MachineResult == "InProgress" ? "In progress" : MachineResult;
    }

    /// <summary>A list of rows plus how many rows match in all (a page of a bigger list). It is a List, so existing callers need no change.</summary>
    public sealed class PagedList<T> : List<T>
    {
        public int Total { get; set; }
    }

    /// <summary>One refused scan of an order that is not for the CMC (Wrong scans tab).</summary>
    public sealed class WrongScanRow : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        private bool _isChecked;
        /// <summary>Ticked in the Not CMC orders list: Release Shipment acts on the ticked rows.</summary>
        public bool IsChecked
        {
            get { return _isChecked; }
            set { if (_isChecked == value) return; _isChecked = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsChecked))); }
        }
        public int WrongScanId { get; set; }
        public DateTime ScannedAt { get; set; }
        public string ScannedValue { get; set; }
        public string Reason { get; set; }
        public string MachineId { get; set; }
        public string ScannedBy { get; set; }
        public string Status { get; set; }
        public string ReleasedBy { get; set; }
        public DateTime? ReleasedAt { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => string.IsNullOrEmpty(ClientCode) ? "" : ClientNames.Display(ClientCode);
        public string OrderType { get; set; }
        public string LogiwaStatus { get; set; }
        public string ScannedText => ScannedAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");
        public string ReleasedText => ReleasedAt.HasValue ? ReleasedAt.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string ReasonText => Reason == "NotCmc" ? "Not a CMC order" : Reason;
        public bool IsOpen => Status == "Open";
    }

    /// <summary>The totals above the History list.</summary>
    public sealed class HistoryCounts
    {
        public int Total, Completed, Failed, Removed, InProgress, NotPacked;
        public int LogiwaOpen, LogiwaShipped, LogiwaCancelled, LogiwaOnHold, LogiwaUnknown, Differences;
    }

    /// <summary>Reads for the Overview and Errors tabs. Stored procedures only, all in db\004_procs_screens_dev.sql.</summary>
    public static class ScreenData
    {
        /// <summary>The first moment of today, of this week (Monday) and of this month, in local time.</summary>
        public static void PeriodStarts(DateTime now, out DateTime today, out DateTime week, out DateTime month)
        {
            today = now.Date;
            int sinceMonday = ((int)today.DayOfWeek + 6) % 7;   // Monday = 0 ... Sunday = 6
            week = today.AddDays(-sinceMonday);
            month = new DateTime(today.Year, today.Month, 1);
        }

        public static DashboardCounts GetCounts(DateTime now)
        {
            PeriodStarts(now, out var today, out var week, out var month);
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Dashboard_Counts", new Dictionary<string, object>
            {
                { "@TodayStart", today }, { "@WeekStart", week }, { "@MonthStart", month }
            });

            var c = new DashboardCounts();
            if (dt.Rows.Count == 0) return c;
            DataRow r = dt.Rows[0];
            c.ProcessedToday = Int(r, "ProcessedToday");
            c.ProcessedWeek = Int(r, "ProcessedWeek");
            c.ProcessedMonth = Int(r, "ProcessedMonth");
            c.ProblemsToday = Int(r, "ProblemsToday");
            c.ProblemsWeek = Int(r, "ProblemsWeek");
            c.ProblemsMonth = Int(r, "ProblemsMonth");
            c.Available = Int(r, "Available");
            c.NoLabel = Int(r, "NoLabel");
            c.InProgress = Int(r, "InProgress");
            return c;
        }

        /// <summary>Boxes this PC has finished but not yet delivered to the web server (it was down or answered with an error). Empty when script 023 is not installed.</summary>
        public static List<LocalUnsentItem> GetLocalUnsent()
        {
            var list = new List<LocalUnsentItem>();
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Outbox_ListUnsent", null);
            foreach (DataRow r in dt.Rows)
                list.Add(new LocalUnsentItem
                {
                    PackJobId = Convert.ToInt32(r["PackJobID"]),
                    TrackingNumber = Str(r, "TrackingNumber"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    CompletedAt = NullableTime(r, "CompletedAt"),
                    BoxWeightG = r["BoxWeightG"] == DBNull.Value ? 0 : Convert.ToInt32(r["BoxWeightG"]),
                    LengthMm = r["LengthMm"] == DBNull.Value ? 0 : Convert.ToInt32(r["LengthMm"]),
                    WidthMm = r["WidthMm"] == DBNull.Value ? 0 : Convert.ToInt32(r["WidthMm"]),
                    HeightMm = r["HeightMm"] == DBNull.Value ? 0 : Convert.ToInt32(r["HeightMm"]),
                    Attempts = r["PushAttempts"] == DBNull.Value ? 0 : Convert.ToInt32(r["PushAttempts"]),
                    LastError = Str(r, "PushLastError"),
                    LastAttemptAt = NullableTime(r, "PushLastAttemptAt"),
                    NextAttemptAt = NullableTime(r, "PushNextAt")
                });
            return list;
        }

        /// <summary>Makes the given boxes due at the next sync.</summary>
        public static void RetryLocalNow(IEnumerable<int> packJobIds)
        {
            new SQLManager().ExecuteStoredProcedure("dbo.sp_Outbox_RetryNow", new Dictionary<string, object> { { "@Ids", string.Join(",", packJobIds) } });
        }

        /// <summary>Errors not cleared yet (the Errors tile on Overview). Null when script 023 is not installed.</summary>
        public static ErrorCounts GetErrorCounts(DateTime now)
        {
            PeriodStarts(now, out var today, out var week, out var month);
            try
            {
                DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Errors_Counts", new Dictionary<string, object>
                    { { "@TodayStart", today }, { "@WeekStart", week }, { "@MonthStart", month } });
                if (dt.Rows.Count == 0) return new ErrorCounts();
                DataRow r = dt.Rows[0];
                return new ErrorCounts { Total = Int(r, "Total"), Today = Int(r, "Today"), Week = Int(r, "Week"), Month = Int(r, "Month") };
            }
            catch (Exception) { return null; }
        }

        /// <summary>Clears the errors (hides them from the Errors tab and the tile; nothing is deleted).</summary>
        public static int ClearErrors(IEnumerable<int> packJobIds, string user)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Errors_Clear", new Dictionary<string, object>
                { { "@Ids", string.Join(",", packJobIds) }, { "@User", user } });
            foreach (int id in packJobIds) OperatorLog.Record("ClearErrors", packJobId: id, detail: "Cleared in the Errors tab.", user: user);
            return dt.Rows.Count == 0 ? 0 : Int(dt.Rows[0], "Cleared");
        }

        public static List<AvailableJob> GetAvailableJobs(int max)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_AvailableJobs", new Dictionary<string, object> { { "@Max", max } });
            var list = new List<AvailableJob>();
            foreach (DataRow r in dt.Rows)
                list.Add(new AvailableJob
                {
                    TrackingNumber = Str(r, "TrackingNumber"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    ReceivedAt = Convert.ToDateTime(r["ReceivedAt"]),
                    ReceivedUtc = NullableTime(r, "ReceivedUtc"),
                    LogiwaAt = NullableTime(r, "LogiwaAt")
                });
            return list;
        }

        /// <param name="search">Part of a tracking number, job number or order code; empty = all.</param>
        /// <param name="fromDay">First day to include (local), or null.</param>
        /// <param name="toDay">Last day to include (local), or null.</param>
        public static PagedList<ErrorRow> GetErrors(string search, DateTime? fromDay, DateTime? toDay, int max, string client = null, PageArgs page = null, bool showCleared = false)
        {
            var args = new Dictionary<string, object>
            {
                { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
                { "@From", fromDay },
                { "@To", toDay?.Date.AddDays(1) },      // the procedure takes an exclusive end
                { "@Max", max },
                { "@Client", string.IsNullOrWhiteSpace(client) ? null : client },
                { "@ShowCleared", showCleared }
            };
            ApplyPage(args, page);
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_Errors", args);

            var list = new PagedList<ErrorRow> { Total = TotalOf(dt) };
            foreach (DataRow r in dt.Rows)
                list.Add(new ErrorRow
                {
                    PackJobId = Convert.ToInt32(r["PackJobID"]),
                    TrackingNumber = Str(r, "TrackingNumber"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    Status = Str(r, "OrderStatus"),
                    ErrorSource = dt.Columns.Contains("ErrorSource") ? Str(r, "ErrorSource") : "CMC",
                    Cleared = dt.Columns.Contains("Cleared") && r["Cleared"] != DBNull.Value && Convert.ToBoolean(r["Cleared"]),
                    EventAt = Convert.ToDateTime(r["EventAt"]),
                    ReceivedAt = NullableTime(r, "ReceivedAt"),
                    ReceivedUtc = NullableTime(r, "ReceivedUtc"),
                    LogiwaAt = NullableTime(r, "LogiwaAt"),
                    EventCode = Str(r, "EventCode"),
                    Reason = Str(r, "Reason"),
                    MachineId = Str(r, "MachineId"),
                    Operator = Str(r, "Operator"),
                    LengthMm = NullableInt(r, "LengthMm"),
                    WidthMm = NullableInt(r, "WidthMm"),
                    HeightMm = NullableInt(r, "HeightMm"),
                    WeightG = NullableInt(r, "WeightG"),
                    IsCurrent = Convert.ToBoolean(r["IsCurrent"]),
                    Archived = Convert.ToBoolean(r["Archived"])
                });
            return list;
        }

        // ===== Dashboard: speed and throughput (db\005_procs_dashboard_dev.sql) =====

        public static List<string> GetDashboardClients()
        {
            ClientNames.Refresh();
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Dashboard_Clients", null);
            var list = new List<string>();
            foreach (DataRow r in dt.Rows) list.Add(ClientNames.Display(Str(r, "ClientCode")));   // names for the drop-down; the filter turns a name back into its code
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }

        public static DashboardSummary GetSummary(DateTime from, DateTime toExclusive, string search, string client)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Dashboard_Summary", FilterArgs(from, toExclusive, search, client));
            var s = new DashboardSummary();
            if (dt.Rows.Count == 0) return s;
            DataRow r = dt.Rows[0];
            s.Completed = Int(r, "Completed");
            s.Failed = Int(r, "Failed");
            s.Removed = Int(r, "Removed");
            s.AvgSec = r["AvgSec"] == DBNull.Value ? (double?)null : Convert.ToDouble(r["AvgSec"], CultureInfo.InvariantCulture);
            s.MinSec = NullableInt(r, "MinSec");
            s.MaxSec = NullableInt(r, "MaxSec");
            s.FirstAt = r["FirstAt"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["FirstAt"]);
            s.LastAt = r["LastAt"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["LastAt"]);
            s.ActiveHours = Int(r, "ActiveHours");
            s.PeakHour = r["PeakHour"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(r["PeakHour"]);
            s.PeakCount = Int(r, "PeakCount");
            return s;
        }

        /// <param name="hourly">true = one point per hour, false = one per day.</param>
        public static List<SeriesPoint> GetSeries(DateTime from, DateTime toExclusive, bool hourly, string search, string client)
        {
            var args = FilterArgs(from, toExclusive, search, client);
            args["@Bucket"] = hourly ? "H" : "D";
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Dashboard_Series", args);

            var found = new Dictionary<DateTime, SeriesPoint>();
            foreach (DataRow r in dt.Rows)
            {
                var p = new SeriesPoint
                {
                    Start = Convert.ToDateTime(r["BucketStart"]),
                    Completed = Int(r, "Completed"),
                    Problems = Int(r, "Problems"),
                    AvgSec = r["AvgSec"] == DBNull.Value ? (double?)null : Convert.ToDouble(r["AvgSec"], CultureInfo.InvariantCulture)
                };
                found[p.Start] = p;
            }

            // fill the empty hours/days so the chart axis is continuous
            var list = new List<SeriesPoint>();
            DateTime t = hourly ? new DateTime(from.Year, from.Month, from.Day, from.Hour, 0, 0) : from.Date;
            for (; t < toExclusive; t = hourly ? t.AddHours(1) : t.AddDays(1))
                list.Add(found.TryGetValue(t, out var hit) ? hit : new SeriesPoint { Start = t });
            return list;
        }

        public static PagedList<ProcessedRow> GetProcessed(DateTime from, DateTime toExclusive, string search, string client, string status, int max, PageArgs page = null)
        {
            var args = FilterArgs(from, toExclusive, search, client);
            args["@Status"] = string.IsNullOrWhiteSpace(status) ? null : status;
            args["@Max"] = max;
            ApplyPage(args, page);
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_Processed", args);

            var list = new PagedList<ProcessedRow> { Total = TotalOf(dt) };
            foreach (DataRow r in dt.Rows)
                list.Add(new ProcessedRow
                {
                    PackJobId = Convert.ToInt32(r["PackJobID"]),
                    TrackingNumber = Str(r, "TrackingNumber"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    Status = Str(r, "OrderStatus"),
                    FinishedAt = Convert.ToDateTime(r["FinishedAt"]),
                    DurationSec = NullableInt(r, "DurationSec"),
                    MachineId = Str(r, "MachineId"),
                    Operator = Str(r, "Operator"),
                    LengthMm = NullableInt(r, "BoxSizeL"),
                    WidthMm = NullableInt(r, "BoxSizeW"),
                    HeightMm = NullableInt(r, "BoxSizeH"),
                    WeightG = NullableInt(r, "WeightScale")
                });
            return list;
        }

        public static List<OperatorRow> GetOperators(DateTime from, DateTime toExclusive, string search, string client)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Dashboard_Operators", FilterArgs(from, toExclusive, search, client));
            var list = new List<OperatorRow>();
            foreach (DataRow r in dt.Rows)
                list.Add(new OperatorRow
                {
                    Operator = Str(r, "Operator"),
                    Completed = Int(r, "Completed"),
                    Problems = Int(r, "Problems"),
                    AvgSec = r["AvgSec"] == DBNull.Value ? (double?)null : Convert.ToDouble(r["AvgSec"], CultureInfo.InvariantCulture)
                });
            return list;
        }

        /// <param name="minMinutes">Shortest quiet spell that counts as a stop.</param>
        public static List<StopRow> GetStops(DateTime from, DateTime toExclusive, int minMinutes, string search, string client)
        {
            var args = FilterArgs(from, toExclusive, search, client);
            args["@MinMinutes"] = minMinutes;
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Dashboard_Stops", args);
            var list = new List<StopRow>();
            foreach (DataRow r in dt.Rows)
                list.Add(new StopRow
                {
                    StoppedAt = Convert.ToDateTime(r["StoppedAt"]),
                    ResumedAt = Convert.ToDateTime(r["ResumedAt"]),
                    Seconds = Convert.ToInt32(r["Seconds"], CultureInfo.InvariantCulture)
                });
            return list;
        }

        private static Dictionary<string, object> FilterArgs(DateTime from, DateTime toExclusive, string search, string client) =>
            new Dictionary<string, object>
            {
                { "@From", from },
                { "@To", toExclusive },
                { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
                { "@Client", string.IsNullOrWhiteSpace(client) ? null : client }
            };

        /// <param name="machineResult">Completed, Failed, Removed, InProgress or NotPacked; null = all.</param>
        /// <param name="logiwaState">Open, Shipped, Cancelled, OnHold or Unknown; null = all.</param>
        public static PagedList<HistoryRow> GetHistory(string search, DateTime? fromDay, DateTime? toDay, string machineResult, string logiwaState, bool differencesOnly, int max, string client = null, PageArgs page = null)
        {
            ClientNames.Refresh();
            var args = new Dictionary<string, object>
            {
                { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
                { "@From", fromDay?.Date },
                { "@To", toDay?.Date.AddDays(1) },      // exclusive end
                { "@MachineResult", machineResult },
                { "@LogiwaState", logiwaState },
                { "@DiffOnly", differencesOnly },
                { "@Max", max },
                { "@Client", string.IsNullOrWhiteSpace(client) ? null : client }
            };
            ApplyPage(args, page);
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_History", args);

            var list = new PagedList<HistoryRow> { Total = TotalOf(dt) };
            foreach (DataRow r in dt.Rows)
                list.Add(new HistoryRow
                {
                    PackJobId = Convert.ToInt32(r["PackJobID"]),
                    TrackingNumber = Str(r, "TrackingNumber"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    LocalStatus = Str(r, "LocalStatus"),
                    MachineResult = Str(r, "MachineResult"),
                    LogiwaStatus = Str(r, "LogiwaStatus"),
                    LogiwaState = Str(r, "LogiwaState"),
                    Difference = Str(r, "Difference"),
                    ReceivedAt = Convert.ToDateTime(r["ReceivedAt"]),
                    ReceivedUtc = NullableTime(r, "ReceivedUtc"),
                    LogiwaAt = NullableTime(r, "LogiwaAt"),
                    CompletedAt = NullableTime(r, "CompletedAt"),
                    LogiwaCheckedAt = NullableTime(r, "LogiwaCheckedAt"),
                    LengthMm = NullableInt(r, "LengthMm"),
                    WidthMm = NullableInt(r, "WidthMm"),
                    HeightMm = NullableInt(r, "HeightMm"),
                    WeightG = NullableInt(r, "WeightG"),
                    MachineReason = Str(r, "MachineReason"),
                    MachineId = Str(r, "MachineId"),
                    Operator = Str(r, "Operator"),
                    Archived = Convert.ToBoolean(r["Archived"]),
                    ReleasedBy = Str(r, "ReleasedBy"),
                    ReleasedAt = NullableTime(r, "ReleasedAt")
                });
            return list;
        }

        /// <summary>History tab, "Released from Not CMC": every order an operator moved from manual packing to CMC packing (permanent record).</summary>
        public static PagedList<ReleasedScanRow> GetReleasedScans(string search, DateTime? fromDay, DateTime? toDay, int max, string client = null, PageArgs page = null)
        {
            ClientNames.Refresh();
            var args = new Dictionary<string, object>
            {
                { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
                { "@From", fromDay?.Date },
                { "@To", toDay?.Date.AddDays(1) },
                { "@Max", max },
                { "@Client", string.IsNullOrWhiteSpace(client) ? null : client }
            };
            ApplyPage(args, page);
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_ReleasedScans", args);
            var list = new PagedList<ReleasedScanRow> { Total = TotalOf(dt) };
            foreach (DataRow r in dt.Rows)
                list.Add(new ReleasedScanRow
                {
                    ReleasedAt = NullableTime(r, "ReleasedAt"),
                    ReleasedBy = Str(r, "ReleasedBy"),
                    ScannedAt = NullableTime(r, "ScannedAt"),
                    ScannedValue = Str(r, "ScannedValue"),
                    ScannedBy = Str(r, "ScannedBy"),
                    MachineId = Str(r, "MachineId"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    OrderType = Str(r, "OrderType"),
                    LogiwaStatus = Str(r, "LogiwaStatus"),
                    MachineResult = Str(r, "MachineResult"),
                    CompletedAt = NullableTime(r, "CompletedAt")
                });
            return list;
        }

        /// <summary>Wrong scans tab: refused scans of orders that are not for the CMC. status: Open, Released or null = both.</summary>
        public static List<WrongScanRow> GetWrongScans(string status, DateTime? fromDay, DateTime? toDay, int max)
        {
            ClientNames.Refresh();
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_WrongScan_List", new Dictionary<string, object>
            {
                { "@Status", status },
                { "@From", fromDay?.Date },
                { "@To", toDay?.Date.AddDays(1) },
                { "@Max", max }
            });
            var list = new List<WrongScanRow>();
            foreach (DataRow r in dt.Rows)
                list.Add(new WrongScanRow
                {
                    WrongScanId = Convert.ToInt32(r["WrongScanID"]),
                    ScannedAt = Convert.ToDateTime(r["ScannedAt"]),
                    ScannedValue = Str(r, "ScannedValue"),
                    Reason = Str(r, "Reason"),
                    MachineId = Str(r, "MachineId"),
                    ScannedBy = Str(r, "ScannedBy"),
                    Status = Str(r, "Status"),
                    ReleasedBy = Str(r, "ReleasedBy"),
                    ReleasedAt = NullableTime(r, "ReleasedAt"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    OrderType = Str(r, "OrderType"),
                    LogiwaStatus = Str(r, "LogiwaStatus")
                });
            return list;
        }

        /// <summary>Any operator may release. Releases every open row of the same scanned value; returns how many rows were released.</summary>
        public static int ReleaseWrongScan(int wrongScanId, string user)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_WrongScan_Release", new Dictionary<string, object>
            {
                { "@WrongScanID", wrongScanId },
                { "@User", user }
            });
            return dt.Rows.Count == 0 ? 0 : Convert.ToInt32(dt.Rows[0]["Released"]);
        }

        /// <summary>History tab, "Other orders": orders of another Logiwa type that the web service recorded (never packed here).</summary>
        public static PagedList<OtherOrderRow> GetOtherOrders(string search, DateTime? fromDay, DateTime? toDay, int max, string client = null, PageArgs page = null)
        {
            ClientNames.Refresh();
            var args = new Dictionary<string, object>
            {
                { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
                { "@From", fromDay?.Date },
                { "@To", toDay?.Date.AddDays(1) },      // exclusive end
                { "@Max", max },
                { "@Client", string.IsNullOrWhiteSpace(client) ? null : client }
            };
            ApplyPage(args, page);
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_OtherOrders", args);

            var list = new PagedList<OtherOrderRow> { Total = TotalOf(dt) };
            foreach (DataRow r in dt.Rows)
                list.Add(new OtherOrderRow
                {
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    OrderType = Str(r, "OrderType"),
                    WarehouseCode = Str(r, "WarehouseCode"),
                    LogiwaStatus = Str(r, "LogiwaStatus"),
                    FirstSeenLocal = NullableTime(r, "FirstSeenLocal"),
                    StatusLocal = NullableTime(r, "StatusLocal"),
                    FirstSeenUtc = NullableTime(r, "FirstSeenUtc"),
                    StatusUtc = NullableTime(r, "StatusUtc")
                });
            return list;
        }

        public static HistoryCounts GetHistoryCounts(string search, DateTime? fromDay, DateTime? toDay, string client = null)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_History_Counts", new Dictionary<string, object>
            {
                { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
                { "@From", fromDay?.Date },
                { "@To", toDay?.Date.AddDays(1) },
                { "@Client", string.IsNullOrWhiteSpace(client) ? null : client }
            });
            var c = new HistoryCounts();
            if (dt.Rows.Count == 0) return c;
            DataRow r = dt.Rows[0];
            c.Total = Int(r, "Total"); c.Completed = Int(r, "Completed"); c.Failed = Int(r, "Failed"); c.Removed = Int(r, "Removed");
            c.InProgress = Int(r, "InProgress"); c.NotPacked = Int(r, "NotPacked");
            c.LogiwaOpen = Int(r, "LogiwaOpen"); c.LogiwaShipped = Int(r, "LogiwaShipped"); c.LogiwaCancelled = Int(r, "LogiwaCancelled");
            c.LogiwaOnHold = Int(r, "LogiwaOnHold"); c.LogiwaUnknown = Int(r, "LogiwaUnknown"); c.Differences = Int(r, "Differences");
            return c;
        }

        public static List<JobEvent> GetJobEvents(int packJobId)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_PackJobEvents", new Dictionary<string, object> { { "@PackJobID", packJobId } });
            var list = new List<JobEvent>();
            foreach (DataRow r in dt.Rows)
                list.Add(new JobEvent
                {
                    EventAt = Convert.ToDateTime(r["EventAt"]),
                    EventType = Str(r, "EventType"),
                    Detail = Str(r, "Detail"),
                    UserName = Str(r, "UserName"),
                    MachineId = Str(r, "MachineId")
                });
            return list;
        }

        // ---- End of day tab: boxes the operator chose to ignore (db\015_ignored_results_dev.sql) ----

        /// <summary>The boxes marked as ignored, as "trackingNumber|packJobId".</summary>
        public static HashSet<string> GetIgnoredKeys()
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Ignored_List", new Dictionary<string, object>());
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (DataRow r in dt.Rows)
                set.Add(IgnoreKey(Str(r, "TrackingNumber"), Int(r, "PackJobID")));
            return set;
        }

        public static string IgnoreKey(string trackingNumber, int packJobId) => trackingNumber + "|" + packJobId.ToString(CultureInfo.InvariantCulture);

        private static string IgnoreJson(IEnumerable<KeyValuePair<string, int>> items)
        {
            var arr = new List<object>();
            foreach (var kv in items) arr.Add(new { t = kv.Key, p = kv.Value });
            return Newtonsoft.Json.JsonConvert.SerializeObject(arr);
        }

        public static void AddIgnored(IEnumerable<KeyValuePair<string, int>> items, string user)
        {
            var list = items.ToList();
            new SQLManager().ExecuteStoredProcedure("dbo.sp_Ignored_Add", new Dictionary<string, object> { { "@Items", IgnoreJson(list) }, { "@User", user } });
            RecordIgnoreChange("Ignore", list, user);
        }

        public static void RemoveIgnored(IEnumerable<KeyValuePair<string, int>> items)
        {
            var list = items.ToList();
            new SQLManager().ExecuteStoredProcedure("dbo.sp_Ignored_Remove", new Dictionary<string, object> { { "@Items", IgnoreJson(list) } });
            RecordIgnoreChange("PutBack", list, null);
        }

        /// <summary>The End of day key is a tracking number, or ORDER:code / FINISH:code for an order line: the history gets the right one.</summary>
        private static void RecordIgnoreChange(string type, List<KeyValuePair<string, int>> items, string user)
        {
            foreach (var kv in items)
            {
                string key = kv.Key ?? "";
                if (key.StartsWith("ORDER:", StringComparison.Ordinal) || key.StartsWith("FINISH:", StringComparison.Ordinal))
                {
                    bool finish = key.StartsWith("FINISH:", StringComparison.Ordinal);
                    OperatorLog.Record(type, orderCode: key.Substring(key.IndexOf(':') + 1), detail: finish ? "Order waiting to be marked finished in Logiwa." : "Order the web server could not fetch.", user: user);
                }
                else
                    OperatorLog.Record(type, trackingNumber: key, packJobId: kv.Value > 0 ? kv.Value : (int?)null, user: user);
            }
        }

        /// <summary>The client names for the drop-downs of Errors, History and End of day: every client with a box on this PC.</summary>
        public static List<string> GetClientChoices()
        {
            ClientNames.Refresh();
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Client_List", null);
            var list = new List<string>();
            foreach (DataRow r in dt.Rows) list.Add(ClientNames.Display(Str(r, "ClientCode")));
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }

        /// <summary>Sets ClientCode on the End of day items from this PC's boxes (matched by order code). An order this PC has never seen keeps an empty client.</summary>
        public static void AttachClients(IEnumerable<UnsentResultItem> boxes, IEnumerable<UnmarkedOrderItem> orders)
        {
            var codes = boxes.Select(b => b.OrderCode).Concat(orders.Select(o => o.OrderCode)).Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.Ordinal).ToList();
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < codes.Count; i += 500)   // pages, so the JSON stays small
            {
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(codes.Skip(i).Take(500));
                DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Client_ByOrder", new Dictionary<string, object> { { "@Orders", json } });
                foreach (DataRow r in dt.Rows) map[Str(r, "OrderCode")] = Str(r, "ClientCode");
            }
            foreach (var b in boxes) b.ClientCode = b.OrderCode != null && map.TryGetValue(b.OrderCode, out string c1) ? c1 : "";
            foreach (var o in orders) o.ClientCode = o.OrderCode != null && map.TryGetValue(o.OrderCode, out string c2) ? c2 : "";
        }

        private static DateTime? NullableTime(DataRow r, string col) => r.Table.Columns.Contains(col) && r[col] != DBNull.Value ? Convert.ToDateTime(r[col]) : (DateTime?)null;
        /// <summary>Adds the paging arguments of a list procedure: first row, page size and the sort key (the whole list is sorted by the database).</summary>
        private static void ApplyPage(Dictionary<string, object> args, PageArgs page)
        {
            if (page == null) return;
            args["@Max"] = page.Size;
            args["@Offset"] = page.Offset;
            args["@SortBy"] = string.IsNullOrEmpty(page.SortBy) ? null : page.SortBy;
            args["@Desc"] = page.Desc;
        }

        /// <summary>How many rows match the filters (TotalRows of the first row), or the number of rows when the column is missing (script 021 not run yet).</summary>
        private static int TotalOf(DataTable dt)
        {
            if (dt.Rows.Count == 0) return 0;
            if (!dt.Columns.Contains("TotalRows") || dt.Rows[0]["TotalRows"] == DBNull.Value) return dt.Rows.Count;
            return Convert.ToInt32(dt.Rows[0]["TotalRows"]);
        }

        private static string Str(DataRow r, string col) => !r.Table.Columns.Contains(col) || r[col] == DBNull.Value ? "" : r[col].ToString();
        private static int Int(DataRow r, string col) => r[col] == DBNull.Value ? 0 : Convert.ToInt32(r[col], CultureInfo.InvariantCulture);
        private static int? NullableInt(DataRow r, string col) => r[col] == DBNull.Value ? (int?)null : Convert.ToInt32(r[col], CultureInfo.InvariantCulture);
    }
}
