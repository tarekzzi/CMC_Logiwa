using System;
using System.Collections.Generic;
using System.Linq;
using CMC_Logiwa.Models;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CMC_Logiwa.Services
{
    /// <summary>One page from GET /api/cmc/orders. OrdersJson is the raw "orders" array, handed to sp_Sync_UpsertOrders as is.</summary>
    public sealed class OrdersPage
    {
        public string OrdersJson { get; set; }
        public int Count { get; set; }
        public long MaxSeq { get; set; }
        public bool HasMore { get; set; }
    }

    public enum LabelRequestResult
    {
        /// <summary>Accepted (202): the web VM will fetch or resend the label.</summary>
        Accepted,
        /// <summary>404: Logiwa has no order for this tracking number (the web VM looked it up). The request is closed.</summary>
        NotKnownYet,
        /// <summary>409: Logiwa knows the order but it is of another order type (not for the CMC). The request is closed and the scan is listed under Wrong scans.</summary>
        NotCmcOrder
    }

    /// <summary>One measured box waiting to be sent: a row of sp_Outbox_GetNext. Millimetres and grams as the machine reported them.</summary>
    /// <summary>What Logiwa says about one order. State: found, notfound, unknown (the web VM never received it) or error.</summary>
    public sealed class OrderStatusItem
    {
        public string ShipmentIdentifier { get; set; }
        public string State { get; set; }
        public string Status { get; set; }
        public bool Closed { get; set; }
        public bool Hold { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <summary>One box whose weight and size are not in Logiwa yet (a row of GET /api/cmc/results/unsent).</summary>
    public sealed class UnsentResultItem : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

        private bool _isChecked;
        /// <summary>Ticked in the End of day lists: the buttons act on the ticked boxes.</summary>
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

        /// <summary>The web service's key for a box: tracking number and the packing PC's job number.</summary>
        public string Key => TrackingNumber + "|" + PackJobId.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public long Id { get; set; }
        public string TrackingNumber { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public int PackJobId { get; set; }
        public int BoxWeightG { get; set; }
        public int LengthMm { get; set; }
        public int WidthMm { get; set; }
        public int HeightMm { get; set; }
        public DateTime? CompletedAtLocal { get; set; }
        public DateTime? LastAttemptAtLocal { get; set; }
        public string Status { get; set; }
        public int AttemptCount { get; set; }
        public string ReasonCode { get; set; }
        public string Reason { get; set; }
        public bool RetryMayHelp { get; set; }

        public string CompletedText => CompletedAtLocal.HasValue ? CompletedAtLocal.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string MeasuredText => $"{LengthMm} x {WidthMm} x {HeightMm} mm, {BoxWeightG} g";
        public string StatusText => Status == "Failed" ? "Gave up" : "Retrying";
        public string RetryText => RetryMayHelp ? "Yes" : "No";
    }

    /// <summary>The totals of GET /api/cmc/end-of-day/summary.</summary>
    public sealed class EndOfDaySummaryItem
    {
        public int BoxesInLogiwa { get; set; }
        public int BoxesPending { get; set; }
        public int BoxesFailed { get; set; }
        public int OrdersMarked { get; set; }
        public int OrdersNotMarked { get; set; }
    }

    /// <summary>One packed order that is not marked SUCCESS in Logiwa (a row of GET /api/cmc/orders/unmarked).</summary>
    public sealed class UnmarkedOrderItem : System.ComponentModel.INotifyPropertyChanged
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

        public long OrderId { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientDisplay => ClientNames.Display(ClientCode);
        public int Boxes { get; set; }
        public int BoxesPacked { get; set; }
        public int BoxesInLogiwa { get; set; }
        public DateTime? LastPackedAtLocal { get; set; }
        public DateTime? LastAttemptAtLocal { get; set; }
        public bool GaveUp { get; set; }
        public int Attempts { get; set; }
        public string ReasonCode { get; set; }
        public string Reason { get; set; }

        public string PackedText => LastPackedAtLocal.HasValue ? LastPackedAtLocal.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
        public string BoxesText => $"{BoxesPacked} of {Boxes} packed, {BoxesInLogiwa} in Logiwa";
        public string StateText => GaveUp ? "Gave up" : "Waiting";
    }

    /// <summary>One line of an order's history kept by the web VM: who changed it, what and why. A row of GET /api/cmc/orders/history.</summary>
    public sealed class OrderHistoryEntry
    {
        public DateTime AtLocal { get; set; }
        public string OrderCode { get; set; }
        public string TrackingNumber { get; set; }
        /// <summary>Logiwa, WebWorker, PackingPC, Operator or System.</summary>
        public string Source { get; set; }
        public string Actor { get; set; }
        /// <summary>Short code such as OrderReceived, LabelFetched, ResultSent, SuccessMarked, StatusChanged.</summary>
        public string EventType { get; set; }
        public string Detail { get; set; }
        public string FromValue { get; set; }
        public string ToValue { get; set; }

        /// <summary>"Logiwa", "Web server (LabelFetch)", "Packing PC 002", "Operator tarek".</summary>
        public string Who
        {
            get
            {
                string actor = string.IsNullOrWhiteSpace(Actor) ? "" : " " + Actor;
                switch (Source)
                {
                    case "Logiwa": return "Logiwa";
                    case "WebWorker": return string.IsNullOrWhiteSpace(Actor) ? "Web server" : "Web server (" + Actor + ")";
                    case "PackingPC": return "Packing PC" + actor;
                    case "Operator": return "Operator" + actor;
                    default: return "System";
                }
            }
        }
    }

    /// <summary>An order Logiwa told the web VM about whose details or label could not be fetched (the web VM gave up). A row of GET /api/cmc/orders/failed.</summary>
    public sealed class FailedOrderItem : System.ComponentModel.INotifyPropertyChanged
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

        public long OrderId { get; set; }
        public string OrderCode { get; set; }
        public string ClientCode { get; set; }
        public string ClientName { get; set; }
        public string ClientDisplay => string.IsNullOrWhiteSpace(ClientName) ? ClientNames.Display(ClientCode) : ClientName;
        public string Stage { get; set; }
        public int Attempts { get; set; }
        public string Reason { get; set; }
        public string LogiwaStatus { get; set; }
        public DateTime? UpdatedAtLocal { get; set; }
        public string UpdatedText => UpdatedAtLocal.HasValue ? UpdatedAtLocal.Value.ToString("dd'/'MM'/'yyyy HH:mm") : "";
    }

    public sealed class OutboxResult
    {
        public int PackJobId { get; set; }
        public string TrackingNumber { get; set; }
        public string MachineId { get; set; }
        public int BoxWeightG { get; set; }
        public int LengthMm { get; set; }
        public int WidthMm { get; set; }
        public int HeightMm { get; set; }
        public DateTime CompletedAtLocal { get; set; }
    }

    /// <summary>Thrown for any non-success answer or network failure. The message never contains the API key or label data.</summary>
    public sealed class AiViewInfo
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public List<AiColumnInfo> Columns { get; set; } = new List<AiColumnInfo>();
    }

    public sealed class AiColumnInfo
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public string Description { get; set; }
    }

    public sealed class AskReply
    {
        public bool Ok { get; set; }
        public string Sql { get; set; }
        public string Explanation { get; set; }
        public string Message { get; set; }
    }

    public sealed class CmcWebException : Exception
    {
        /// <summary>True when the web service could not be reached at all (network error or timeout), as opposed to answering with an error for this one call.</summary>
        public bool Unreachable { get; }

        public CmcWebException(string message, Exception inner = null, bool unreachable = false) : base(message, inner)
        {
            Unreachable = unreachable;
        }
    }

    /// <summary>
    /// The packing PC's only way out: HTTPS calls to the web VM, authenticated with this PC's API key.
    /// The PC never talks to Logiwa.
    /// </summary>
    public sealed class CmcWebClient : IDisposable
    {
        private readonly HttpClient _http;

        public CmcWebClient(DbSettings settings)
        {
            // .NET Framework 4.7.2 does not always offer TLS 1.2 by default.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            var baseUrl = (settings.WebServiceUrl ?? "").Trim().TrimEnd('/');
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                throw new CmcWebException("The web service address must start with https://");

            _http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
            {
                BaseAddress = new Uri(baseUrl + "/"),
                Timeout = TimeSpan.FromSeconds(30)
            };
            _http.DefaultRequestHeaders.Add("X-Api-Key", settings.ApiKey.Trim());
            _http.DefaultRequestHeaders.Add("Accept", "application/json");

            // Who is calling, for the web VM's order history: this PC's machine and the signed-in user.
            AddIdentity("X-Cmc-Machine", MachineSettingsStore.CurrentMachineId);
            AddIdentity("X-Cmc-User", SessionVariables.UserName);
        }

        private void AddIdentity(string name, string value)
        {
            // HTTP headers carry plain ASCII: anything else (or control characters) is dropped rather than failing the call.
            string clean = new string((value ?? "").Where(c => c >= 32 && c < 127).ToArray()).Trim();
            if (clean.Length == 0) return;
            if (clean.Length > 100) clean = clean.Substring(0, 100);
            _http.DefaultRequestHeaders.TryAddWithoutValidation(name, clean);
        }

        /// <summary>The warehouses Logiwa knows, for the drop-down in Settings > Machine.</summary>
        public async Task<List<WarehouseInfo>> GetWarehousesAsync(CancellationToken ct)
        {
            string body = await SendAsync(() => _http.GetAsync("api/cmc/warehouses", ct), "warehouses", ct);

            try
            {
                var list = new List<WarehouseInfo>();
                foreach (JObject o in (JArray)JObject.Parse(body)["warehouses"] ?? new JArray())
                    list.Add(new WarehouseInfo
                    {
                        Identifier = o.Value<string>("identifier"),
                        Code = o.Value<string>("code") ?? "",
                        Description = o.Value<string>("description")
                    });
                return list.Where(w => !string.IsNullOrWhiteSpace(w.Identifier)).ToList();
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with a warehouse list.", ex);
            }
        }

        /// <summary>GET api/cmc/other-orders: basic records of orders that are not for the CMC (no label). Same paging as the orders.</summary>
        public async Task<OrdersPage> GetOtherOrdersAsync(long afterSeq, int limit, string warehouseId, CancellationToken ct)
        {
            string url = $"api/cmc/other-orders?afterSeq={afterSeq}&limit={limit}" +
                         (string.IsNullOrWhiteSpace(warehouseId) ? "" : "&warehouseIdentifier=" + Uri.EscapeDataString(warehouseId));
            string body = await SendAsync(() => _http.GetAsync(url, ct), "other orders", ct);

            try
            {
                var root = JObject.Parse(body);
                var orders = (JArray)root["orders"] ?? new JArray();
                return new OrdersPage
                {
                    OrdersJson = orders.ToString(Formatting.None),
                    Count = orders.Count,
                    MaxSeq = root.Value<long?>("maxSeq") ?? afterSeq,
                    HasMore = root.Value<bool?>("hasMore") ?? false
                };
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with an order list.", ex);
            }
        }

        /// <param name="warehouseId">Only this warehouse's orders are sent (the one this machine serves).</param>
        public async Task<OrdersPage> GetOrdersAsync(long afterSeq, int limit, string warehouseId, CancellationToken ct)
        {
            string url = $"api/cmc/orders?afterSeq={afterSeq}&limit={limit}" +
                         (string.IsNullOrWhiteSpace(warehouseId) ? "" : "&warehouseIdentifier=" + Uri.EscapeDataString(warehouseId));
            string body = await SendAsync(() => _http.GetAsync(url, ct), "orders", ct);

            try
            {
                var root = JObject.Parse(body);
                var orders = (JArray)root["orders"] ?? new JArray();
                return new OrdersPage
                {
                    OrdersJson = orders.ToString(Formatting.None),
                    Count = orders.Count,
                    MaxSeq = root.Value<long?>("maxSeq") ?? afterSeq,
                    HasMore = root.Value<bool?>("hasMore") ?? false
                };
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with an order list.", ex);
            }
        }

        /// <summary>One status change announced by Logiwa's webhook. Kind: closed (shipped, cancelled ...), hold or open.</summary>
        public sealed class StatusChange
        {
            public string ShipmentIdentifier { get; set; }
            public string Status { get; set; }
            public string Kind { get; set; }
        }

        public sealed class StatusChangesPage
        {
            public List<StatusChange> Changes { get; } = new List<StatusChange>();
            public long MaxSeq { get; set; }
            public bool HasMore { get; set; }
        }

        public async Task<StatusChangesPage> GetOrderChangesAsync(long afterSeq, int limit, string warehouseId, CancellationToken ct)
        {
            string url = $"api/cmc/order-changes?afterSeq={afterSeq}&limit={limit}" +
                         (string.IsNullOrWhiteSpace(warehouseId) ? "" : "&warehouseIdentifier=" + Uri.EscapeDataString(warehouseId));
            string body = await SendAsync(() => _http.GetAsync(url, ct), "order changes", ct);

            try
            {
                var root = JObject.Parse(body);
                var page = new StatusChangesPage
                {
                    MaxSeq = root.Value<long?>("maxSeq") ?? afterSeq,
                    HasMore = root.Value<bool?>("hasMore") ?? false
                };
                foreach (JObject o in (JArray)root["changes"] ?? new JArray())
                    page.Changes.Add(new StatusChange
                    {
                        ShipmentIdentifier = o.Value<string>("shipmentIdentifier"),
                        Status = o.Value<string>("status"),
                        Kind = o.Value<string>("kind") ?? "open"
                    });
                return page;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with a status change list.", ex);
            }
        }

        public async Task<LabelRequestResult> RequestLabelAsync(string trackingNumber, string machineId, DateTime requestedAtLocal, string warehouseId, CancellationToken ct, bool forced = false)
        {
            string json = JsonConvert.SerializeObject(new
            {
                trackingNumber,
                machineId,
                requestedAt = new DateTimeOffset(requestedAtLocal),
                warehouseIdentifier = string.IsNullOrWhiteSpace(warehouseId) ? null : warehouseId,   // the web VM looks the tracking number up in this warehouse
                forced   // true = an operator released a non-CMC scan: fetch it although the order type is not the CMC one
            });

            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/label-requests", content, ct).ConfigureAwait(false))
                {
                    if (resp.StatusCode == HttpStatusCode.NotFound) return LabelRequestResult.NotKnownYet;
                    if (resp.StatusCode == HttpStatusCode.Conflict) return LabelRequestResult.NotCmcOrder;
                    if (resp.IsSuccessStatusCode) return LabelRequestResult.Accepted;
                    throw new CmcWebException(Describe(resp.StatusCode));
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }
        }

        /// <summary>
        /// Sends what the machine measured for one box. Returns normally when the web service stored it (202) or already had it;
        /// every other answer, and a network failure, is a CmcWebException so the caller retries later.
        /// </summary>
        public async Task PostResultAsync(OutboxResult result, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(new
            {
                trackingNumber = result.TrackingNumber,
                packJobId = result.PackJobId,
                machineId = result.MachineId,
                boxWeightG = result.BoxWeightG,
                lengthMm = result.LengthMm,
                widthMm = result.WidthMm,
                heightMm = result.HeightMm,
                completedAt = new DateTimeOffset(result.CompletedAtLocal)
            });

            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/results", content, ct).ConfigureAwait(false))
                {
                    if (resp.IsSuccessStatusCode) return;
                    throw new CmcWebException(Describe(resp.StatusCode));
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }
        }

        /// <summary>
        /// POST api/cmc/history: operator actions of this PC for the web server's central history. Returns one flag per action:
        /// true = the web server has dealt with it (do not send it again), false = try again later.
        /// </summary>
        public async Task<List<bool>> PostOperatorActionsAsync(List<OperatorActionItem> actions, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(new
            {
                actions = actions.Select(a => new
                {
                    at = new DateTimeOffset(DateTime.SpecifyKind(a.AtUtc, DateTimeKind.Utc)),
                    user = a.User,
                    machine = a.Machine,
                    type = a.Type,
                    orderCode = a.OrderCode,
                    trackingNumber = a.TrackingNumber,
                    packJobId = a.PackJobId,
                    detail = a.Detail
                }).ToList()
            });

            string body;
            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/history", content, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new CmcWebException(Describe(resp.StatusCode));
                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }

            try
            {
                var handled = JObject.Parse(body)["handled"] as JArray;
                if (handled == null || handled.Count != actions.Count) throw new CmcWebException("The web service answered, but not for every action.");
                return handled.Select(h => h.Value<bool>()).ToList();
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with a result per action.", ex);
            }
        }

        /// <summary>Checks the address and the key without downloading any label: asks for orders after a sequence number that cannot exist.</summary>
        /// <summary>
        /// Asks the web VM for the Logiwa status of orders (at most 50 per call). Orders the web VM cannot answer for
        /// come back as "unknown" or "error": the caller must leave those as they are.
        /// </summary>
        /// <summary>
        /// POST /api/cmc/ask: the typed question plus the descriptions of the approved views (never data). The web VM returns ONE checked SELECT
        /// (or says why not). The PC runs it itself under the read-only login.
        /// </summary>
        public async Task<AskReply> AskAsync(string question, IEnumerable<AiViewInfo> views, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(new { question = question, views = views });
            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/ask", content, ct).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    JObject o = null;
                    try { o = JObject.Parse(body); } catch (JsonException) { }
                    string message = o?.Value<string>("message");
                    if (resp.StatusCode == HttpStatusCode.OK && o != null)
                        return new AskReply
                        {
                            Ok = o.Value<bool?>("ok") ?? false,
                            Sql = o.Value<string>("sql"),
                            Explanation = o.Value<string>("explanation"),
                            Message = message
                        };
                    if (!string.IsNullOrEmpty(message)) return new AskReply { Ok = false, Message = message };
                    throw new CmcWebException(Describe(resp.StatusCode));
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }
        }

        public async Task<List<OrderStatusItem>> GetOrderStatusAsync(IEnumerable<string> shipmentIdentifiers, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(new { shipmentIdentifiers = shipmentIdentifiers.ToArray() });
            string body;

            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/order-status", content, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new CmcWebException(Describe(resp.StatusCode));
                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }

            try
            {
                var list = new List<OrderStatusItem>();
                foreach (JObject o in (JArray)JObject.Parse(body)["orders"] ?? new JArray())
                    list.Add(new OrderStatusItem
                    {
                        ShipmentIdentifier = o.Value<string>("shipmentIdentifier"),
                        State = o.Value<string>("state") ?? "",
                        Status = o.Value<string>("status"),
                        Closed = o.Value<bool?>("closed") ?? false,
                        Hold = o.Value<bool?>("hold") ?? false,
                        Cancelled = o.Value<bool?>("cancelled") ?? false
                    });
                return list;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with an order status list.", ex);
            }
        }

        /// <summary>
        /// GET /api/cmc/health: what the web VM knows about its database, its calls to Logiwa and the webhooks.
        /// A CmcWebException means the web VM did not answer properly (the caller reports that as a problem itself).
        /// </summary>
        public async Task<BackendHealthReport> GetHealthAsync(CancellationToken ct)
        {
            string body = await SendAsync(() => _http.GetAsync("api/cmc/health", ct), "health", ct);

            try
            {
                JObject root;
                using (var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None })
                    root = JObject.Load(reader);

                var report = new BackendHealthReport
                {
                    Ok = root.Value<bool?>("ok") ?? false,
                    LastWebhookAt = LocalTime(root.Value<string>("lastWebhookAt")),
                    PcCheckMinutes = root.Value<int?>("pcCheckMinutes")
                };
                if (root["catchUp"] is JObject cu)
                {
                    report.CatchUpLastRunAt = LocalTime(cu.Value<string>("lastRunAt"));
                    report.CatchUpLastRecovered = cu.Value<int?>("lastRecovered") ?? 0;
                    report.CatchUpLastChecked = cu.Value<int?>("lastChecked") ?? 0;
                }
                foreach (JObject p in (JArray)root["problems"] ?? new JArray())
                    report.Problems.Add(new BackendProblem
                    {
                        Code = p.Value<string>("code") ?? "unknown",
                        Message = p.Value<string>("message") ?? "",
                        Since = LocalTime(p.Value<string>("since"))
                    });
                return report;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with a health report (is the web VM up to date?).", ex);
            }
        }

        /// <summary>GET /api/cmc/settings: definitions, values in force, read-only information and recent changes (raw JSON, dates as text).</summary>
        public async Task<JObject> GetSettingsAsync(CancellationToken ct)
        {
            string body = await SendAsync(() => _http.GetAsync("api/cmc/settings", ct), "settings", ct);
            try { return ParseNoDates(body); }
            catch (JsonException ex) { throw new CmcWebException("The web service answered, but not with its settings (is the web VM up to date?).", ex); }
        }

        /// <summary>Result of a settings save: the new state on success, or the reasons it was refused (key may be empty for the whole save).</summary>
        public sealed class SettingsSaveResult
        {
            public JObject Settings { get; set; }
            public List<KeyValuePair<string, string>> Errors { get; } = new List<KeyValuePair<string, string>>();
            public bool Ok => Errors.Count == 0;
        }

        /// <summary>
        /// PUT /api/cmc/settings with the administrator key (sent for this call only, never stored). Refusals (400 / 401 / 403) come back
        /// as Errors; other failures are a CmcWebException.
        /// </summary>
        public async Task<SettingsSaveResult> SaveSettingsAsync(string adminKey, string changedBy, string machineId,
            JObject values, bool confirmOpenIpList, CancellationToken ct)
        {
            var payload = new JObject
            {
                ["changedBy"] = changedBy,
                ["machineId"] = machineId,
                ["values"] = values,
                ["confirmOpenIpList"] = confirmOpenIpList
            };

            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Put, "api/cmc/settings"))
                {
                    req.Headers.Add("X-Admin-Key", adminKey ?? "");
                    req.Content = new StringContent(payload.ToString(Formatting.None), Encoding.UTF8, "application/json");
                    using (var resp = await _http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var result = new SettingsSaveResult();
                        int code = (int)resp.StatusCode;

                        if (resp.IsSuccessStatusCode)
                        {
                            result.Settings = ParseNoDates(body);
                            return result;
                        }
                        if (code == 400 || code == 401 || code == 403)
                        {
                            JObject err = null;
                            try { err = ParseNoDates(body); } catch (JsonException) { }
                            foreach (JObject e in (JArray)err?["errors"] ?? new JArray())
                                result.Errors.Add(new KeyValuePair<string, string>(e.Value<string>("key") ?? "", e.Value<string>("message") ?? ""));
                            if (result.Errors.Count == 0)
                                result.Errors.Add(new KeyValuePair<string, string>("", code == 401
                                    ? "Refused (401): the API key or the administrator key is not correct."
                                    : Describe(resp.StatusCode)));
                            return result;
                        }
                        throw new CmcWebException(Describe(resp.StatusCode));
                    }
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }
        }

        private static JObject ParseNoDates(string body)
        {
            using (var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        private static DateTime? LocalTime(string iso) =>
            DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t)
                ? t.LocalDateTime : (DateTime?)null;

        public async Task PingAsync(CancellationToken ct)
        {
            await SendAsync(() => _http.GetAsync("api/cmc/orders?afterSeq=9223372036854775000&limit=1", ct), "ping", ct);
        }

        private static async Task<string> SendAsync(Func<Task<HttpResponseMessage>> call, string what, CancellationToken ct)
        {
            try
            {
                using (var resp = await call().ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new CmcWebException(Describe(resp.StatusCode));
                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (CmcWebException) { throw; }
            // Only a cancel the caller asked for ends the run. A timeout is also an OperationCanceledException: that is "cannot reach".
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }
        }

        /// <summary>
        /// GET /api/cmc/results/unsent: boxes whose weight and size are not in Logiwa (Pending or Failed) that the machine finished in
        /// [from, to). The web VM gives the reason in plain words.
        /// </summary>
        public async Task<List<UnsentResultItem>> GetUnsentResultsAsync(DateTime? fromLocal, DateTime? toLocalExclusive, CancellationToken ct)
        {
            var q = new List<string> { "limit=2000" };
            if (fromLocal.HasValue) q.Add("from=" + Uri.EscapeDataString(new DateTimeOffset(fromLocal.Value).ToString("o")));
            if (toLocalExclusive.HasValue) q.Add("to=" + Uri.EscapeDataString(new DateTimeOffset(toLocalExclusive.Value).ToString("o")));
            string body = await SendAsync(() => _http.GetAsync("api/cmc/results/unsent?" + string.Join("&", q), ct), "unsent results", ct);

            try
            {
                var list = new List<UnsentResultItem>();
                JObject root;
                using (var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None })
                    root = JObject.Load(reader);

                foreach (JObject o in (JArray)root["results"] ?? new JArray())
                {
                    DateTimeOffset completed;
                    DateTimeOffset.TryParse(o.Value<string>("completedAt"), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out completed);
                    list.Add(new UnsentResultItem
                    {
                        Id = o.Value<long>("id"),
                        TrackingNumber = o.Value<string>("trackingNumber"),
                        OrderCode = o.Value<string>("orderCode"),
                        PackJobId = o.Value<int?>("packJobId") ?? 0,
                        BoxWeightG = o.Value<int?>("boxWeightG") ?? 0,
                        LengthMm = o.Value<int?>("lengthMm") ?? 0,
                        WidthMm = o.Value<int?>("widthMm") ?? 0,
                        HeightMm = o.Value<int?>("heightMm") ?? 0,
                        CompletedAtLocal = completed == default(DateTimeOffset) ? (DateTime?)null : completed.LocalDateTime,
                        LastAttemptAtLocal = ParseLocal(o.Value<string>("lastAttemptAt")),
                        Status = o.Value<string>("status"),
                        AttemptCount = o.Value<int?>("attemptCount") ?? 0,
                        ReasonCode = o.Value<string>("reasonCode"),
                        Reason = o.Value<string>("reason"),
                        RetryMayHelp = o.Value<bool?>("retryMayHelp") ?? true
                    });
                }
                return list;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with an unsent results list. Is the web VM updated?", ex);
            }
        }

        /// <summary>POST /api/cmc/results/retry: queues these results again (null ids = every unsent one). Returns how many were queued.</summary>
        public async Task<int> RetryResultsAsync(IEnumerable<long> ids, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(ids == null ? (object)new { all = true } : new { ids = ids.ToArray() });
            string body;
            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/results/retry", content, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new CmcWebException(Describe(resp.StatusCode));
                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }

            try { return JObject.Parse(body).Value<int?>("queued") ?? 0; }
            catch (JsonException ex) { throw new CmcWebException("The web service answered, but not with a queued count.", ex); }
        }

        /// <summary>GET /api/cmc/end-of-day/summary for [from, toExclusive): boxes by where they stand, orders marked, packed orders still not marked.</summary>
        public async Task<EndOfDaySummaryItem> GetEndOfDaySummaryAsync(DateTime? fromLocal, DateTime? toLocalExclusive, CancellationToken ct)
        {
            var q = new List<string>();
            if (fromLocal.HasValue) q.Add("from=" + Uri.EscapeDataString(new DateTimeOffset(fromLocal.Value).ToString("o")));
            if (toLocalExclusive.HasValue) q.Add("to=" + Uri.EscapeDataString(new DateTimeOffset(toLocalExclusive.Value).ToString("o")));
            string url = "api/cmc/end-of-day/summary" + (q.Count > 0 ? "?" + string.Join("&", q) : "");
            string body = await SendAsync(() => _http.GetAsync(url, ct), "end of day summary", ct);

            try
            {
                JObject o = JObject.Parse(body);
                return new EndOfDaySummaryItem
                {
                    BoxesInLogiwa = o.Value<int?>("boxesInLogiwa") ?? 0,
                    BoxesPending = o.Value<int?>("boxesPending") ?? 0,
                    BoxesFailed = o.Value<int?>("boxesFailed") ?? 0,
                    OrdersMarked = o.Value<int?>("ordersMarked") ?? 0,
                    OrdersNotMarked = o.Value<int?>("ordersNotMarked") ?? 0
                };
            }
            catch (JsonException ex)
            {
                throw new CmcWebException("The web service answered, but not with a summary. Is the web VM updated?", ex);
            }
        }

        private static DateTime? ParseLocal(string s)
        {
            DateTimeOffset t;
            return DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out t) ? t.LocalDateTime : (DateTime?)null;
        }

        /// <summary>GET /api/cmc/orders/history: the web VM's trail of one order (all its boxes), newest first. Empty for orders older than the history.</summary>
        public async Task<List<OrderHistoryEntry>> GetOrderHistoryAsync(string orderCode, int take, CancellationToken ct)
        {
            string url = "api/cmc/orders/history?take=" + take + "&orderCode=" + Uri.EscapeDataString(orderCode ?? "");
            string body = await SendAsync(() => _http.GetAsync(url, ct), "order history", ct);

            try
            {
                var list = new List<OrderHistoryEntry>();
                JObject root;
                using (var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None })
                    root = JObject.Load(reader);

                foreach (JObject o in (JArray)root["events"] ?? new JArray())
                {
                    DateTimeOffset at;
                    if (!DateTimeOffset.TryParse(o.Value<string>("at"), System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.None, out at)) continue;
                    list.Add(new OrderHistoryEntry
                    {
                        AtLocal = at.LocalDateTime,
                        OrderCode = o.Value<string>("orderCode"),
                        TrackingNumber = o.Value<string>("trackingNumber"),
                        Source = o.Value<string>("source"),
                        Actor = o.Value<string>("actor"),
                        EventType = o.Value<string>("eventType"),
                        Detail = o.Value<string>("detail"),
                        FromValue = o.Value<string>("fromValue"),
                        ToValue = o.Value<string>("toValue")
                    });
                }
                return list;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with an order history.", ex);
            }
        }

        /// <summary>GET /api/cmc/orders/failed: orders whose details or label the web VM could not fetch (it gave up).</summary>
        public async Task<List<FailedOrderItem>> GetFailedOrdersAsync(CancellationToken ct)
        {
            string body = await SendAsync(() => _http.GetAsync("api/cmc/orders/failed?limit=2000", ct), "failed orders", ct);

            try
            {
                var list = new List<FailedOrderItem>();
                JObject root;
                using (var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None })
                    root = JObject.Load(reader);

                foreach (JObject o in (JArray)root["orders"] ?? new JArray())
                {
                    DateTimeOffset at;
                    bool hasAt = DateTimeOffset.TryParse(o.Value<string>("updatedAt"), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out at);
                    list.Add(new FailedOrderItem
                    {
                        OrderId = o.Value<long>("orderId"),
                        OrderCode = o.Value<string>("orderCode"),
                        ClientCode = o.Value<string>("clientCode"),
                        ClientName = o.Value<string>("clientName"),
                        Stage = o.Value<string>("stage"),
                        Attempts = o.Value<int?>("attempts") ?? 0,
                        Reason = o.Value<string>("lastError"),
                        LogiwaStatus = o.Value<string>("logiwaStatus"),
                        UpdatedAtLocal = hasAt ? at.LocalDateTime : (DateTime?)null
                    });
                }
                return list;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with a failed orders list. Is the web VM updated?", ex);
            }
        }

        /// <summary>POST /api/cmc/orders/failed-retry: starts these failed orders again from the step that failed. Returns how many were restarted.</summary>
        public async Task<int> RetryFailedOrdersAsync(IEnumerable<long> orderIds, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(new { orderIds = orderIds.ToArray() });
            string body;
            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/orders/failed-retry", content, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new CmcWebException(Describe(resp.StatusCode));
                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }

            try { return JObject.Parse(body).Value<int?>("restarted") ?? 0; }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with a retry result.", ex);
            }
        }

        /// <summary>GET /api/cmc/orders/unmarked: packed orders that are not marked SUCCESS in Logiwa yet, with the reason.</summary>
        public async Task<List<UnmarkedOrderItem>> GetUnmarkedOrdersAsync(CancellationToken ct)
        {
            string body = await SendAsync(() => _http.GetAsync("api/cmc/orders/unmarked?limit=2000", ct), "unmarked orders", ct);

            try
            {
                var list = new List<UnmarkedOrderItem>();
                JObject root;
                using (var reader = new JsonTextReader(new System.IO.StringReader(body)) { DateParseHandling = DateParseHandling.None })
                    root = JObject.Load(reader);

                foreach (JObject o in (JArray)root["orders"] ?? new JArray())
                {
                    DateTimeOffset last;
                    bool hasLast = DateTimeOffset.TryParse(o.Value<string>("lastPackedAt"), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.None, out last);
                    list.Add(new UnmarkedOrderItem
                    {
                        OrderId = o.Value<long>("orderId"),
                        OrderCode = o.Value<string>("orderCode"),
                        Boxes = o.Value<int?>("boxes") ?? 0,
                        BoxesPacked = o.Value<int?>("boxesPacked") ?? 0,
                        BoxesInLogiwa = o.Value<int?>("boxesInLogiwa") ?? 0,
                        LastPackedAtLocal = hasLast ? last.LocalDateTime : (DateTime?)null,
                        GaveUp = o.Value<bool?>("gaveUp") ?? false,
                        Attempts = o.Value<int?>("attempts") ?? 0,
                        LastAttemptAtLocal = ParseLocal(o.Value<string>("lastAttemptAt")),
                        ReasonCode = o.Value<string>("reasonCode"),
                        Reason = o.Value<string>("reason")
                    });
                }
                return list;
            }
            catch (Exception ex) when (ex is JsonException || ex is InvalidCastException)
            {
                throw new CmcWebException("The web service answered, but not with an unmarked orders list. Is the web VM updated?", ex);
            }
        }

        /// <summary>POST /api/cmc/orders/mark-retry: gives these orders their SUCCESS marking attempts back. Returns how many were reset.</summary>
        public async Task<int> RetryMarkAsync(IEnumerable<long> orderIds, CancellationToken ct)
        {
            string json = JsonConvert.SerializeObject(new { orderIds = orderIds.ToArray() });
            string body;
            try
            {
                using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                using (var resp = await _http.PostAsync("api/cmc/orders/mark-retry", content, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new CmcWebException(Describe(resp.StatusCode));
                    body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
            catch (CmcWebException) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { throw new CmcWebException("Cannot reach the web service: " + ex.Message, ex, unreachable: true); }

            try { return JObject.Parse(body).Value<int?>("reset") ?? 0; }
            catch (JsonException ex) { throw new CmcWebException("The web service answered, but not with a reset count.", ex); }
        }

        private static string Describe(HttpStatusCode code)
        {
            switch ((int)code)
            {
                case 401: return "The web service refused the API key (401). Check the key in Database settings.";
                case 403: return "The web service refused this PC's address (403).";
                default: return $"The web service answered {(int)code} {code}.";
            }
        }

        public void Dispose() => _http.Dispose();
    }
}
