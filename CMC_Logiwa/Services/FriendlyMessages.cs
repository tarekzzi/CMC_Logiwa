namespace CMC_Logiwa.Services
{
    /// <summary>
    /// Operators see one of two short messages. The technical text (status codes, exception messages) is never thrown away:
    /// the screens show it behind a "Details" button for the system administrator, and the message log keeps it.
    /// </summary>
    public static class FriendlyMessages
    {
        public const string BackendIssue = "Backend issue. Please ask the system administrator for support.";
        public const string LogiwaIssue = "Logiwa system issue. Please ask the system administrator for support.";

        /// <summary>Logiwa when the problem is about Logiwa (the web VM cannot reach it, or its catch-up with Logiwa fails); everything else is the backend (the web VM or its database, or this PC not reaching it).</summary>
        public static string ForProblem(BackendProblem p) =>
            p.Code == "logiwa" || p.Code == "catchup" ? LogiwaIssue : BackendIssue;

        /// <summary>The short line beside the sync status in the header: the sync talks to the backend only.</summary>
        public static string ForSyncError(string technical) => "Orders are not syncing. " + BackendIssue;
    }
}
