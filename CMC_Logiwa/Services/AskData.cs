using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CMC_Logiwa.Services
{
    /// <summary>
    /// The statement check of the Ask tab. The web VM checks the AI's SELECT and this PC checks it AGAIN before running it (never trust one layer).
    /// Same rules as the web VM: one SELECT/WITH, no comments, no variables, nothing that writes or reads outside the approved ai views.
    /// The third layer is the database: the Ask login can read schema ai only.
    /// </summary>
    public static class AskSqlGuard
    {
        public const int MaxLength = 4000;

        private static readonly HashSet<string> Forbidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "INSERT", "UPDATE", "DELETE", "MERGE", "DROP", "ALTER", "CREATE", "TRUNCATE", "EXEC", "EXECUTE", "INTO", "GRANT", "REVOKE", "DENY",
            "DECLARE", "SET", "USE", "GO", "WAITFOR", "BACKUP", "RESTORE", "DBCC", "SHUTDOWN", "RECONFIGURE", "KILL", "OPTION", "OUTPUT",
            "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "OPENXML", "BULK", "PIVOT", "UNPIVOT", "CURSOR", "PRINT", "RAISERROR", "THROW",
            "DBO", "SYS", "INFORMATION_SCHEMA", "MASTER", "TEMPDB", "MSDB", "MODEL"
        };

        private static readonly Regex WordRegex = new Regex(@"[A-Za-z_][A-Za-z0-9_$#]*", RegexOptions.Compiled);
        private static readonly Regex SourceRegex = new Regex(@"\b(?:FROM|JOIN)\s+(?:([A-Za-z_]\w*)\s*\.\s*([A-Za-z_]\w*)|(\()|([A-Za-z_]\w*))", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CteRegex = new Regex(@"(?:\bWITH|,)\s+([A-Za-z_]\w*)\s+AS\s*\(", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CommaJoinRegex = new Regex(@"\bFROM\s+[A-Za-z_]\w*\s*\.\s*[A-Za-z_]\w*(?:\s+(?:AS\s+)?[A-Za-z_]\w*)?\s*,", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>Null when acceptable, otherwise the reason it was refused.</summary>
        public static string Check(string sql, IEnumerable<string> allowedViews)
        {
            if (string.IsNullOrWhiteSpace(sql)) return "No statement was returned.";
            string text = sql.Trim();
            if (text.EndsWith(";")) text = text.Substring(0, text.Length - 1).TrimEnd();
            if (text.Length > MaxLength) return "The statement is too long.";
            if (text.Contains(";")) return "Only one statement is allowed.";
            if (text.Contains("--") || text.Contains("/*") || text.Contains("*/")) return "Comments are not allowed.";
            if (text.IndexOfAny(new[] { '@', '[', ']', '"', '`', '\0' }) >= 0) return "Variables, bracket quoting and double quotes are not allowed.";

            string bare = StripLiterals(text, out bool quotesOk);
            if (!quotesOk) return "A text value is not closed.";

            var words = WordRegex.Matches(bare).Cast<Match>().Select(m => m.Value).ToList();
            if (words.Count == 0) return "No statement was returned.";
            if (!words[0].Equals("SELECT", StringComparison.OrdinalIgnoreCase) && !words[0].Equals("WITH", StringComparison.OrdinalIgnoreCase))
                return "Only a SELECT is allowed.";
            foreach (string w in words)
            {
                if (Forbidden.Contains(w)) return "'" + w + "' is not allowed.";
                if (w.StartsWith("xp_", StringComparison.OrdinalIgnoreCase) || w.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)
                    || w.StartsWith("fn_", StringComparison.OrdinalIgnoreCase)) return "'" + w + "' is not allowed.";
            }
            if (bare.IndexOf("FOR XML", StringComparison.OrdinalIgnoreCase) >= 0 || bare.IndexOf("FOR JSON", StringComparison.OrdinalIgnoreCase) >= 0)
                return "FOR XML / FOR JSON is not allowed.";

            var allowed = new HashSet<string>(allowedViews, StringComparer.OrdinalIgnoreCase);
            var cte = new HashSet<string>(CteRegex.Matches(bare).Cast<Match>().Select(m => m.Groups[1].Value), StringComparer.OrdinalIgnoreCase);
            int sources = 0;
            foreach (Match m in SourceRegex.Matches(bare))
            {
                sources++;
                if (m.Groups[1].Success)
                {
                    if (!m.Groups[1].Value.Equals("ai", StringComparison.OrdinalIgnoreCase) || !allowed.Contains(m.Groups[2].Value))
                        return "'" + m.Groups[1].Value + "." + m.Groups[2].Value + "' is not an approved view.";
                }
                else if (m.Groups[4].Success)
                {
                    if (!cte.Contains(m.Groups[4].Value)) return "'" + m.Groups[4].Value + "' is not an approved view.";
                }
                else if (!m.Groups[3].Success) return "Every FROM / JOIN must name an approved ai view or be a sub-select.";
            }
            int keywords = words.Count(w => w.Equals("FROM", StringComparison.OrdinalIgnoreCase) || w.Equals("JOIN", StringComparison.OrdinalIgnoreCase));
            if (keywords != sources || sources == 0) return "The statement must read from an approved ai view.";
            if (CommaJoinRegex.IsMatch(bare)) return "Comma joins are not allowed: use JOIN.";
            return null;
        }

        private static string StripLiterals(string s, out bool ok)
        {
            var sb = new StringBuilder(s.Length);
            int i = 0;
            ok = true;
            while (i < s.Length)
            {
                if (s[i] != '\'') { sb.Append(s[i++]); continue; }
                i++;
                bool closed = false;
                while (i < s.Length)
                {
                    if (s[i] == '\'')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '\'') { i += 2; continue; }
                        closed = true; i++; break;
                    }
                    i++;
                }
                if (!closed) { ok = false; return sb.ToString(); }
                sb.Append("''");
            }
            return sb.ToString();
        }
    }

    /// <summary>The rows of one answer. TooMany = more rows exist than were read (the limit).</summary>
    public sealed class AskTable
    {
        public DataTable Table { get; set; }
        public bool TooMany { get; set; }
        public int Limit { get; set; }
        public long ElapsedMs { get; set; }
    }

    public sealed class AskLogItem
    {
        public long QuestionId { get; set; }
        public DateTime AskedAt { get; set; }
        public string UserName { get; set; }
        public string Question { get; set; }
        public string SqlText { get; set; }
        public int? RowsReturned { get; set; }
        public string Outcome { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>Ask tab data: the approved view descriptions, running the checked SELECT under the read-only login, and the question log.</summary>
    public static class AskData
    {
        public const int NormalLimit = 200;
        public const int AdminLimit = 5000;

        /// <summary>Names and descriptions of the approved ai views (sp_Ai_Schema). This, and nothing else from the database, goes to the AI.</summary>
        public static List<AiViewInfo> LoadSchema()
        {
            var dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Ai_Schema", null);
            var views = new List<AiViewInfo>();
            foreach (DataRow r in dt.Rows)
            {
                string name = Convert.ToString(r["ViewName"]);
                var v = views.FirstOrDefault(x => x.Name == name);
                if (v == null)
                {
                    v = new AiViewInfo { Name = name, Description = r["ViewDescription"] as string };
                    views.Add(v);
                }
                v.Columns.Add(new AiColumnInfo
                {
                    Name = Convert.ToString(r["ColumnName"]),
                    Type = Convert.ToString(r["DataType"]),
                    Description = r["ColumnDescription"] as string
                });
            }
            return views;
        }

        /// <summary>
        /// Runs the SELECT under the read-only login. Reads at most limit rows and notes whether more existed (it stops reading, so a
        /// huge answer never fills the PC's memory). The statement is checked again here first.
        /// </summary>
        public static AskTable Run(string sql, IEnumerable<string> allowedViews, int limit)
        {
            string problem = AskSqlGuard.Check(sql, allowedViews);
            if (problem != null) throw new InvalidOperationException("That statement is not allowed (" + problem + ")");

            var settings = DbSettingsStore.Load();
            if (settings == null || !settings.HasAi) throw new InvalidOperationException("The Ask login password is not set on this PC (Database settings).");

            var sw = Stopwatch.StartNew();
            var table = new DataTable();
            bool tooMany = false;
            using (var conn = new SqlConnection(settings.BuildAiConnectionString()))
            using (var cmd = new SqlCommand(sql.Trim().TrimEnd(';'), conn) { CommandTimeout = 15 })
            {
                conn.Open();
                using (var rd = cmd.ExecuteReader())
                {
                    for (int i = 0; i < rd.FieldCount; i++)
                    {
                        string col = rd.GetName(i);
                        if (string.IsNullOrEmpty(col)) col = "Column" + (i + 1);
                        string unique = col; int n = 2;
                        while (table.Columns.Contains(unique)) unique = col + "_" + n++;
                        table.Columns.Add(unique, Nullable.GetUnderlyingType(rd.GetFieldType(i)) ?? rd.GetFieldType(i));
                    }
                    var values = new object[rd.FieldCount];
                    while (rd.Read())
                    {
                        if (table.Rows.Count >= limit) { tooMany = true; cmd.Cancel(); break; }
                        rd.GetValues(values);
                        table.Rows.Add(values);
                    }
                }
            }
            sw.Stop();
            return new AskTable { Table = table, TooMany = tooMany, Limit = limit, ElapsedMs = sw.ElapsedMilliseconds };
        }

        public static void Log(string question, string sql, int? rows, long? ms, string outcome, string detail)
        {
            try
            {
                new SQLManager().ExecuteStoredProcedure("dbo.sp_Ai_LogQuestion", new Dictionary<string, object>
                {
                    { "@User", Models.SessionVariables.UserName },
                    { "@Question", question ?? "" },
                    { "@SqlText", sql },
                    { "@RowsReturned", rows },
                    { "@DurationMs", ms.HasValue ? (int?)Math.Min(ms.Value, int.MaxValue) : null },
                    { "@Outcome", outcome },
                    { "@Detail", detail }
                });
            }
            catch (Exception) { /* the log must never stop an answer */ }
        }

        /// <summary>Recent questions: an administrator sees everyone's, anyone else only their own.</summary>
        public static List<AskLogItem> Recent(bool everyone)
        {
            var dt = new SQLManager().ExecuteStoredProcedure("dbo.sp_Ai_ListQuestions", new Dictionary<string, object>
            {
                { "@User", everyone ? null : Models.SessionVariables.UserName },
                { "@Max", 100 }
            });
            return dt.Rows.Cast<DataRow>().Select(r => new AskLogItem
            {
                QuestionId = Convert.ToInt64(r["QuestionID"]),
                AskedAt = Convert.ToDateTime(r["AskedAt"]),
                UserName = r["UserName"] as string,
                Question = r["Question"] as string,
                SqlText = r["SqlText"] as string,
                RowsReturned = r["RowsReturned"] == DBNull.Value ? (int?)null : Convert.ToInt32(r["RowsReturned"]),
                Outcome = r["Outcome"] as string,
                Detail = r["Detail"] as string
            }).ToList();
        }
    }
}
