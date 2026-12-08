/*
  CMC_Logiwa - Errors list: error type CMC / Logiwa (DEV)
  The Errors tab lists boxes that failed. Until now they were all CMC problems (the machine failed or removed the box). A box can also be
  a Logiwa problem: the machine packed it fine, but Logiwa rejected the weight and size (no license plate, a unit we do not know). Those
  are not retried at End of day, they are errors, and the Errors tab now says which kind each one is:
  - PackJob / PackJobArchive.LogiwaErrorText, LogiwaErrorAt: set by sp_Errors_MarkLogiwa when the web server has rejected the box for good.
    The box keeps its status (Completed): the machine did its work.
  - sp_List_Errors returns ErrorSource ('CMC' or 'Logiwa') and lists both kinds.
  Safe to re-run. Run with an admin login in SSMS, after 001..022.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'dbo.PackJob', N'LogiwaErrorText') IS NULL
    ALTER TABLE dbo.PackJob ADD LogiwaErrorText nvarchar(300) NULL, LogiwaErrorAt datetime2(0) NULL;
IF COL_LENGTH(N'dbo.PackJob', N'ErrorClearedAt') IS NULL
    ALTER TABLE dbo.PackJob ADD ErrorClearedAt datetime2(0) NULL, ErrorClearedBy nvarchar(50) NULL;
GO
IF COL_LENGTH(N'dbo.PackJobArchive', N'LogiwaErrorText') IS NULL
    ALTER TABLE dbo.PackJobArchive ADD LogiwaErrorText nvarchar(300) NULL, LogiwaErrorAt datetime2(0) NULL;
IF COL_LENGTH(N'dbo.PackJobArchive', N'ErrorClearedAt') IS NULL
    ALTER TABLE dbo.PackJobArchive ADD ErrorClearedAt datetime2(0) NULL, ErrorClearedBy nvarchar(50) NULL;
GO

/* The packing PC calls this when the web server has rejected a box's weight and size for good. */
CREATE OR ALTER PROCEDURE dbo.sp_Errors_MarkLogiwa
    @Tracking  nvarchar(50),
    @PackJobID int,
    @Text      nvarchar(300)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.PackJob
       SET LogiwaErrorText = @Text, LogiwaErrorAt = ISNULL(LogiwaErrorAt, SYSDATETIME())
     WHERE PackJobID = @PackJobID AND OrderNumber = @Tracking AND (LogiwaErrorText IS NULL OR LogiwaErrorText <> @Text);
    SELECT Marked = @@ROWCOUNT;
END
GO

/* ---------- Errors ---------- */
CREATE OR ALTER PROCEDURE dbo.sp_List_Errors
    @Search nvarchar(100) = NULL,
    @From   datetime2(0)  = NULL,
    @To     datetime2(0)  = NULL,
    @Max    int           = 500,
    @Client nvarchar(50)  = NULL,
    @Offset int           = 0,       -- first row of the page (0-based)
    @SortBy nvarchar(30)  = NULL,    -- a sort key from the list below; NULL = the default order
    @Desc   bit           = NULL,
    @ShowCleared bit      = 0        -- 1 = also the errors that were cleared
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    ;WITH Err AS (
        SELECT PackJobID, JobNumber, OrderNumber, OrderCode, ClientCode, OrderStatus, ProcessStartedDateTime, ProcessCompletedDateTime, JobCreatedDateTime, JobCreatedUtc, LogiwaCreatedUtc,
               BoxEventID, BoxEventText, BoxIssueComment, LogiwaErrorText, ErrorClearedAt, BoxSizeL, BoxSizeW, BoxSizeH, WeightScale, MachineId, ProcessedByUser,
               IsCurrent, CAST(0 AS bit) AS Archived
        FROM dbo.PackJob
        WHERE OrderStatus IN (N'Failed', N'Removed') OR LogiwaErrorText IS NOT NULL
        UNION ALL
        SELECT PackJobID, JobNumber, OrderNumber, OrderCode, ClientCode, OrderStatus, ProcessStartedDateTime, ProcessCompletedDateTime, JobCreatedDateTime, JobCreatedUtc, LogiwaCreatedUtc,
               BoxEventID, BoxEventText, BoxIssueComment, LogiwaErrorText, ErrorClearedAt, BoxSizeL, BoxSizeW, BoxSizeH, WeightScale, MachineId, ProcessedByUser,
               IsCurrent, CAST(1 AS bit)
        FROM dbo.PackJobArchive
        WHERE OrderStatus IN (N'Failed', N'Removed') OR LogiwaErrorText IS NOT NULL
    ), Timed AS (
        SELECT *, COALESCE(ProcessCompletedDateTime, ProcessStartedDateTime, JobCreatedDateTime) AS EventAt FROM Err
    ), Res AS (
        SELECT
            t.PackJobID, t.OrderNumber AS TrackingNumber, t.JobNumber, t.OrderCode, t.ClientCode, CASE WHEN t.LogiwaErrorText IS NOT NULL AND t.OrderStatus = N'Completed' THEN N'Logiwa error' ELSE t.OrderStatus END AS OrderStatus,
            CASE WHEN t.LogiwaErrorText IS NOT NULL THEN N'Logiwa' ELSE N'CMC' END AS ErrorSource,
            t.EventAt, t.JobCreatedDateTime AS ReceivedAt, t.JobCreatedUtc AS ReceivedUtc, t.LogiwaCreatedUtc AS LogiwaAt,
            t.BoxEventID AS EventCode,
            COALESCE(NULLIF(t.LogiwaErrorText, N''), NULLIF(t.BoxEventText, N''), NULLIF(t.BoxIssueComment, N''),
                     (SELECT TOP (1) e.Detail FROM dbo.PackJobEvent e
                      WHERE e.PackJobID = t.PackJobID AND e.EventType IN (N'ACK', N'PRN', N'LAB', N'END', N'REM')
                      ORDER BY e.EventId DESC),
                     N'No reason was recorded') AS Reason,
            t.BoxIssueComment AS Note,
            t.BoxSizeL AS LengthMm, t.BoxSizeW AS WidthMm, t.BoxSizeH AS HeightMm, t.WeightScale AS WeightG,
            CAST(CASE WHEN t.ErrorClearedAt IS NULL THEN 0 ELSE 1 END AS bit) AS Cleared,
            t.MachineId, t.ProcessedByUser AS Operator, t.IsCurrent, t.Archived
        FROM Timed t
        WHERE (@Search IS NULL OR t.OrderNumber LIKE N'%' + @Search + N'%' OR t.JobNumber LIKE N'%' + @Search + N'%' OR t.OrderCode LIKE N'%' + @Search + N'%')
          AND (@From IS NULL OR t.EventAt >= @From)
          AND (@To   IS NULL OR t.EventAt <  @To)
          AND (@Client IS NULL OR t.ClientCode = @Client)
          AND (@ShowCleared = 1 OR t.ErrorClearedAt IS NULL)
    )
    SELECT *, COUNT(*) OVER () AS TotalRows
    FROM Res
    ORDER BY
        CASE WHEN @SortBy = N'EventAt' AND ISNULL(@Desc, 0) = 0 THEN EventAt END ASC,
        CASE WHEN @SortBy = N'EventAt' AND @Desc = 1 THEN EventAt END DESC,
        CASE WHEN @SortBy = N'TrackingNumber' AND ISNULL(@Desc, 0) = 0 THEN TrackingNumber END ASC,
        CASE WHEN @SortBy = N'TrackingNumber' AND @Desc = 1 THEN TrackingNumber END DESC,
        CASE WHEN @SortBy = N'OrderCode' AND ISNULL(@Desc, 0) = 0 THEN OrderCode END ASC,
        CASE WHEN @SortBy = N'OrderCode' AND @Desc = 1 THEN OrderCode END DESC,
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN ClientCode END DESC,
        CASE WHEN @SortBy = N'Status' AND ISNULL(@Desc, 0) = 0 THEN OrderStatus END ASC,
        CASE WHEN @SortBy = N'ErrorSource' AND ISNULL(@Desc, 0) = 0 THEN ErrorSource END ASC,
        CASE WHEN @SortBy = N'ErrorSource' AND @Desc = 1 THEN ErrorSource END DESC,
        CASE WHEN @SortBy = N'Status' AND @Desc = 1 THEN OrderStatus END DESC,
        CASE WHEN @SortBy = N'EventCode' AND ISNULL(@Desc, 0) = 0 THEN EventCode END ASC,
        CASE WHEN @SortBy = N'EventCode' AND @Desc = 1 THEN EventCode END DESC,
        CASE WHEN @SortBy = N'ReceivedAt' AND ISNULL(@Desc, 0) = 0 THEN ReceivedAt END ASC,
        CASE WHEN @SortBy = N'ReceivedAt' AND @Desc = 1 THEN ReceivedAt END DESC,
        CASE WHEN @SortBy = N'ReceivedUtc' AND ISNULL(@Desc, 0) = 0 THEN ReceivedUtc END ASC,
        CASE WHEN @SortBy = N'ReceivedUtc' AND @Desc = 1 THEN ReceivedUtc END DESC,
        CASE WHEN @SortBy = N'LogiwaAt' AND ISNULL(@Desc, 0) = 0 THEN LogiwaAt END ASC,
        CASE WHEN @SortBy = N'LogiwaAt' AND @Desc = 1 THEN LogiwaAt END DESC,
        CASE WHEN @SortBy = N'Reason' AND ISNULL(@Desc, 0) = 0 THEN Reason END ASC,
        CASE WHEN @SortBy = N'Reason' AND @Desc = 1 THEN Reason END DESC,
        CASE WHEN @SortBy = N'Size' AND ISNULL(@Desc, 0) = 0 THEN CAST(LengthMm AS bigint) * WidthMm * HeightMm END ASC,
        CASE WHEN @SortBy = N'Size' AND @Desc = 1 THEN CAST(LengthMm AS bigint) * WidthMm * HeightMm END DESC,
        CASE WHEN @SortBy = N'MachineId' AND ISNULL(@Desc, 0) = 0 THEN MachineId END ASC,
        CASE WHEN @SortBy = N'MachineId' AND @Desc = 1 THEN MachineId END DESC,
        CASE WHEN @SortBy = N'Operator' AND ISNULL(@Desc, 0) = 0 THEN Operator END ASC,
        CASE WHEN @SortBy = N'Operator' AND @Desc = 1 THEN Operator END DESC,
        EventAt DESC, PackJobID DESC
    OFFSET @Offset ROWS FETCH NEXT @Max ROWS ONLY;
END
GO

/* Clear errors: the operator has seen them and they need nothing more. Nothing is deleted; "Show cleared" in the Errors tab lists them again.
   @Ids = PackJobIDs separated by commas. */
CREATE OR ALTER PROCEDURE dbo.sp_Errors_Clear
    @Ids  nvarchar(max),
    @User nvarchar(50) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @T TABLE(Id int PRIMARY KEY);
    INSERT INTO @T(Id) SELECT DISTINCT TRY_CONVERT(int, LTRIM(RTRIM(value))) FROM STRING_SPLIT(@Ids, N',') WHERE TRY_CONVERT(int, LTRIM(RTRIM(value))) IS NOT NULL;

    UPDATE p SET ErrorClearedAt = SYSDATETIME(), ErrorClearedBy = @User
      FROM dbo.PackJob p JOIN @T t ON t.Id = p.PackJobID
     WHERE p.ErrorClearedAt IS NULL AND (p.OrderStatus IN (N'Failed', N'Removed') OR p.LogiwaErrorText IS NOT NULL);
    DECLARE @n int = @@ROWCOUNT;

    UPDATE p SET ErrorClearedAt = SYSDATETIME(), ErrorClearedBy = @User
      FROM dbo.PackJobArchive p JOIN @T t ON t.Id = p.PackJobID
     WHERE p.ErrorClearedAt IS NULL AND (p.OrderStatus IN (N'Failed', N'Removed') OR p.LogiwaErrorText IS NOT NULL);
    SELECT Cleared = @n + @@ROWCOUNT;
END
GO

/* The Errors tile on Overview: errors not cleared yet, in total and for today / this week / this month. */
CREATE OR ALTER PROCEDURE dbo.sp_Errors_Counts
    @TodayStart datetime2(0),
    @WeekStart  datetime2(0),
    @MonthStart datetime2(0)
AS
BEGIN
    SET NOCOUNT ON;
    ;WITH E AS (
        SELECT COALESCE(ProcessCompletedDateTime, ProcessStartedDateTime, JobCreatedDateTime) AS At FROM dbo.PackJob
         WHERE ErrorClearedAt IS NULL AND (OrderStatus IN (N'Failed', N'Removed') OR LogiwaErrorText IS NOT NULL)
        UNION ALL
        SELECT COALESCE(ProcessCompletedDateTime, ProcessStartedDateTime, JobCreatedDateTime) FROM dbo.PackJobArchive
         WHERE ErrorClearedAt IS NULL AND (OrderStatus IN (N'Failed', N'Removed') OR LogiwaErrorText IS NOT NULL)
    )
    SELECT Total = COUNT(*),
           Today = ISNULL(SUM(CASE WHEN At >= @TodayStart THEN 1 ELSE 0 END), 0),
           [Week] = ISNULL(SUM(CASE WHEN At >= @WeekStart THEN 1 ELSE 0 END), 0),
           [Month] = ISNULL(SUM(CASE WHEN At >= @MonthStart THEN 1 ELSE 0 END), 0)
    FROM E;
END
GO

/* ---------- End of day: boxes this PC has not been able to send to the web server ---------- */
IF COL_LENGTH(N'dbo.PackJob', N'PushLastAttemptAt') IS NULL
    ALTER TABLE dbo.PackJob ADD PushLastAttemptAt datetime2(0) NULL;
GO

/* Retry forever with backoff 10 s, 20, 40, 80, 160, then every 300 s. Now also stores the time of the last try. */
CREATE OR ALTER PROCEDURE dbo.sp_Outbox_MarkFailed
    @PackJobID int,
    @Error     nvarchar(400)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.PackJob
    SET PushLastError     = LEFT(@Error, 400),
        PushLastAttemptAt = SYSDATETIME(),
        PushNextAt        = DATEADD(SECOND, CASE WHEN PushAttempts >= 5 THEN 300 ELSE 10 * POWER(2, PushAttempts) END, SYSDATETIME()),
        PushAttempts      = PushAttempts + 1
    WHERE PackJobID = @PackJobID;
END
GO

/* Finished boxes still waiting to be sent to the web server (the web server is down or answered with an error). */
CREATE OR ALTER PROCEDURE dbo.sp_Outbox_ListUnsent
AS
BEGIN
    SET NOCOUNT ON;
    SELECT PackJobID, OrderNumber AS TrackingNumber, OrderCode, ClientCode, ProcessCompletedDateTime AS CompletedAt,
           WeightScale AS BoxWeightG, BoxSizeL AS LengthMm, BoxSizeW AS WidthMm, BoxSizeH AS HeightMm,
           PushAttempts, PushLastError, PushLastAttemptAt, PushNextAt
    FROM dbo.PackJob
    WHERE PushStatus = N'Pending'
    ORDER BY ProcessCompletedDateTime DESC, PackJobID DESC;
END
GO

/* "Push everything again": try these boxes at the next sync (within 20 s) instead of waiting for the backoff. @Ids = PackJobIDs separated by commas. */
CREATE OR ALTER PROCEDURE dbo.sp_Outbox_RetryNow
    @Ids nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE p SET PushNextAt = NULL
      FROM dbo.PackJob p
     WHERE p.PushStatus = N'Pending'
       AND p.PackJobID IN (SELECT TRY_CONVERT(int, LTRIM(RTRIM(value))) FROM STRING_SPLIT(@Ids, N','));
    SELECT Retried = @@ROWCOUNT;
END
GO
