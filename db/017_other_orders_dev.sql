/*
  CMC_Logiwa - orders that are NOT for the CMC (DEV)
  Logiwa orders of another order type are never packed here, but the web service now keeps a basic record of each one (order code, client, order type,
  warehouse, status, times; no label). This script:
    - creates dbo.OtherOrder (one row per order, updated when its status changes),
    - adds the sync cursor SyncState.LastOtherSeq with sp_Other_GetCursor / sp_Other_SetCursor,
    - adds sp_Other_Upsert (the page of orders from the web service; also remembers the client names in dbo.ClientName, like sp_Sync_UpsertOrders).
  Times are stored in UTC (the screens convert, as for the other date fields). Nothing existing is changed or deleted. Safe to re-run.
  Run with an admin login in SSMS, after 001..016.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.OtherOrder', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OtherOrder
    (
        ShipmentIdentifier nvarchar(64)  NOT NULL CONSTRAINT PK_OtherOrder PRIMARY KEY,
        OrderCode          nvarchar(100) NOT NULL,
        ClientCode         nvarchar(50)  NULL,
        OrderType          nvarchar(200) NULL,
        WarehouseCode      nvarchar(100) NULL,
        LogiwaStatus       nvarchar(100) NULL,
        FirstSeenUtc       datetime2(0)  NULL,
        StatusUtc          datetime2(0)  NULL,
        SyncSeq            bigint        NOT NULL CONSTRAINT DF_OtherOrder_Seq DEFAULT (0),
        UpdatedAt          datetime2(0)  NOT NULL CONSTRAINT DF_OtherOrder_At DEFAULT (SYSDATETIME())
    );
    CREATE INDEX IX_OtherOrder_OrderCode ON dbo.OtherOrder (OrderCode);
    CREATE INDEX IX_OtherOrder_StatusUtc ON dbo.OtherOrder (StatusUtc);
END
GO

IF COL_LENGTH(N'dbo.SyncState', N'LastOtherSeq') IS NULL
    ALTER TABLE dbo.SyncState ADD LastOtherSeq bigint NOT NULL CONSTRAINT DF_SyncState_OtherSeq DEFAULT (0);
GO

CREATE OR ALTER PROCEDURE dbo.sp_Other_GetCursor
AS
BEGIN
    SET NOCOUNT ON;
    SELECT LastOtherSeq FROM dbo.SyncState WHERE Id = 1;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Other_SetCursor
    @MaxSeq bigint
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.SyncState SET LastOtherSeq = @MaxSeq WHERE Id = 1 AND LastOtherSeq < @MaxSeq;
END
GO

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
        SELECT j.*, ROW_NUMBER() OVER (PARTITION BY j.ShipmentIdentifier ORDER BY j.SyncSeq DESC) AS rn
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

    -- client names, same table the CMC orders feed (a renamed client is picked up by its next order)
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

    SELECT @inserted AS Inserted, @updated AS Updated;
END
GO
