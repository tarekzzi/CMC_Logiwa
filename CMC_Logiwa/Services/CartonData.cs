using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;

namespace CMC_Logiwa.Services
{
    /// <summary>Totals of the carton (cardboard) report for the chosen filters. Area in mm2 and weight in g, as the CMC reports them.</summary>
    public sealed class CartonSummary
    {
        public int Boxes { get; set; }
        public int WithArea { get; set; }          // boxes where the CMC reported an area (the totals and averages use only these)
        public long TotalAreaMm2 { get; set; }
        public double? AvgAreaMm2 { get; set; }
        public long TotalCartonG { get; set; }
        public double? AvgCartonG { get; set; }
        public double? AvgL { get; set; }          // average box size (mm) of the boxes that reported one
        public double? AvgW { get; set; }
        public double? AvgH { get; set; }

        public double TotalAreaCm2 => TotalAreaMm2 / 100.0;
        public string AvgSizeText => AvgL.HasValue && AvgW.HasValue && AvgH.HasValue ? $"{AvgL.Value:N0} x {AvgW.Value:N0} x {AvgH.Value:N0} mm" : "";
        public double TotalAreaM2 => TotalAreaMm2 / 1000000.0;
        public double TotalCartonKg => TotalCartonG / 1000.0;
    }

    /// <summary>One client's line of the carton report.</summary>
    public sealed class CartonClientRow
    {
        public string ClientCode { get; set; }
        public string ClientDisplay => string.IsNullOrEmpty(ClientCode) ? "(no client)" : ClientNames.Display(ClientCode);
        public int Boxes { get; set; }
        public int WithArea { get; set; }
        public long TotalAreaMm2 { get; set; }
        public double? AvgAreaMm2 { get; set; }
        public long TotalCartonG { get; set; }
        public double? AvgCartonG { get; set; }
        public double? AvgL { get; set; }
        public double? AvgW { get; set; }
        public double? AvgH { get; set; }

        public string AvgSizeText => AvgL.HasValue && AvgW.HasValue && AvgH.HasValue ? $"{AvgL.Value:N0} x {AvgW.Value:N0} x {AvgH.Value:N0}" : "";
        public string TotalAreaText => (TotalAreaMm2 / 100.0).ToString("N0", CultureInfo.CurrentCulture) + " cm²";
        public string AvgAreaText => AvgAreaMm2.HasValue ? (AvgAreaMm2.Value / 100.0).ToString("N0", CultureInfo.CurrentCulture) + " cm²" : "";
        public string TotalCartonText => (TotalCartonG / 1000.0).ToString("N2", CultureInfo.CurrentCulture) + " kg";
        public string AvgCartonText => AvgCartonG.HasValue ? AvgCartonG.Value.ToString("N0", CultureInfo.CurrentCulture) + " g" : "";
        public string NoAreaText => Boxes > WithArea ? (Boxes - WithArea).ToString("N0", CultureInfo.CurrentCulture) : "";
    }

    /// <summary>One box of the carton report.</summary>
    public sealed class CartonRow
    {
        public int PackJobId { get; set; }
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => string.IsNullOrEmpty(ClientCode) ? "" : ClientNames.Display(ClientCode);
        public string Status { get; set; }
        public DateTime FinishedAt { get; set; }
        public int? LengthMm { get; set; }
        public int? WidthMm { get; set; }
        public int? HeightMm { get; set; }
        public int? AreaMm2 { get; set; }
        public int? CartonG { get; set; }
        public int? WeightG { get; set; }
        public string MachineId { get; set; }
        public string Operator { get; set; }
        public bool Archived { get; set; }

        public string FinishedText => FinishedAt.ToString("dd'/'MM'/'yyyy HH:mm:ss");
        public string SizeText => LengthMm > 0 && WidthMm > 0 && HeightMm > 0 ? $"{LengthMm} x {WidthMm} x {HeightMm}" : "";
        public string AreaText => AreaMm2.HasValue ? (AreaMm2.Value / 100.0).ToString("N0", CultureInfo.CurrentCulture) + " cm²" : "";
        public string CartonText => CartonG.HasValue ? CartonG.Value.ToString("N0", CultureInfo.CurrentCulture) + " g" : "";
        public string WeightText => WeightG > 0 ? WeightG.Value.ToString("N0", CultureInfo.CurrentCulture) + " g" : "";
    }

    /// <summary>Carton (cardboard) report: db\022_carton_report_dev.sql.</summary>
    public static class CartonData
    {
        private static Dictionary<string, object> Args(DateTime from, DateTime toExclusive, string search, string client, string status) => new Dictionary<string, object>
        {
            { "@From", from },
            { "@To", toExclusive },
            { "@Search", string.IsNullOrWhiteSpace(search) ? null : search.Trim() },
            { "@Client", string.IsNullOrWhiteSpace(client) ? null : client },
            { "@Status", string.IsNullOrWhiteSpace(status) ? null : status }
        };

        public static CartonSummary GetSummary(DateTime from, DateTime toExclusive, string search, string client, string status)
        {
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Carton_Summary", Args(from, toExclusive, search, client, status));
            var s = new CartonSummary();
            if (dt.Rows.Count == 0) return s;
            DataRow r = dt.Rows[0];
            s.Boxes = Int(r, "Boxes");
            s.WithArea = Int(r, "WithArea");
            s.TotalAreaMm2 = Long(r, "TotalAreaMm2");
            s.AvgAreaMm2 = Dbl(r, "AvgAreaMm2");
            s.TotalCartonG = Long(r, "TotalCartonG");
            s.AvgCartonG = Dbl(r, "AvgCartonG");
            s.AvgL = Dbl(r, "AvgL");
            s.AvgW = Dbl(r, "AvgW");
            s.AvgH = Dbl(r, "AvgH");
            return s;
        }

        public static List<CartonClientRow> GetByClient(DateTime from, DateTime toExclusive, string search, string client, string status, string sortBy, bool desc)
        {
            var args = Args(from, toExclusive, search, client, status);
            args["@SortBy"] = string.IsNullOrEmpty(sortBy) ? null : sortBy;
            args["@Desc"] = desc;
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Carton_ByClient", args);
            var list = new List<CartonClientRow>();
            foreach (DataRow r in dt.Rows)
                list.Add(new CartonClientRow
                {
                    ClientCode = Str(r, "ClientCode"),
                    Boxes = Int(r, "Boxes"),
                    WithArea = Int(r, "WithArea"),
                    TotalAreaMm2 = Long(r, "TotalAreaMm2"),
                    AvgAreaMm2 = Dbl(r, "AvgAreaMm2"),
                    TotalCartonG = Long(r, "TotalCartonG"),
                    AvgCartonG = Dbl(r, "AvgCartonG"),
                    AvgL = Dbl(r, "AvgL"),
                    AvgW = Dbl(r, "AvgW"),
                    AvgH = Dbl(r, "AvgH")
                });
            return list;
        }

        /// <summary>One page of boxes (page = null: the first max rows, newest first; used by the CSV export).</summary>
        public static PagedList<CartonRow> GetBoxes(DateTime from, DateTime toExclusive, string search, string client, string status, int max, PageArgs page = null)
        {
            var args = Args(from, toExclusive, search, client, status);
            args["@Max"] = page?.Size ?? max;
            args["@Offset"] = page?.Offset ?? 0;
            args["@SortBy"] = string.IsNullOrEmpty(page?.SortBy) ? null : page.SortBy;
            args["@Desc"] = page?.Desc ?? false;
            DataTable dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_List_Cartons", args);

            var list = new PagedList<CartonRow>();
            if (dt.Rows.Count > 0)
                list.Total = dt.Columns.Contains("TotalRows") ? Convert.ToInt32(dt.Rows[0]["TotalRows"]) : dt.Rows.Count;
            foreach (DataRow r in dt.Rows)
                list.Add(new CartonRow
                {
                    PackJobId = Int(r, "PackJobID"),
                    TrackingNumber = Str(r, "TrackingNumber"),
                    OrderCode = Str(r, "OrderCode"),
                    ClientCode = Str(r, "ClientCode"),
                    Status = Str(r, "OrderStatus"),
                    FinishedAt = Convert.ToDateTime(r["FinishedAt"]),
                    LengthMm = NInt(r, "BoxSizeL"),
                    WidthMm = NInt(r, "BoxSizeW"),
                    HeightMm = NInt(r, "BoxSizeH"),
                    AreaMm2 = NInt(r, "BoxArea"),
                    CartonG = NInt(r, "WeightCarton"),
                    WeightG = NInt(r, "WeightScale"),
                    MachineId = Str(r, "MachineId"),
                    Operator = Str(r, "Operator"),
                    Archived = Convert.ToBoolean(r["Archived"])
                });
            return list;
        }

        private static string Str(DataRow r, string c) => r[c] == DBNull.Value ? "" : r[c].ToString();
        private static int Int(DataRow r, string c) => r[c] == DBNull.Value ? 0 : Convert.ToInt32(r[c]);
        private static long Long(DataRow r, string c) => r[c] == DBNull.Value ? 0 : Convert.ToInt64(r[c]);
        private static int? NInt(DataRow r, string c) => r[c] == DBNull.Value ? (int?)null : Convert.ToInt32(r[c]);
        private static double? Dbl(DataRow r, string c) => r[c] == DBNull.Value ? (double?)null : Convert.ToDouble(r[c], CultureInfo.InvariantCulture);
    }
}
