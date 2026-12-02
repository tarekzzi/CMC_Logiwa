/*
  CMC_Logiwa - client names instead of client codes (DEV)
  The screens filtered and listed boxes by the Logiwa client NUMBER (e.g. 1234), which nobody on the floor knows. The web service now sends the client
  NAME with each order ("clientName", the display name Logiwa gives the client). This script:
    - creates dbo.ClientName (client code -> name). It is filled from every synced page, so a client added in Logiwa later appears with its name on its
      first order and a renamed client is updated by its next order. Old boxes get the name as soon as one order of that client arrives.
    - re-creates sp_Sync_UpsertOrders (the 011 version plus the lines marked CLIENTNAME) and adds sp_Client_Names (code, name) for the screens.
    - re-creates sp_List_Errors (now returns ClientCode, filter @Client), sp_List_History and sp_History_Counts (filter @Client; the search box also finds a client by NAME)
      and adds sp_Client_List (the clients of this PC) and sp_Client_ByOrder (client of an order code, for the End of day lists).
  Nothing existing is changed or deleted. A client with no name yet shows its code on the screens. Safe to re-run. Run with an admin login in SSMS, after 001..015.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.ClientName', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ClientName
    (
        ClientCode nvarchar(50)  NOT NULL CONSTRAINT PK_ClientName PRIMARY KEY,
        ClientName nvarchar(200) NOT NULL,
        UpdatedAt  datetime2(0)  NOT NULL CONSTRAINT DF_ClientName_At DEFAULT (SYSDATETIME())
    );
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Sync_UpsertOrders
    @Json   nvarchar(max),
    @MaxSeq bigint
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;

    DECLARE @in TABLE(
        TrackingNumber     nvarchar(50)  NOT NULL PRIMARY KEY,
        SyncSeq            bigint        NOT NULL,
        ShipmentIdentifier nvarchar(64)  NULL,
        OrderCode          nvarchar(100) NULL,
        ClientCode         nvarchar(50)  NULL,
        ClientName         nvarchar(200) NULL,  -- CLIENTNAME
        LabelZpl           nvarchar(max) NULL,
        LogiwaStatus       nvarchar(40)  NULL,
        Kind               nvarchar(10)  NULL,
        Sku                nvarchar(100) NULL,  -- SKU
        Barcode            nvarchar(100) NULL,  -- SKU: item barcode
        LogiwaCreatedUtc   datetime2(0)  NULL   -- DATES: when Logiwa recorded the box (UTC)
    );

    INSERT @in(TrackingNumber, SyncSeq, ShipmentIdentifier, OrderCode, ClientCode, ClientName, LabelZpl, LogiwaStatus, Kind, Sku, Barcode, LogiwaCreatedUtc)
    SELECT TrackingNumber, SyncSeq, ShipmentIdentifier, OrderCode, ClientCode, NULLIF(LTRIM(RTRIM(ClientName)), N''), NULLIF(LabelZpl, N''), LogiwaStatus, Kind,
           NULLIF(LTRIM(RTRIM(Sku)), N''), NULLIF(LTRIM(RTRIM(Barcode)), N''),
           CAST(TRY_CAST(LogiwaCreatedText AS datetimeoffset(0)) AT TIME ZONE N'UTC' AS datetime2(0))
    FROM (
        SELECT j.TrackingNumber, j.SyncSeq, j.ShipmentIdentifier, j.OrderCode, j.ClientCode, j.ClientName, j.LabelZpl, j.LogiwaStatus, j.Kind, j.Sku, j.Barcode, j.LogiwaCreatedText,
               ROW_NUMBER() OVER (PARTITION BY j.TrackingNumber ORDER BY j.SyncSeq DESC) AS rn
        FROM OPENJSON(@Json) WITH (
            SyncSeq            bigint        '$.syncSeq',
            TrackingNumber     nvarchar(50)  '$.trackingNumber',
            ShipmentIdentifier nvarchar(64)  '$.shipmentIdentifier',
            OrderCode          nvarchar(100) '$.orderCode',
            ClientCode         nvarchar(50)  '$.clientCode',
            ClientName         nvarchar(200) '$.clientName',
            LabelZpl           nvarchar(max) '$.labelZpl',
            LogiwaStatus       nvarchar(40)  '$.logiwaStatus',
            Kind               nvarchar(10)  '$.kind',
            Sku                nvarchar(100) '$.sku',
            Barcode            nvarchar(100) '$.barcode',
            LogiwaCreatedText  nvarchar(40)  '$.logiwaCreatedAt'   -- ISO text with an offset; converted to UTC
        ) AS j
        WHERE NULLIF(LTRIM(RTRIM(j.TrackingNumber)), N'') IS NOT NULL
    ) AS x
    WHERE rn = 1;

    DECLARE @updated int = 0, @inserted int = 0;

    -- CLIENTNAME: remember the newest name of every client code in this page (a renamed client is picked up by its next order)
    MERGE dbo.ClientName AS t
    USING (SELECT ClientCode, ClientName FROM (
               SELECT ClientCode, ClientName, ROW_NUMBER() OVER (PARTITION BY ClientCode ORDER BY SyncSeq DESC) AS rn
               FROM @in WHERE NULLIF(LTRIM(RTRIM(ClientCode)), N'') IS NOT NULL AND ClientName IS NOT NULL) q WHERE rn = 1) AS s
       ON t.ClientCode = s.ClientCode
    WHEN MATCHED AND t.ClientName <> s.ClientName THEN UPDATE SET ClientName = s.ClientName, UpdatedAt = SYSDATETIME()
    WHEN NOT MATCHED THEN INSERT (ClientCode, ClientName) VALUES (s.ClientCode, s.ClientName);

    BEGIN TRAN;

    -- existing current rows: refresh identifiers; a label may only be replaced while the carton is not being processed
    UPDATE p SET
        ShipmentIdentifier = COALESCE(i.ShipmentIdentifier, p.ShipmentIdentifier),
        OrderCode          = COALESCE(i.OrderCode, p.OrderCode),
        ClientCode         = COALESCE(i.ClientCode, p.ClientCode),
        SyncSeq            = i.SyncSeq,
        Sku                = COALESCE(i.Sku, p.Sku),         -- SKU
        Barcode            = COALESCE(i.Barcode, p.Barcode), -- SKU: item barcode
        LogiwaCreatedUtc   = COALESCE(i.LogiwaCreatedUtc, p.LogiwaCreatedUtc),   -- DATES
        LabelData    = CASE WHEN p.OrderStatus IN (N'NoLabel', N'Ready', N'OnHold', N'Shipped', N'Cancelled') AND i.LabelZpl IS NOT NULL THEN i.LabelZpl ELSE p.LabelData END,
        LabelDataLen = CASE WHEN p.OrderStatus IN (N'NoLabel', N'Ready', N'OnHold', N'Shipped', N'Cancelled') AND i.LabelZpl IS NOT NULL THEN LEN(i.LabelZpl) ELSE p.LabelDataLen END,
        OrderStatus  = CASE WHEN p.OrderStatus = N'NoLabel' AND i.LabelZpl IS NOT NULL THEN N'Ready' ELSE p.OrderStatus END
    FROM dbo.PackJob p
    JOIN @in i ON i.TrackingNumber = p.OrderNumber
    WHERE p.IsCurrent = 1;
    SET @updated = @@ROWCOUNT;

    -- new orders (never seen locally, not archived); closed / hold ones come without a label and start as Shipped / OnHold
    INSERT dbo.PackJob(JobNumber, OrderNumber, MatchLab, ShipmentIdentifier, OrderCode, ClientCode,
                       LabelData, LabelDataLen, OrderStatus, SyncSeq, IsCurrent, LogiwaStatus, LogiwaCheckedAt, Sku, Barcode, LogiwaCreatedUtc)
    SELECT i.TrackingNumber, i.TrackingNumber, i.TrackingNumber, i.ShipmentIdentifier, i.OrderCode, i.ClientCode,
           i.LabelZpl, LEN(i.LabelZpl),
           CASE WHEN i.Kind = N'cancelled' THEN N'Cancelled'
                WHEN i.Kind = N'closed' THEN N'Shipped'
                WHEN i.Kind = N'hold'   THEN N'OnHold'
                WHEN i.LabelZpl IS NULL THEN N'NoLabel' ELSE N'Ready' END,
           i.SyncSeq, 1, i.LogiwaStatus, CASE WHEN i.LogiwaStatus IS NULL THEN NULL ELSE SYSDATETIME() END, i.Sku, i.Barcode, i.LogiwaCreatedUtc
    FROM @in i
    WHERE NOT EXISTS (SELECT 1 FROM dbo.PackJob p WHERE p.OrderNumber = i.TrackingNumber)
      AND NOT EXISTS (SELECT 1 FROM dbo.PackJobArchive a WHERE a.OrderNumber = i.TrackingNumber);
    SET @inserted = @@ROWCOUNT;

    -- label arrived (or the order is finished / held): close open label requests
    UPDATE r SET Status = N'Done'
    FROM dbo.LabelRequest r
    JOIN dbo.PackJob p ON p.OrderNumber = r.OrderNumber AND p.IsCurrent = 1
    WHERE r.Status IN (N'Pending', N'Sent') AND p.OrderStatus <> N'NoLabel';

    UPDATE dbo.SyncState
    SET LastSyncSeq = CASE WHEN @MaxSeq > LastSyncSeq THEN @MaxSeq ELSE LastSyncSeq END,
        LastPollAt = SYSDATETIME(), LastPollError = NULL
    WHERE Id = 1;

    COMMIT;

    SELECT @inserted AS Inserted, @updated AS Updated;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Client_Names
AS
BEGIN
    SET NOCOUNT ON;
    SELECT ClientCode, ClientName FROM dbo.ClientName;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_List_Errors
    @Search nvarchar(100) = NULL,
    @From   datetime2(0)  = NULL,
    @To     datetime2(0)  = NULL,
    @Max    int           = 500,
    @Client nvarchar(50)  = NULL      -- CLIENTNAME: exact client code, NULL = all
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
    )
    SELECT TOP (@Max)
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
    ORDER BY t.EventAt DESC, t.PackJobID DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_List_History
    @Search        nvarchar(100) = NULL,
    @From          datetime2(0)  = NULL,
    @To            datetime2(0)  = NULL,
    @MachineResult nvarchar(20)  = NULL,
    @LogiwaState   nvarchar(20)  = NULL,
    @DiffOnly      bit           = 0,
    @Max           int           = 1000,
    @Client        nvarchar(50)  = NULL      -- CLIENTNAME: exact client code, NULL = all
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    SELECT TOP (@Max) h.*
    FROM dbo.vw_History h
    WHERE (@Search IS NULL OR h.TrackingNumber LIKE N'%' + @Search + N'%' OR h.JobNumber LIKE N'%' + @Search + N'%'
                           OR h.OrderCode LIKE N'%' + @Search + N'%' OR h.ClientCode LIKE N'%' + @Search + N'%'
                           OR EXISTS (SELECT 1 FROM dbo.ClientName n WHERE n.ClientCode = h.ClientCode AND n.ClientName LIKE N'%' + @Search + N'%'))
      AND (@From IS NULL OR h.ReceivedAt >= @From)
      AND (@To   IS NULL OR h.ReceivedAt <  @To)
      AND (@Client IS NULL OR h.ClientCode = @Client)
      AND (@MachineResult IS NULL OR h.MachineResult = @MachineResult)
      AND (@LogiwaState   IS NULL OR h.LogiwaState   = @LogiwaState)
      AND (@DiffOnly = 0 OR h.Difference <> N'')
    ORDER BY h.ReceivedAt DESC, h.PackJobID DESC;
END
GO

/* The totals for the same filters (the machine result and Logiwa state filters are left out so the whole picture stays visible). */
CREATE OR ALTER PROCEDURE dbo.sp_History_Counts
    @Search nvarchar(100) = NULL,
    @From   datetime2(0)  = NULL,
    @To     datetime2(0)  = NULL,
    @Client nvarchar(50)  = NULL      -- CLIENTNAME
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    SELECT COUNT(*)                                                    AS Total,
           SUM(CASE WHEN h.MachineResult = N'Completed'  THEN 1 ELSE 0 END) AS Completed,
           SUM(CASE WHEN h.MachineResult = N'Failed'     THEN 1 ELSE 0 END) AS Failed,
           SUM(CASE WHEN h.MachineResult = N'Removed'    THEN 1 ELSE 0 END) AS Removed,
           SUM(CASE WHEN h.MachineResult = N'InProgress' THEN 1 ELSE 0 END) AS InProgress,
           SUM(CASE WHEN h.MachineResult = N'NotPacked'  THEN 1 ELSE 0 END) AS NotPacked,
           SUM(CASE WHEN h.LogiwaState = N'Open'      THEN 1 ELSE 0 END) AS LogiwaOpen,
           SUM(CASE WHEN h.LogiwaState = N'Shipped'   THEN 1 ELSE 0 END) AS LogiwaShipped,
           SUM(CASE WHEN h.LogiwaState = N'Cancelled' THEN 1 ELSE 0 END) AS LogiwaCancelled,
           SUM(CASE WHEN h.LogiwaState = N'OnHold'    THEN 1 ELSE 0 END) AS LogiwaOnHold,
           SUM(CASE WHEN h.LogiwaState = N'Unknown'   THEN 1 ELSE 0 END) AS LogiwaUnknown,
           SUM(CASE WHEN h.Difference <> N'' THEN 1 ELSE 0 END)           AS Differences
    FROM dbo.vw_History h
    WHERE (@Search IS NULL OR h.TrackingNumber LIKE N'%' + @Search + N'%' OR h.JobNumber LIKE N'%' + @Search + N'%'
                           OR h.OrderCode LIKE N'%' + @Search + N'%' OR h.ClientCode LIKE N'%' + @Search + N'%'
                           OR EXISTS (SELECT 1 FROM dbo.ClientName n WHERE n.ClientCode = h.ClientCode AND n.ClientName LIKE N'%' + @Search + N'%'))
      AND (@From IS NULL OR h.ReceivedAt >= @From)
      AND (@To   IS NULL OR h.ReceivedAt <  @To)
      AND (@Client IS NULL OR h.ClientCode = @Client);
END
GO

/* Every client that has a box on this PC (current or archived), for the Client drop-downs of Errors, History and End of day. */
CREATE OR ALTER PROCEDURE dbo.sp_Client_List
AS
BEGIN
    SET NOCOUNT ON;
    SELECT ClientCode FROM dbo.PackJob WHERE ClientCode IS NOT NULL AND ClientCode <> N''
    UNION
    SELECT ClientCode FROM dbo.PackJobArchive WHERE ClientCode IS NOT NULL AND ClientCode <> N''
    ORDER BY ClientCode;
END
GO

/* The client of each order, for the End of day lists (the web service knows the order code, this PC knows the client of every box).
   @Orders = JSON array of order codes, e.g. ["SO0001","SO0002"]. */
CREATE OR ALTER PROCEDURE dbo.sp_Client_ByOrder
    @Orders nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT x.OrderCode, MAX(x.ClientCode) AS ClientCode
    FROM (
        SELECT OrderCode, ClientCode FROM dbo.PackJob        WHERE ClientCode IS NOT NULL AND ClientCode <> N'' AND OrderCode IN (SELECT [value] FROM OPENJSON(@Orders))
        UNION ALL
        SELECT OrderCode, ClientCode FROM dbo.PackJobArchive WHERE ClientCode IS NOT NULL AND ClientCode <> N'' AND OrderCode IN (SELECT [value] FROM OPENJSON(@Orders))
    ) x
    GROUP BY x.OrderCode;
END
GO
