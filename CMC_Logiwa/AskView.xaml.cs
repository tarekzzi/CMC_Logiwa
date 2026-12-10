using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CMC_Logiwa.Models;
using CMC_Logiwa.Services;

namespace CMC_Logiwa
{
    /// <summary>
    /// Ask tab: a typed question becomes ONE read-only SELECT (written by the AI on the web VM, checked there and again here) that runs on this PC
    /// under a login that reads the approved ai views only. At most 200 rows are shown; an administrator can run the same query up to 5,000 rows.
    /// Every question is logged (dbo.AiQuestion). Nothing from the database goes to the AI except the view descriptions.
    /// </summary>
    public partial class AskView : UserControl
    {
        private bool _busy;
        private string _lastQuestion;
        private string _lastSql;
        private List<string> _lastViews;
        private DataTable _shown;
        private bool _updatingRecent;

        public AskView()
        {
            InitializeComponent();
            IsVisibleChanged += (s, e) => { if (IsVisible) LoadRecent(); };
        }

        private async void btnAsk_Click(object sender, RoutedEventArgs e) => await AskAsync();

        private async void txtQuestion_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) await AskAsync();
        }

        private async void btnFull_Click(object sender, RoutedEventArgs e)
        {
            if (_busy || _lastSql == null || !SessionVariables.IsAdmin) return;
            await RunAsync(_lastQuestion, _lastSql, _lastViews, AskData.AdminLimit, "Full list");
        }

        private void gridRecent_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingRecent) return;
            var item = gridRecent.SelectedItem as AskLogItem;
            if (item != null) txtQuestion.Text = item.Question;
        }

        private void LoadRecent()
        {
            try
            {
                bool everyone = SessionVariables.IsAdmin;
                colUser.Visibility = everyone ? Visibility.Visible : Visibility.Collapsed;
                lblRecentTitle.Text = everyone ? "Recent questions of everyone (select one to ask it again)" : "Your recent questions (select one to ask it again)";
                _updatingRecent = true;
                gridRecent.ItemsSource = AskData.Recent(everyone);
            }
            catch (Exception) { gridRecent.ItemsSource = null; }
            finally { _updatingRecent = false; }
        }

        private void ShowStatus(string text, bool error)
        {
            lblStatus.Text = text;
            lblStatus.Foreground = error ? (System.Windows.Media.Brush)TryFindResource("DangerBrush") ?? System.Windows.Media.Brushes.Firebrick : System.Windows.Media.Brushes.Black;
            lblStatus.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            btnAsk.IsEnabled = !busy;
            txtQuestion.IsEnabled = !busy;
            Cursor = busy ? Cursors.Wait : null;
        }

        private async Task AskAsync()
        {
            if (_busy) return;
            string question = (txtQuestion.Text ?? "").Trim();
            if (question.Length == 0) { ShowStatus("Type a question first.", true); return; }

            var settings = DbSettingsStore.Load();
            if (settings == null || !settings.HasAi) { ShowStatus("The Ask tab is off on this PC: the read-only login password is not set (Settings > Database).", true); return; }
            if (!settings.HasWebService) { ShowStatus("The Ask tab needs the web service (Settings > Database).", true); return; }

            SetBusy(true);
            ClearAnswer();
            ShowStatus("Asking...", false);
            try
            {
                List<AiViewInfo> views = await Task.Run(() => AskData.LoadSchema());
                if (views.Count == 0) { ShowStatus("No approved views were found. Run the database script 026.", true); return; }

                AskReply reply;
                using (var web = new CmcWebClient(settings))
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(75)))
                    reply = await web.AskAsync(question, views, cts.Token);

                if (!reply.Ok || string.IsNullOrWhiteSpace(reply.Sql))
                {
                    string why = string.IsNullOrWhiteSpace(reply.Message) ? "The question could not be answered." : reply.Message;
                    ShowStatus(why, true);
                    await Task.Run(() => AskData.Log(question, null, null, null, "Refused", why));
                    LoadRecent();
                    return;
                }

                _lastViews = views.Select(v => v.Name).ToList();
                lblExplain.Text = reply.Explanation ?? "";
                lblExplain.Visibility = string.IsNullOrWhiteSpace(reply.Explanation) ? Visibility.Collapsed : Visibility.Visible;
                await RunAsync(question, reply.Sql, _lastViews, AskData.NormalLimit, null);
            }
            catch (CmcWebException ex)
            {
                ShowStatus(ex.Message, true);
                string msg = ex.Message;
                await Task.Run(() => AskData.Log(question, null, null, null, "Failed", msg));
                LoadRecent();
            }
            catch (Exception ex)
            {
                ShowStatus("Could not answer: " + ex.Message, true);
                string msg = ex.Message;
                await Task.Run(() => AskData.Log(question, null, null, null, "Failed", msg));
                LoadRecent();
            }
            finally { SetBusy(false); }
        }

        private async Task RunAsync(string question, string sql, List<string> views, int limit, string tag)
        {
            bool wasBusy = _busy;
            if (!wasBusy) SetBusy(true);
            try
            {
                _lastQuestion = question;
                _lastSql = sql;
                txtSql.Text = sql;
                expSql.Visibility = Visibility.Visible;

                AskTable result = await Task.Run(() => AskData.Run(sql, views, limit));
                _shown = result.Table;
                grid.ItemsSource = result.Table.DefaultView;
                btnExport.IsEnabled = result.Table.Rows.Count > 0;

                string outcome = result.TooMany ? "TooManyRows" : "Answered";
                int rows = result.Table.Rows.Count;
                if (result.TooMany)
                {
                    ShowStatus("More than " + limit + " rows exist: showing the first " + limit + "." + (SessionVariables.IsAdmin && limit < AskData.AdminLimit
                        ? " Press Run full list to see up to " + AskData.AdminLimit + "." : (SessionVariables.IsAdmin ? " Narrow the question to see the rest." : " An administrator can run the full list.")), false);
                }
                else
                {
                    ShowStatus(rows == 0 ? "No rows." : rows + " row" + (rows == 1 ? "" : "s") + " (" + result.ElapsedMs + " ms).", false);
                }
                btnFull.Visibility = result.TooMany && SessionVariables.IsAdmin && limit < AskData.AdminLimit ? Visibility.Visible : Visibility.Collapsed;
                long ms = result.ElapsedMs;
                await Task.Run(() => AskData.Log(question, sql, rows, ms, outcome, tag));
                LoadRecent();
            }
            catch (Exception ex)
            {
                ShowStatus("The query failed: " + ex.Message, true);
                string msg = ex.Message;
                await Task.Run(() => AskData.Log(question, sql, null, null, "Failed", msg));
                LoadRecent();
            }
            finally { if (!wasBusy) SetBusy(false); }
        }

        private void ClearAnswer()
        {
            grid.ItemsSource = null;
            _shown = null;
            _lastSql = null;
            btnExport.IsEnabled = false;
            btnFull.Visibility = Visibility.Collapsed;
            expSql.Visibility = Visibility.Collapsed;
            lblExplain.Visibility = Visibility.Collapsed;
        }

        private void btnExport_Click(object sender, RoutedEventArgs e)
        {
            if (_shown == null || _shown.Rows.Count == 0) return;
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = "ask-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".csv" };
            if (dlg.ShowDialog() != true) return;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", _shown.Columns.Cast<DataColumn>().Select(c => Csv(c.ColumnName))));
            foreach (DataRow r in _shown.Rows)
                sb.AppendLine(string.Join(",", r.ItemArray.Select(v => Csv(v is DateTime ? ((DateTime)v).ToString("dd/MM/yyyy HH:mm:ss") : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)))));
            System.IO.File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        }

        private static string Csv(string v)
        {
            v = v ?? "";
            return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }
    }
}
