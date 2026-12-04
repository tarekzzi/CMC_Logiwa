/*
  CMC_Logiwa - scans of orders that are NOT for the CMC: refused, listed under Wrong scans, released by an operator (DEV)
  - dbo.OtherOrderTracking: the tracking numbers of other-type orders (sent by the web service with each order; filled by sp_Other_Upsert, re-created here).
  - dbo.WrongScan: one row per refused scan (Open until someone releases it; who and when are recorded).
  - sp_ENQ_Get_Data (the 014 version plus the block marked NOT A CMC ORDER): a scan of such a tracking number is refused with
    "Not a CMC order, check Logiwa" and a Wrong scan row is added. Everything else in the procedure is unchanged.
  - sp_WrongScan_AddFromRequest: the first scan of a never-seen parcel answered "not found"; when the web service later says "not a CMC order" this adds its row.
  - sp_WrongScan_List / sp_WrongScan_Release: the list for the Wrong scans tab and the release (any operator). Releasing one scan releases every open row of the
    same scanned value.
  Nothing existing is deleted. Safe to re-run. Run with an admin login in SSMS, after 001..018.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.OtherOrderTracking', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OtherOrderTracking
    (
        TrackingNumber     nvarchar(100) NOT NULL CONSTRAINT PK_OtherOrderTracking PRIMARY KEY,
        ShipmentIdentifier nvarchar(64)  NOT NULL
    );
    CREATE INDEX IX_OtherOrderTracking_Shipment ON dbo.OtherOrderTracking (ShipmentIdentifier);
END
GO

IF COL_LENGTH(N'dbo.OtherOrderTracking', N'ReleasedAt') IS NULL
    ALTER TABLE dbo.OtherOrderTracking ADD ReleasedAt datetime2(0) NULL;     -- set when an operator released it: the machine accepts it from then on
GO
IF COL_LENGTH(N'dbo.LabelRequest', N'Forced') IS NULL
    ALTER TABLE dbo.LabelRequest ADD Forced bit NOT NULL CONSTRAINT DF_LabelRequest_Forced DEFAULT (0);   -- 1 = the web service must fetch it although the order is not of the CMC type
GO

IF OBJECT_ID(N'dbo.WrongScan', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.WrongScan
    (
        WrongScanID  int IDENTITY(1,1) NOT NULL CONSTRAINT PK_WrongScan PRIMARY KEY,
        ScannedAt    datetime2(0)  NOT NULL CONSTRAINT DF_WrongScan_At DEFAULT (SYSDATETIME()),
        ScannedValue nvarchar(100) NOT NULL,
        Reason       nvarchar(20)  NOT NULL,                       -- NotCmc
        MachineId    nvarchar(20)  NULL,
        ScannedBy    nvarchar(50)  NULL,
        Status       nvarchar(10)  NOT NULL CONSTRAINT DF_WrongScan_Status DEFAULT (N'Open'),   -- Open / Released
        ReleasedBy   nvarchar(50)  NULL,
        ReleasedAt   datetime2(0)  NULL
    );
    CREATE INDEX IX_WrongScan_Status ON dbo.WrongScan (Status, ScannedAt);
    CREATE INDEX IX_WrongScan_Value  ON dbo.WrongScan (ScannedValue);
END
GO

/* The page of other-type orders from the web service, now with their tracking numbers (017 version plus the lines marked TRACKING). */
CREATE OR ALTER PROCEDURE dbo.sp_Other_Upsert
    @Json nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @in TABLE
    (
        SyncSeq bigint NOT NULL, ShipmentIdentifier nvarchar(64) NOT NULL, OrderCode nvarchar(100) NOT NULL, ClientCode nvarchar(50) NULL,
        ClientName nvarchar(200) NULL, OrderType nvarchar(200) NULL, WarehouseCode nvarchar(100) NULL, LogiwaStatus nvarchar(100) NULL,
        FirstSeenUtc datetime2(0) NULL, StatusUtc datetime2(0) NULL
    );

    INSERT @in
    SELECT SyncSeq, ShipmentIdentifier, OrderCode, NULLIF(LTRIM(RTRIM(ClientCode)), N''), NULLIF(LTRIM(RTRIM(ClientName)), N''), OrderType, WarehouseCode, LogiwaStatus,
           CAST(TRY_CAST(FirstSeenText AS datetimeoffset(0)) AT TIME ZONE N'UTC' AS datetime2(0)),
           CAST(TRY_CAST(StatusText AS datetimeoffset(0)) AT TIME ZONE N'UTC' AS datetime2(0))
    FROM (
        SELECT j.SyncSeq, j.ShipmentIdentifier, j.OrderCode, j.ClientCode, j.ClientName, j.OrderType, j.WarehouseCode, j.LogiwaStatus, j.FirstSeenText, j.StatusText,
               ROW_NUMBER() OVER (PARTITION BY j.ShipmentIdentifier ORDER BY j.SyncSeq DESC) AS rn
        FROM OPENJSON(@Json) WITH (
            SyncSeq            bigint        '$.syncSeq',
            ShipmentIdentifier nvarchar(64)  '$.shipmentIdentifier',
            OrderCode          nvarchar(100) '$.orderCode',
            ClientCode         nvarchar(50)  '$.clientCode',
            ClientName         nvarchar(200) '$.clientName',
            OrderType          nvarchar(200) '$.orderType',
            WarehouseCode      nvarchar(100) '$.warehouseCode',
            LogiwaStatus       nvarchar(100) '$.status',
            FirstSeenText      nvarchar(40)  '$.firstSeenAt',
            StatusText         nvarchar(40)  '$.statusAt'
        ) AS j
        WHERE NULLIF(LTRIM(RTRIM(j.ShipmentIdentifier)), N'') IS NOT NULL AND NULLIF(LTRIM(RTRIM(j.OrderCode)), N'') IS NOT NULL
    ) AS x
    WHERE rn = 1;

    MERGE dbo.ClientName AS t
    USING (SELECT ClientCode, ClientName FROM @in WHERE ClientCode IS NOT NULL AND ClientName IS NOT NULL) AS s
       ON t.ClientCode = s.ClientCode
    WHEN MATCHED AND t.ClientName <> s.ClientName THEN UPDATE SET ClientName = s.ClientName, UpdatedAt = SYSDATETIME()
    WHEN NOT MATCHED THEN INSERT (ClientCode, ClientName) VALUES (s.ClientCode, s.ClientName);

    DECLARE @updated int = 0, @inserted int = 0;

    UPDATE o SET OrderCode = i.OrderCode, ClientCode = COALESCE(i.ClientCode, o.ClientCode), OrderType = COALESCE(i.OrderType, o.OrderType),
                 WarehouseCode = COALESCE(i.WarehouseCode, o.WarehouseCode), LogiwaStatus = i.LogiwaStatus,
                 FirstSeenUtc = COALESCE(o.FirstSeenUtc, i.FirstSeenUtc), StatusUtc = COALESCE(i.StatusUtc, o.StatusUtc),
                 SyncSeq = i.SyncSeq, UpdatedAt = SYSDATETIME()
    FROM dbo.OtherOrder o JOIN @in i ON i.ShipmentIdentifier = o.ShipmentIdentifier
    WHERE o.SyncSeq < i.SyncSeq;
    SET @updated = @@ROWCOUNT;

    INSERT dbo.OtherOrder (ShipmentIdentifier, OrderCode, ClientCode, OrderType, WarehouseCode, LogiwaStatus, FirstSeenUtc, StatusUtc, SyncSeq)
    SELECT i.ShipmentIdentifier, i.OrderCode, i.ClientCode, i.OrderType, i.WarehouseCode, i.LogiwaStatus, i.FirstSeenUtc, i.StatusUtc, i.SyncSeq
    FROM @in i WHERE NOT EXISTS (SELECT 1 FROM dbo.OtherOrder o WHERE o.ShipmentIdentifier = i.ShipmentIdentifier);
    SET @inserted = @@ROWCOUNT;

    -- TRACKING: the tracking numbers of these orders (from every order of the page, also the ones that only gained a tracking number)
    INSERT dbo.OtherOrderTracking (TrackingNumber, ShipmentIdentifier)
    SELECT DISTINCT LEFT(LTRIM(RTRIM(t.[value])), 100), j.ShipmentIdentifier
    FROM OPENJSON(@Json) WITH (ShipmentIdentifier nvarchar(64) '$.shipmentIdentifier', Trackings nvarchar(max) '$.trackingNumbers' AS JSON) AS j
    CROSS APPLY OPENJSON(j.Trackings) AS t
    WHERE NULLIF(LTRIM(RTRIM(t.[value])), N'') IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.OtherOrderTracking x WHERE x.TrackingNumber = LEFT(LTRIM(RTRIM(t.[value])), 100));

    SELECT @inserted AS Inserted, @updated AS Updated;
END
GO

/* ENQ: the 014 version plus the block NOT A CMC ORDER. */
CREATE OR ALTER PROCEDURE dbo.sp_ENQ_Get_Data
    @Barcode   nvarchar(100),
    @Counter   nvarchar(20) = NULL,
    @MachineId nvarchar(20) = NULL,
    @User      nvarchar(50) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @bc nvarchar(50) = LEFT(LTRIM(RTRIM(ISNULL(@Barcode, N''))), 50);
    DECLARE @claimed TABLE(PackJobID int, MatchLab nvarchar(100));

    UPDATE TOP (1) dbo.PackJob
    SET OrderStatus = N'InProgress', ProcessStartedDateTime = SYSDATETIME(),
        PackID = LEFT(@Counter, 20), MachineId = @MachineId, ProcessedByUser = @User,
        ScannedValue = LEFT(LTRIM(RTRIM(ISNULL(@Barcode, N''))), 100)   -- the value that was scanned
    OUTPUT inserted.PackJobID, inserted.MatchLab INTO @claimed
    WHERE OrderNumber = @bc AND IsCurrent = 1 AND OrderStatus = N'Ready';

    IF EXISTS (SELECT 1 FROM @claimed)
    BEGIN
        DECLARE @okId int = (SELECT TOP 1 PackJobID FROM @claimed);
        INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@okId, @bc, N'Scan', @User, @MachineId, N'ENQ ok, counter ' + ISNULL(@Counter, N''));
        SELECT N'OK' AS EnqResult, PackJobID, MatchLab, @bc AS Description FROM @claimed;
        RETURN;
    END

    DECLARE @id int, @status nvarchar(20);
    SELECT TOP 1 @id = PackJobID, @status = OrderStatus
    FROM dbo.PackJob WHERE OrderNumber = @bc AND IsCurrent = 1;

    -- SKU: the scan is not a known tracking number (current or archived). Single item orders can be scanned by their SKU or item barcode:
    -- the OLDEST Ready record with that SKU or barcode. Nothing Ready = NOT_FOUND, and Logiwa is NOT asked (no label request).
    IF @id IS NULL AND @bc <> N'' AND NOT EXISTS (SELECT 1 FROM dbo.PackJobArchive WHERE OrderNumber = @bc)
    BEGIN
        ;WITH c AS (
            SELECT TOP (1) *
            FROM dbo.PackJob WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE (Sku = @bc OR Barcode = @bc) AND IsCurrent = 1 AND OrderStatus = N'Ready'
            ORDER BY PackJobID
        )
        UPDATE c
        SET OrderStatus = N'InProgress', ProcessStartedDateTime = SYSDATETIME(),
            PackID = LEFT(@Counter, 20), MachineId = @MachineId, ProcessedByUser = @User,
            ScannedValue = LEFT(LTRIM(RTRIM(ISNULL(@Barcode, N''))), 100)   -- the SKU or item barcode that was scanned
        OUTPUT inserted.PackJobID, inserted.MatchLab INTO @claimed;

        IF EXISTS (SELECT 1 FROM @claimed)
        BEGIN
            DECLARE @skuId int = (SELECT TOP 1 PackJobID FROM @claimed);
            INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
            SELECT @skuId, p.OrderNumber, N'Scan', @User, @MachineId, LEFT(N'ENQ ok by SKU/barcode ' + @bc + N', counter ' + ISNULL(@Counter, N''), 400)
            FROM dbo.PackJob p WHERE p.PackJobID = @skuId;
            SELECT N'OK' AS EnqResult, PackJobID, MatchLab, @bc AS Description FROM @claimed;
            RETURN;
        END

        IF EXISTS (SELECT 1 FROM dbo.PackJob WHERE (Sku = @bc OR Barcode = @bc) AND IsCurrent = 1)
        BEGIN
            -- a known SKU or barcode, but none of its orders is Ready (all packed, on hold, shipped, label missing ...)
            INSERT dbo.PackJobEvent(OrderNumber, EventType, UserName, MachineId, Detail)
            VALUES (@bc, N'NotFound', @User, @MachineId, N'SKU/barcode scan: no Ready order with this item');
            SELECT N'NOT_FOUND' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
                   N'No ready order for this item' AS Description;
            RETURN;
        END
    END

    IF @id IS NOT NULL AND @status = N'NoLabel'
    BEGIN
        INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@id, @bc, N'NoLabel', @User, @MachineId, N'Scan without label');

        -- one open request per tracking number, and not again within 2 minutes of the last one asked for,
        -- whatever happened to it (Sent, or Done because Logiwa does not know the number)
        IF NOT EXISTS (SELECT 1 FROM dbo.LabelRequest
                       WHERE OrderNumber = @bc
                         AND (Status = N'Pending' OR RequestedAt > DATEADD(MINUTE, -2, SYSDATETIME())))
            INSERT dbo.LabelRequest(OrderNumber, MachineId) VALUES (@bc, @MachineId);

        SELECT N'NO_LABEL' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
               N'No label, try again later' AS Description;
        RETURN;
    END

    -- SHIPPED CHECK: Logiwa says this order is already finished (shipped, delivered, cancelled, deleted)
    IF @id IS NOT NULL AND @status = N'OnHold'
    BEGIN
        INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@id, @bc, N'OnHold', @User, @MachineId, N'Scan of an order on hold in Logiwa');
        SELECT N'ON_HOLD' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
               N'On hold in Logiwa' AS Description;
        RETURN;
    END

    IF @id IS NOT NULL AND @status = N'Cancelled'
    BEGIN
        INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@id, @bc, N'Cancelled', @User, @MachineId, N'Scan of an order cancelled in Logiwa');
        SELECT N'CANCELLED' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
               N'Cancelled in Logiwa' AS Description;
        RETURN;
    END

    IF @id IS NOT NULL AND @status = N'Shipped'
    BEGIN
        INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@id, @bc, N'Shipped', @User, @MachineId, N'Scan of an order already finished in Logiwa');
        SELECT N'SHIPPED' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
               LEFT(N'Logiwa: ' + ISNULL((SELECT LogiwaStatus FROM dbo.PackJob WHERE PackJobID = @id), N'finished'), 40) AS Description;
        RETURN;
    END

    -- FAILED RESCAN: a box the machine reported as Failed is scanned again. The box was not made, so this is not a duplicate: the failed record
    -- is replaced by a new one (the same as a reset) that starts straight away. Not done when Logiwa says the order is shipped, delivered,
    -- cancelled, deleted or on hold, or when there is no label to print: those stay as they were (a reset still checks Logiwa first).
    IF @id IS NOT NULL AND @status = N'Failed'
       AND EXISTS (SELECT 1 FROM dbo.PackJob
                   WHERE PackJobID = @id AND NULLIF(LabelData, N'') IS NOT NULL
                     AND (LogiwaStatus IS NULL
                          OR NOT (LogiwaStatus LIKE N'Cancel%' OR LogiwaStatus = N'Deleted' OR LogiwaStatus IN (N'Shipped', N'Delivered') OR LogiwaStatus LIKE N'%Hold%')))
    BEGIN
        SET XACT_ABORT ON;
        BEGIN TRAN;

        UPDATE dbo.PackJob SET IsCurrent = 0 WHERE PackJobID = @id AND IsCurrent = 1 AND OrderStatus = N'Failed';

        IF @@ROWCOUNT = 1
        BEGIN
            INSERT dbo.PackJob(JobNumber, OrderNumber, MatchLab, ShipmentIdentifier, OrderCode, ClientCode,
                               LabelData, LabelDataLen, OrderStatus, SyncSeq, IsCurrent,
                               ResetFromPackJobID, ResetByUser, ResetAt,
                               LogiwaStatus, LogiwaCheckedAt, Sku, Barcode, LogiwaCreatedUtc,
                               ProcessStartedDateTime, PackID, MachineId, ProcessedByUser, ScannedValue)
            OUTPUT inserted.PackJobID, inserted.MatchLab INTO @claimed
            SELECT JobNumber, OrderNumber, MatchLab, ShipmentIdentifier, OrderCode, ClientCode,
                   LabelData, LabelDataLen, N'InProgress', SyncSeq, 1,
                   PackJobID, @User, SYSDATETIME(),
                   LogiwaStatus, LogiwaCheckedAt, Sku, Barcode, LogiwaCreatedUtc,
                   SYSDATETIME(), LEFT(@Counter, 20), @MachineId, @User, LEFT(LTRIM(RTRIM(ISNULL(@Barcode, N''))), 100)
            FROM dbo.PackJob WHERE PackJobID = @id;

            DECLARE @reId int = (SELECT TOP 1 PackJobID FROM @claimed);
            INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
            VALUES (@reId, @bc, N'Reset', @User, @MachineId, N'Automatic: failed box scanned again (was PackJobID ' + CAST(@id AS nvarchar(20)) + N')');
            INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
            VALUES (@reId, @bc, N'Scan', @User, @MachineId, N'ENQ ok after failed box, counter ' + ISNULL(@Counter, N''));

            COMMIT;
            SELECT N'OK' AS EnqResult, PackJobID, MatchLab, @bc AS Description FROM @claimed;
            RETURN;
        END

        ROLLBACK;   -- another scan changed the record first: carry on as before
    END

    IF @id IS NOT NULL OR EXISTS (SELECT 1 FROM dbo.PackJobArchive WHERE OrderNumber = @bc)
    BEGIN
        INSERT dbo.PackJobEvent(PackJobID, OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@id, @bc, N'Duplicate', @User, @MachineId,
                CASE WHEN @id IS NULL THEN N'Already processed (archived)' ELSE N'Already processed, status ' + @status END);
        SELECT N'DUPLICATE' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
               N'Duplicate' AS Description;
        RETURN;
    END

    -- NOT A CMC ORDER: this tracking number belongs to an order of another Logiwa order type (the web service recorded it). Refused, and listed under Wrong scans
    -- until someone releases it.
    IF @bc <> N'' AND EXISTS (SELECT 1 FROM dbo.OtherOrderTracking WHERE TrackingNumber = @bc AND ReleasedAt IS NULL)
    BEGIN
        INSERT dbo.PackJobEvent(OrderNumber, EventType, UserName, MachineId, Detail)
        VALUES (@bc, N'NotCmc', @User, @MachineId, N'Scan of an order that is not for the CMC');
        IF NOT EXISTS (SELECT 1 FROM dbo.WrongScan WHERE ScannedValue = @bc AND Status = N'Open' AND ScannedAt > DATEADD(SECOND, -30, SYSDATETIME()))
            INSERT dbo.WrongScan(ScannedValue, Reason, MachineId, ScannedBy) VALUES (@bc, N'NotCmc', @MachineId, @User);
        SELECT N'NOT_CMC' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
               N'Not a CMC order, check Logiwa' AS Description;
        RETURN;
    END

    INSERT dbo.PackJobEvent(OrderNumber, EventType, UserName, MachineId, Detail)
    VALUES (@bc, N'NotFound', @User, @MachineId, N'Scan not found');

    -- Ask the web VM to look this tracking number up in Logiwa (one open request per tracking number, and not again
    -- within 2 minutes of the last one sent). A missed webhook is recovered this way.
    -- SKU: a value that is not in our SQL as a tracking number may be a SKU, and a SKU is never looked up in Logiwa. The web VM looks a
    -- request up as a tracking number, so a SKU scan must not create one. Tracking numbers and SKUs cannot be told apart by their form,
    -- so the request is only skipped when this value is a SKU we know (handled above); an unknown value still asks, as before.
    IF @bc <> N'' AND NOT EXISTS (SELECT 1 FROM dbo.LabelRequest
                   WHERE OrderNumber = @bc
                     AND (Status = N'Pending' OR RequestedAt > DATEADD(MINUTE, -2, SYSDATETIME()))) -- also after a closed (Done) request
        INSERT dbo.LabelRequest(OrderNumber, MachineId) VALUES (@bc, @MachineId);
    SELECT N'NOT_FOUND' AS EnqResult, CAST(NULL AS int) AS PackJobID, CAST(NULL AS nvarchar(100)) AS MatchLab,
           N'Not found, try again later' AS Description;
END
GO

/* Same as 002 plus Forced. */
CREATE OR ALTER PROCEDURE dbo.sp_LabelReq_GetNext
    @Max int = 20
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP (@Max) RequestId, OrderNumber AS TrackingNumber, MachineId, RequestedAt, Forced
    FROM dbo.LabelRequest
    WHERE Status = N'Pending' AND (NextAttemptAt IS NULL OR NextAttemptAt <= SYSDATETIME())
    ORDER BY RequestId;
END
GO

/* The web service told us a scanned tracking number belongs to an order that is not for the CMC. The scan itself was answered "not found" (the
   answer came later), so its Wrong scan row is added here. Not added twice for the same scan within a minute. */
CREATE OR ALTER PROCEDURE dbo.sp_WrongScan_AddFromRequest
    @Tracking  nvarchar(100),
    @MachineId nvarchar(20) = NULL,
    @ScannedAt datetime2(0) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Tracking = LEFT(LTRIM(RTRIM(ISNULL(@Tracking, N''))), 100);
    IF @Tracking = N'' RETURN;
    IF EXISTS (SELECT 1 FROM dbo.OtherOrderTracking WHERE TrackingNumber = @Tracking AND ReleasedAt IS NOT NULL) RETURN;   -- already released: not a wrong scan any more
    SET @ScannedAt = ISNULL(@ScannedAt, SYSDATETIME());
    IF NOT EXISTS (SELECT 1 FROM dbo.WrongScan WHERE ScannedValue = @Tracking AND Status = N'Open' AND ABS(DATEDIFF(SECOND, ScannedAt, @ScannedAt)) < 60)
        INSERT dbo.WrongScan(ScannedAt, ScannedValue, Reason, MachineId, ScannedBy)
        VALUES (@ScannedAt, @Tracking, N'NotCmc', @MachineId,
                (SELECT TOP 1 UserName FROM dbo.PackJobEvent WHERE OrderNumber = @Tracking AND EventType = N'NotFound' ORDER BY EventID DESC));
END
GO

/* @Status: Open, Released or NULL = both. The order, client and type come from the other-type order record when this PC has it. */
CREATE OR ALTER PROCEDURE dbo.sp_WrongScan_List
    @Status nvarchar(10)  = N'Open',
    @From   datetime2(0)  = NULL,
    @To     datetime2(0)  = NULL,
    @Max    int           = 1000
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP (@Max)
           w.WrongScanID, w.ScannedAt, w.ScannedValue, w.Reason, w.MachineId, w.ScannedBy, w.Status, w.ReleasedBy, w.ReleasedAt,
           o.OrderCode, o.ClientCode, o.OrderType, o.LogiwaStatus
    FROM dbo.WrongScan w
    LEFT JOIN dbo.OtherOrderTracking t ON t.TrackingNumber = w.ScannedValue
    LEFT JOIN dbo.OtherOrder o ON o.ShipmentIdentifier = t.ShipmentIdentifier
    WHERE (@Status IS NULL OR w.Status = @Status)
      AND (@From IS NULL OR w.ScannedAt >= @From)
      AND (@To   IS NULL OR w.ScannedAt <  @To)
    ORDER BY w.ScannedAt DESC, w.WrongScanID DESC;
END
GO

/* Any operator may release. Release means the CMC may pack it: every tracking number of that order is released (the machine accepts it from now on),
   all open Wrong scan rows of those numbers are closed with who and when, and a FORCED label request is queued so the web service fetches the
   label although the order is not of the CMC type. The normal sync then brings the label down. Returns how many Wrong scan rows were released. */
CREATE OR ALTER PROCEDURE dbo.sp_WrongScan_Release
    @WrongScanID int,
    @User        nvarchar(50)
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @value nvarchar(100) = (SELECT ScannedValue FROM dbo.WrongScan WHERE WrongScanID = @WrongScanID);
    IF @value IS NULL BEGIN SELECT 0 AS Released; RETURN; END

    DECLARE @nums TABLE (TrackingNumber nvarchar(100) PRIMARY KEY);
    INSERT @nums VALUES (@value);
    INSERT @nums SELECT t2.TrackingNumber FROM dbo.OtherOrderTracking t1
        JOIN dbo.OtherOrderTracking t2 ON t2.ShipmentIdentifier = t1.ShipmentIdentifier
        WHERE t1.TrackingNumber = @value AND t2.TrackingNumber <> @value;

    UPDATE dbo.OtherOrderTracking SET ReleasedAt = SYSDATETIME() WHERE TrackingNumber IN (SELECT TrackingNumber FROM @nums) AND ReleasedAt IS NULL;

    UPDATE dbo.WrongScan SET Status = N'Released', ReleasedBy = @User, ReleasedAt = SYSDATETIME()
    WHERE ScannedValue IN (SELECT TrackingNumber FROM @nums) AND Status = N'Open';
    DECLARE @n int = @@ROWCOUNT;

    -- the scanned number is the one fetched (the web service stores every box of the order with it)
    IF NOT EXISTS (SELECT 1 FROM dbo.LabelRequest WHERE OrderNumber = @value AND Status = N'Pending' AND Forced = 1)
        INSERT dbo.LabelRequest(OrderNumber, MachineId, Forced) VALUES (@value, (SELECT TOP 1 MachineId FROM dbo.WrongScan WHERE WrongScanID = @WrongScanID), 1);

    INSERT dbo.PackJobEvent(OrderNumber, EventType, UserName, Detail)
    VALUES (@value, N'WrongScanReleased', @User, N'Released: not a CMC order, label requested so the CMC can pack it');
    SELECT @n AS Released;
END
GO
