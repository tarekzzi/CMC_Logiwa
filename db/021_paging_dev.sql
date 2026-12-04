/*
  CMC_Logiwa - paging and sorting for the big lists (DEV)
  The lists are paged by the database: @Offset = first row, @Max = page size, @SortBy / @Desc = the column the user clicked.
  Every list adds a TotalRows column (how many rows match the filters), so the screen can show "Page 3 of 2,400".
  With @Offset = 0, @SortBy = NULL the order is the same as before; @Max alone still works (CSV export asks for everything).
  Sort keys are checked against a fixed list (nothing is built from text), so a wrong key just falls back to the default order.
  Procedures: sp_List_Processed (Overview, Finished boxes), sp_List_Errors, sp_List_History, sp_List_OtherOrders, sp_List_ReleasedScans.
  Nothing is deleted. Safe to re-run. Run with an admin login in SSMS, after 001..020.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ---------- Overview: Finished boxes ---------- */
CREATE OR ALTER PROCEDURE dbo.sp_List_Processed
    @From   datetime2(0),
    @To     datetime2(0),
    @Search nvarchar(100) = NULL,
    @Client nvarchar(50)  = NULL,
    @Status nvarchar(20)  = NULL,
    @Max    int = 500,
    @Offset int           = 0,       -- first row of the page (0-based)
    @SortBy nvarchar(30)  = NULL,    -- a sort key from the list below; NULL = the default order
    @Desc   bit           = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SELECT PackJobID, OrderNumber AS TrackingNumber, OrderCode, ClientCode, OrderStatus,
           At AS FinishedAt, DurationSec, MachineId, ProcessedByUser AS Operator, BoxSizeL, BoxSizeW, BoxSizeH, WeightScale, Archived,
           COUNT(*) OVER () AS TotalRows
    FROM dbo.vw_PackWork
    WHERE At >= @From AND At < @To
      AND (@Client IS NULL OR ClientCode = @Client)
      AND (@Status IS NULL OR OrderStatus = @Status)
      AND (@Search IS NULL OR OrderNumber LIKE N'%' + @Search + N'%' OR OrderCode LIKE N'%' + @Search + N'%'
           OR CAST(PackJobID AS nvarchar(20)) = @Search)
    ORDER BY
        CASE WHEN @SortBy = N'FinishedAt' AND ISNULL(@Desc, 0) = 0 THEN At END ASC,
        CASE WHEN @SortBy = N'FinishedAt' AND @Desc = 1 THEN At END DESC,
        CASE WHEN @SortBy = N'TrackingNumber' AND ISNULL(@Desc, 0) = 0 THEN OrderNumber END ASC,
        CASE WHEN @SortBy = N'TrackingNumber' AND @Desc = 1 THEN OrderNumber END DESC,
        CASE WHEN @SortBy = N'OrderCode' AND ISNULL(@Desc, 0) = 0 THEN OrderCode END ASC,
        CASE WHEN @SortBy = N'OrderCode' AND @Desc = 1 THEN OrderCode END DESC,
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN ClientCode END DESC,
        CASE WHEN @SortBy = N'Status' AND ISNULL(@Desc, 0) = 0 THEN OrderStatus END ASC,
        CASE WHEN @SortBy = N'Status' AND @Desc = 1 THEN OrderStatus END DESC,
        CASE WHEN @SortBy = N'Duration' AND ISNULL(@Desc, 0) = 0 THEN DurationSec END ASC,
        CASE WHEN @SortBy = N'Duration' AND @Desc = 1 THEN DurationSec END DESC,
        CASE WHEN @SortBy = N'Size' AND ISNULL(@Desc, 0) = 0 THEN CAST(BoxSizeL AS bigint) * BoxSizeW * BoxSizeH END ASC,
        CASE WHEN @SortBy = N'Size' AND @Desc = 1 THEN CAST(BoxSizeL AS bigint) * BoxSizeW * BoxSizeH END DESC,
        CASE WHEN @SortBy = N'Weight' AND ISNULL(@Desc, 0) = 0 THEN WeightScale END ASC,
        CASE WHEN @SortBy = N'Weight' AND @Desc = 1 THEN WeightScale END DESC,
        CASE WHEN @SortBy = N'MachineId' AND ISNULL(@Desc, 0) = 0 THEN MachineId END ASC,
        CASE WHEN @SortBy = N'MachineId' AND @Desc = 1 THEN MachineId END DESC,
        CASE WHEN @SortBy = N'Operator' AND ISNULL(@Desc, 0) = 0 THEN ProcessedByUser END ASC,
        CASE WHEN @SortBy = N'Operator' AND @Desc = 1 THEN ProcessedByUser END DESC,
        At DESC, PackJobID DESC
    OFFSET @Offset ROWS FETCH NEXT @Max ROWS ONLY;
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
    @Desc   bit           = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    ;WITH Err AS (
        SELECT PackJobID, JobNumber, OrderNumber, OrderCode, ClientCode, OrderStatus, ProcessStartedDateTime, ProcessCompletedDateTime, JobCreatedDateTime, JobCreatedUtc, LogiwaCreatedUtc,
               BoxEventID, BoxEventText, BoxIssueComment, BoxSizeL, BoxSizeW, BoxSizeH, WeightScale, MachineId, ProcessedByUser,
               IsCurrent, CAST(0 AS bit) AS Archived
        FROM dbo.PackJob
        WHERE OrderStatus IN (N'Failed', N'Removed')
        UNION ALL
        SELECT PackJobID, JobNumber, OrderNumber, OrderCode, ClientCode, OrderStatus, ProcessStartedDateTime, ProcessCompletedDateTime, JobCreatedDateTime, JobCreatedUtc, LogiwaCreatedUtc,
               BoxEventID, BoxEventText, BoxIssueComment, BoxSizeL, BoxSizeW, BoxSizeH, WeightScale, MachineId, ProcessedByUser,
               IsCurrent, CAST(1 AS bit)
        FROM dbo.PackJobArchive
        WHERE OrderStatus IN (N'Failed', N'Removed')
    ), Timed AS (
        SELECT *, COALESCE(ProcessCompletedDateTime, ProcessStartedDateTime, JobCreatedDateTime) AS EventAt FROM Err
    ), Res AS (
        SELECT
            t.PackJobID, t.OrderNumber AS TrackingNumber, t.JobNumber, t.OrderCode, t.ClientCode, t.OrderStatus, t.EventAt, t.JobCreatedDateTime AS ReceivedAt, t.JobCreatedUtc AS ReceivedUtc, t.LogiwaCreatedUtc AS LogiwaAt,
            t.BoxEventID AS EventCode,
            COALESCE(NULLIF(t.BoxEventText, N''), NULLIF(t.BoxIssueComment, N''),
                     (SELECT TOP (1) e.Detail FROM dbo.PackJobEvent e
                      WHERE e.PackJobID = t.PackJobID AND e.EventType IN (N'ACK', N'PRN', N'LAB', N'END', N'REM')
                      ORDER BY e.EventId DESC),
                     N'No reason was recorded') AS Reason,
            t.BoxIssueComment AS Note,
            t.BoxSizeL AS LengthMm, t.BoxSizeW AS WidthMm, t.BoxSizeH AS HeightMm, t.WeightScale AS WeightG,
            t.MachineId, t.ProcessedByUser AS Operator, t.IsCurrent, t.Archived
        FROM Timed t
        WHERE (@Search IS NULL OR t.OrderNumber LIKE N'%' + @Search + N'%' OR t.JobNumber LIKE N'%' + @Search + N'%' OR t.OrderCode LIKE N'%' + @Search + N'%')
          AND (@From IS NULL OR t.EventAt >= @From)
          AND (@To   IS NULL OR t.EventAt <  @To)
          AND (@Client IS NULL OR t.ClientCode = @Client)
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

/* ---------- History: CMC boxes ---------- */
CREATE OR ALTER PROCEDURE dbo.sp_List_History
    @Search        nvarchar(100) = NULL,
    @From          datetime2(0)  = NULL,
    @To            datetime2(0)  = NULL,
    @MachineResult nvarchar(20)  = NULL,
    @LogiwaState   nvarchar(20)  = NULL,
    @DiffOnly      bit           = 0,
    @Max           int           = 1000,
    @Client        nvarchar(50)  = NULL,
    @Offset int           = 0,       -- first row of the page (0-based)
    @SortBy nvarchar(30)  = NULL,    -- a sort key from the list below; NULL = the default order
    @Desc   bit           = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    ;WITH Res AS (
        SELECT h.*, rel.ReleasedBy, rel.ReleasedAt
        FROM dbo.vw_History h
        OUTER APPLY (SELECT TOP (1) w.ReleasedBy, w.ReleasedAt FROM dbo.WrongScan w
                     WHERE w.ScannedValue = h.TrackingNumber AND w.Status = N'Released'
                     ORDER BY w.ReleasedAt DESC, w.WrongScanID DESC) rel
        WHERE (@Search IS NULL OR h.TrackingNumber LIKE N'%' + @Search + N'%' OR h.JobNumber LIKE N'%' + @Search + N'%'
                               OR h.OrderCode LIKE N'%' + @Search + N'%' OR h.ClientCode LIKE N'%' + @Search + N'%'
                               OR EXISTS (SELECT 1 FROM dbo.ClientName n WHERE n.ClientCode = h.ClientCode AND n.ClientName LIKE N'%' + @Search + N'%'))
          AND (@From IS NULL OR h.ReceivedAt >= @From)
          AND (@To   IS NULL OR h.ReceivedAt <  @To)
          AND (@Client IS NULL OR h.ClientCode = @Client)
          AND (@MachineResult IS NULL OR h.MachineResult = @MachineResult)
          AND (@LogiwaState   IS NULL OR h.LogiwaState   = @LogiwaState)
          AND (@DiffOnly = 0 OR h.Difference <> N'')
    )
    SELECT *, COUNT(*) OVER () AS TotalRows
    FROM Res
    ORDER BY
        CASE WHEN @SortBy = N'ReceivedAt' AND ISNULL(@Desc, 0) = 0 THEN ReceivedAt END ASC,
        CASE WHEN @SortBy = N'ReceivedAt' AND @Desc = 1 THEN ReceivedAt END DESC,
        CASE WHEN @SortBy = N'TrackingNumber' AND ISNULL(@Desc, 0) = 0 THEN TrackingNumber END ASC,
        CASE WHEN @SortBy = N'TrackingNumber' AND @Desc = 1 THEN TrackingNumber END DESC,
        CASE WHEN @SortBy = N'OrderCode' AND ISNULL(@Desc, 0) = 0 THEN OrderCode END ASC,
        CASE WHEN @SortBy = N'OrderCode' AND @Desc = 1 THEN OrderCode END DESC,
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN ClientCode END DESC,
        CASE WHEN @SortBy = N'MachineResult' AND ISNULL(@Desc, 0) = 0 THEN MachineResult END ASC,
        CASE WHEN @SortBy = N'MachineResult' AND @Desc = 1 THEN MachineResult END DESC,
        CASE WHEN @SortBy = N'LogiwaStatus' AND ISNULL(@Desc, 0) = 0 THEN LogiwaStatus END ASC,
        CASE WHEN @SortBy = N'LogiwaStatus' AND @Desc = 1 THEN LogiwaStatus END DESC,
        CASE WHEN @SortBy = N'Difference' AND ISNULL(@Desc, 0) = 0 THEN Difference END ASC,
        CASE WHEN @SortBy = N'Difference' AND @Desc = 1 THEN Difference END DESC,
        CASE WHEN @SortBy = N'ReceivedUtc' AND ISNULL(@Desc, 0) = 0 THEN ReceivedUtc END ASC,
        CASE WHEN @SortBy = N'ReceivedUtc' AND @Desc = 1 THEN ReceivedUtc END DESC,
        CASE WHEN @SortBy = N'LogiwaAt' AND ISNULL(@Desc, 0) = 0 THEN LogiwaAt END ASC,
        CASE WHEN @SortBy = N'LogiwaAt' AND @Desc = 1 THEN LogiwaAt END DESC,
        CASE WHEN @SortBy = N'CompletedAt' AND ISNULL(@Desc, 0) = 0 THEN CompletedAt END ASC,
        CASE WHEN @SortBy = N'CompletedAt' AND @Desc = 1 THEN CompletedAt END DESC,
        CASE WHEN @SortBy = N'Size' AND ISNULL(@Desc, 0) = 0 THEN CAST(LengthMm AS bigint) * WidthMm * HeightMm END ASC,
        CASE WHEN @SortBy = N'Size' AND @Desc = 1 THEN CAST(LengthMm AS bigint) * WidthMm * HeightMm END DESC,
        CASE WHEN @SortBy = N'MachineId' AND ISNULL(@Desc, 0) = 0 THEN MachineId END ASC,
        CASE WHEN @SortBy = N'MachineId' AND @Desc = 1 THEN MachineId END DESC,
        CASE WHEN @SortBy = N'Operator' AND ISNULL(@Desc, 0) = 0 THEN Operator END ASC,
        CASE WHEN @SortBy = N'Operator' AND @Desc = 1 THEN Operator END DESC,
        CASE WHEN @SortBy = N'ReleasedBy' AND ISNULL(@Desc, 0) = 0 THEN ReleasedBy END ASC,
        CASE WHEN @SortBy = N'ReleasedBy' AND @Desc = 1 THEN ReleasedBy END DESC,
        CASE WHEN @SortBy = N'ReleasedAt' AND ISNULL(@Desc, 0) = 0 THEN ReleasedAt END ASC,
        CASE WHEN @SortBy = N'ReleasedAt' AND @Desc = 1 THEN ReleasedAt END DESC,
        ReceivedAt DESC, PackJobID DESC
    OFFSET @Offset ROWS FETCH NEXT @Max ROWS ONLY;
END
GO

/* ---------- History: other orders ---------- */
CREATE OR ALTER PROCEDURE dbo.sp_List_OtherOrders
    @Search nvarchar(100) = NULL,
    @From   datetime2(0)  = NULL,
    @To     datetime2(0)  = NULL,
    @Max    int           = 1000,
    @Client nvarchar(50)  = NULL,
    @Offset int           = 0,       -- first row of the page (0-based)
    @SortBy nvarchar(30)  = NULL,    -- a sort key from the list below; NULL = the default order
    @Desc   bit           = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');
    DECLARE @tzMinutes int = DATEDIFF(MINUTE, GETUTCDATE(), GETDATE());

    SELECT o.OrderCode, o.ClientCode, o.OrderType, o.WarehouseCode, o.LogiwaStatus,
           o.FirstSeenUtc, o.StatusUtc,
           DATEADD(MINUTE, @tzMinutes, o.FirstSeenUtc) AS FirstSeenLocal,
           DATEADD(MINUTE, @tzMinutes, o.StatusUtc)    AS StatusLocal,
           COUNT(*) OVER () AS TotalRows
    FROM dbo.OtherOrder o
    WHERE (@Search IS NULL OR o.OrderCode LIKE N'%' + @Search + N'%' OR o.ClientCode LIKE N'%' + @Search + N'%' OR o.OrderType LIKE N'%' + @Search + N'%'
                           OR EXISTS (SELECT 1 FROM dbo.ClientName n WHERE n.ClientCode = o.ClientCode AND n.ClientName LIKE N'%' + @Search + N'%'))
      AND (@From IS NULL OR DATEADD(MINUTE, @tzMinutes, o.FirstSeenUtc) >= @From)
      AND (@To   IS NULL OR DATEADD(MINUTE, @tzMinutes, o.FirstSeenUtc) <  @To)
      AND (@Client IS NULL OR o.ClientCode = @Client)
    ORDER BY
        CASE WHEN @SortBy = N'FirstSeen' AND ISNULL(@Desc, 0) = 0 THEN o.FirstSeenUtc END ASC,
        CASE WHEN @SortBy = N'FirstSeen' AND @Desc = 1 THEN o.FirstSeenUtc END DESC,
        CASE WHEN @SortBy = N'OrderCode' AND ISNULL(@Desc, 0) = 0 THEN o.OrderCode END ASC,
        CASE WHEN @SortBy = N'OrderCode' AND @Desc = 1 THEN o.OrderCode END DESC,
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN o.ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN o.ClientCode END DESC,
        CASE WHEN @SortBy = N'OrderType' AND ISNULL(@Desc, 0) = 0 THEN o.OrderType END ASC,
        CASE WHEN @SortBy = N'OrderType' AND @Desc = 1 THEN o.OrderType END DESC,
        CASE WHEN @SortBy = N'WarehouseCode' AND ISNULL(@Desc, 0) = 0 THEN o.WarehouseCode END ASC,
        CASE WHEN @SortBy = N'WarehouseCode' AND @Desc = 1 THEN o.WarehouseCode END DESC,
        CASE WHEN @SortBy = N'LogiwaStatus' AND ISNULL(@Desc, 0) = 0 THEN o.LogiwaStatus END ASC,
        CASE WHEN @SortBy = N'LogiwaStatus' AND @Desc = 1 THEN o.LogiwaStatus END DESC,
        CASE WHEN @SortBy = N'StatusChanged' AND ISNULL(@Desc, 0) = 0 THEN o.StatusUtc END ASC,
        CASE WHEN @SortBy = N'StatusChanged' AND @Desc = 1 THEN o.StatusUtc END DESC,
        o.FirstSeenUtc DESC, o.OrderCode
    OFFSET @Offset ROWS FETCH NEXT @Max ROWS ONLY;
END
GO

/* ---------- History: released from Not CMC ---------- */
CREATE OR ALTER PROCEDURE dbo.sp_List_ReleasedScans
    @Search nvarchar(100) = NULL,
    @From   datetime2(0)  = NULL,
    @To     datetime2(0)  = NULL,
    @Max    int           = 1000,
    @Client nvarchar(50)  = NULL,
    @Offset int           = 0,       -- first row of the page (0-based)
    @SortBy nvarchar(30)  = NULL,    -- a sort key from the list below; NULL = the default order
    @Desc   bit           = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    ;WITH Rel AS (
        SELECT w.WrongScanID, w.ScannedAt, w.ScannedValue, w.MachineId, w.ScannedBy, w.ReleasedBy, w.ReleasedAt,
               ROW_NUMBER() OVER (PARTITION BY w.ScannedValue, w.ReleasedAt ORDER BY w.ScannedAt, w.WrongScanID) AS rn
        FROM dbo.WrongScan w
        WHERE w.Status = N'Released'
    ), Res AS (
        SELECT r.WrongScanID, r.ScannedAt, r.ScannedValue, r.MachineId, r.ScannedBy, r.ReleasedBy, r.ReleasedAt,
               COALESCE(h.OrderCode, o.OrderCode) AS OrderCode,
               COALESCE(h.ClientCode, o.ClientCode) AS ClientCode,
               o.OrderType,
               COALESCE(h.LogiwaStatus, o.LogiwaStatus) AS LogiwaStatus,
               COALESCE(h.MachineResult, N'NotPacked') AS MachineResult,
               h.CompletedAt
        FROM Rel r
        LEFT JOIN dbo.OtherOrderTracking t ON t.TrackingNumber = r.ScannedValue
        LEFT JOIN dbo.OtherOrder o ON o.ShipmentIdentifier = t.ShipmentIdentifier
        OUTER APPLY (SELECT TOP (1) x.OrderCode, x.ClientCode, x.LogiwaStatus, x.MachineResult, x.CompletedAt
                     FROM dbo.vw_History x WHERE x.TrackingNumber = r.ScannedValue
                     ORDER BY x.ReceivedAt DESC, x.PackJobID DESC) h
        WHERE r.rn = 1
          AND (@Search IS NULL OR r.ScannedValue LIKE N'%' + @Search + N'%' OR COALESCE(h.OrderCode, o.OrderCode) LIKE N'%' + @Search + N'%'
                               OR r.ReleasedBy LIKE N'%' + @Search + N'%' OR COALESCE(h.ClientCode, o.ClientCode) LIKE N'%' + @Search + N'%'
                               OR EXISTS (SELECT 1 FROM dbo.ClientName n WHERE n.ClientCode = COALESCE(h.ClientCode, o.ClientCode) AND n.ClientName LIKE N'%' + @Search + N'%'))
          AND (@From IS NULL OR r.ReleasedAt >= @From)
          AND (@To   IS NULL OR r.ReleasedAt <  @To)
          AND (@Client IS NULL OR COALESCE(h.ClientCode, o.ClientCode) = @Client)
    )
    SELECT *, COUNT(*) OVER () AS TotalRows
    FROM Res
    ORDER BY
        CASE WHEN @SortBy = N'ReleasedAt' AND ISNULL(@Desc, 0) = 0 THEN ReleasedAt END ASC,
        CASE WHEN @SortBy = N'ReleasedAt' AND @Desc = 1 THEN ReleasedAt END DESC,
        CASE WHEN @SortBy = N'ReleasedBy' AND ISNULL(@Desc, 0) = 0 THEN ReleasedBy END ASC,
        CASE WHEN @SortBy = N'ReleasedBy' AND @Desc = 1 THEN ReleasedBy END DESC,
        CASE WHEN @SortBy = N'ScannedValue' AND ISNULL(@Desc, 0) = 0 THEN ScannedValue END ASC,
        CASE WHEN @SortBy = N'ScannedValue' AND @Desc = 1 THEN ScannedValue END DESC,
        CASE WHEN @SortBy = N'OrderCode' AND ISNULL(@Desc, 0) = 0 THEN OrderCode END ASC,
        CASE WHEN @SortBy = N'OrderCode' AND @Desc = 1 THEN OrderCode END DESC,
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN ClientCode END DESC,
        CASE WHEN @SortBy = N'OrderType' AND ISNULL(@Desc, 0) = 0 THEN OrderType END ASC,
        CASE WHEN @SortBy = N'OrderType' AND @Desc = 1 THEN OrderType END DESC,
        CASE WHEN @SortBy = N'MachineResult' AND ISNULL(@Desc, 0) = 0 THEN MachineResult END ASC,
        CASE WHEN @SortBy = N'MachineResult' AND @Desc = 1 THEN MachineResult END DESC,
        CASE WHEN @SortBy = N'LogiwaStatus' AND ISNULL(@Desc, 0) = 0 THEN LogiwaStatus END ASC,
        CASE WHEN @SortBy = N'LogiwaStatus' AND @Desc = 1 THEN LogiwaStatus END DESC,
        CASE WHEN @SortBy = N'CompletedAt' AND ISNULL(@Desc, 0) = 0 THEN CompletedAt END ASC,
        CASE WHEN @SortBy = N'CompletedAt' AND @Desc = 1 THEN CompletedAt END DESC,
        CASE WHEN @SortBy = N'ScannedAt' AND ISNULL(@Desc, 0) = 0 THEN ScannedAt END ASC,
        CASE WHEN @SortBy = N'ScannedAt' AND @Desc = 1 THEN ScannedAt END DESC,
        CASE WHEN @SortBy = N'ScannedBy' AND ISNULL(@Desc, 0) = 0 THEN ScannedBy END ASC,
        CASE WHEN @SortBy = N'ScannedBy' AND @Desc = 1 THEN ScannedBy END DESC,
        CASE WHEN @SortBy = N'MachineId' AND ISNULL(@Desc, 0) = 0 THEN MachineId END ASC,
        CASE WHEN @SortBy = N'MachineId' AND @Desc = 1 THEN MachineId END DESC,
        ReleasedAt DESC, WrongScanID DESC
    OFFSET @Offset ROWS FETCH NEXT @Max ROWS ONLY;
END
GO
