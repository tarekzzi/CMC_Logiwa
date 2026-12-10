using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using CMC_Logiwa.Models;

namespace CMC_Logiwa.Services
{
    /// <summary>One action a person took on this PC (table dbo.OperatorAction, script 024).</summary>
    public sealed class OperatorActionItem
    {
        public long ActionId { get; set; }
        public DateTime AtUtc { get; set; }
        public string User { get; set; }
        public string Machine { get; set; }
        /// <summary>Ignore, PutBack, ClearErrors, ReleaseShipment, Reset, Reject, PushAgain.</summary>
        public string Type { get; set; }
        public string OrderCode { get; set; }
        public string TrackingNumber { get; set; }
        public int? PackJobId { get; set; }
        public string Detail { get; set; }
        /// <summary>True when the web server's central history has it.</summary>
        public bool Sent { get; set; }

        public DateTime AtLocal => DateTime.SpecifyKind(AtUtc, DateTimeKind.Utc).ToLocalTime();

        public string Text
        {
            get
            {
                switch (Type)
                {
                    case "Ignore": return "Ignored in End of day" + Suffix();
                    case "PutBack": return "Put back in End of day" + Suffix();
                    case "ClearErrors": return "Cleared this error" + Suffix();
                    case "ReleaseShipment": return "Released this shipment to CMC packing" + Suffix();
                    case "Reset": return "Reset this box" + Suffix();
                    case "Reject": return "Rejected this duplicate scan" + Suffix();
                    case "PushAgain": return "Pressed Push everything again" + Suffix();
                    default: return Type + Suffix();
                }
            }
        }

        private string Suffix() => string.IsNullOrWhiteSpace(Detail) ? "." : ": " + Detail;
    }

    /// <summary>
    /// The record of what operators did on this PC. Recording never breaks the action itself: if the table is missing (script 024 not run)
    /// or the database is busy the line is simply not written. Each line is also sent to the web server's central history
    /// (see OrderSyncService), and shown in the "History of this order" panel even while the web server is down.
    /// </summary>
    public static class OperatorLog
    {
        public static void Record(string type, string orderCode = null, string trackingNumber = null, int? packJobId = null, string detail = null, string user = null)
        {
            try
            {
                new SQLManager().ExecuteStoredProcedure("dbo.sp_OpAction_Add", new Dictionary<string, object>
                {
                    { "@Type", type },
                    { "@User", Clip(user ?? SessionVariables.UserName, 100) },
                    { "@MachineId", Clip(MachineSettingsStore.CurrentMachineId, 20) },
                    { "@OrderCode", Clip(orderCode, 100) },
                    { "@TrackingNumber", Clip(trackingNumber, 100) },
                    { "@PackJobID", packJobId.HasValue ? (object)packJobId.Value : DBNull.Value },
                    { "@Detail", Clip(detail, 400) }
                });
            }
            catch (Exception) { /* the action itself already happened; only its note is missing */ }
        }

        public static List<OperatorActionItem> GetUnsent(int max) => Read(new SQLManager().ExecuteStoredProcedure("dbo.sp_OpAction_GetUnsent",
            new Dictionary<string, object> { { "@Max", max } }));

        public static void MarkSent(IEnumerable<long> ids)
        {
            string list = string.Join(",", ids);
            if (list.Length > 0) new SQLManager().ExecuteStoredProcedure("dbo.sp_OpAction_MarkSent", new Dictionary<string, object> { { "@Ids", list } });
        }

        public static void MarkFailed(IEnumerable<long> ids, string error)
        {
            string list = string.Join(",", ids);
            if (list.Length > 0)
                new SQLManager().ExecuteStoredProcedure("dbo.sp_OpAction_MarkFailed", new Dictionary<string, object> { { "@Ids", list }, { "@Error", Clip(error, 400) } });
        }

        /// <summary>The actions for an order (all its boxes) or a box, newest first. Empty when the table does not exist yet.</summary>
        public static List<OperatorActionItem> ForOrder(string orderCode, string trackingNumber)
        {
            try
            {
                return Read(new SQLManager().ExecuteStoredProcedure("dbo.sp_OpAction_ForOrder", new Dictionary<string, object>
                {
                    { "@OrderCode", string.IsNullOrWhiteSpace(orderCode) ? (object)DBNull.Value : orderCode },
                    { "@TrackingNumber", string.IsNullOrWhiteSpace(trackingNumber) ? (object)DBNull.Value : trackingNumber }
                }));
            }
            catch (Exception) { return new List<OperatorActionItem>(); }
        }

        private static List<OperatorActionItem> Read(DataTable dt)
        {
            var list = new List<OperatorActionItem>();
            foreach (DataRow r in dt.Rows)
                list.Add(new OperatorActionItem
                {
                    ActionId = Convert.ToInt64(r["ActionID"]),
                    AtUtc = Convert.ToDateTime(r["ActionAtUtc"]),
                    User = Text(r, "UserName"),
                    Machine = Text(r, "MachineId"),
                    Type = Text(r, "ActionType"),
                    OrderCode = Text(r, "OrderCode"),
                    TrackingNumber = Text(r, "TrackingNumber"),
                    PackJobId = r["PackJobID"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["PackJobID"]),
                    Detail = Text(r, "Detail"),
                    Sent = r.Table.Columns.Contains("Sent") && Convert.ToInt32(r["Sent"]) == 1
                });
            return list;
        }

        private static string Text(DataRow r, string col) => r.Table.Columns.Contains(col) && r[col] != DBNull.Value ? r[col].ToString() : null;

        private static object Clip(string s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return DBNull.Value;
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
