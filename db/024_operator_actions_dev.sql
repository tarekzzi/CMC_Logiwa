/*
  CMC_Logiwa - operator actions (DEV)
  Every action a person takes on this PC that changes how an order or box is handled is written here: Ignore, Put back, Clear errors,
  Release shipment, Reset, Reject, Push again. The line stays on this PC (it shows in the "History of this order" panel even while the web
  server is down) and is also sent to the web server's central history (outbox: SentAt is NULL until it arrived, retried every sync).
  - dbo.OperatorAction: one row per action. ActionAtUtc is the real time (UTC), sent as is.
  - sp_OpAction_Add: records one action. A missing order code is looked up from the box (tracking number) or from the job.
  - sp_OpAction_GetUnsent / sp_OpAction_MarkSent / sp_OpAction_MarkFailed: the upload.
  - sp_OpAction_ForOrder: the lines for the history panel.
  Safe to re-run. Run with an admin login in SSMS, after 001..023.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.OperatorAction', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.OperatorAction
    (
        ActionID       bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_OperatorAction PRIMARY KEY,
        ActionAtUtc    datetime2(3)  NOT NULL CONSTRAINT DF_OperatorAction_At DEFAULT (SYSUTCDATETIME()),
        UserName       nvarchar(100) NULL,
        MachineId      nvarchar(20)  NULL,
        ActionType     nvarchar(30)  NOT NULL,    -- Ignore, PutBack, ClearErrors, ReleaseShipment, Reset, Reject, PushAgain
        OrderCode      nvarchar(100) NULL,
        TrackingNumber nvarchar(100) NULL,
        PackJobID      int           NULL,
        Detail         nvarchar(400) NULL,
        SentAt         datetime2(0)  NULL,        -- NULL = not in the web server's history yet
        Attempts       int           NOT NULL CONSTRAINT DF_OperatorAction_Attempts DEFAULT (0),
        LastError      nvarchar(400) NULL
    );
    CREATE INDEX IX_OperatorAction_Unsent ON dbo.OperatorAction (SentAt, ActionID);
    CREATE INDEX IX_OperatorAction_Order  ON dbo.OperatorAction (OrderCode, ActionAtUtc);
    CREATE INDEX IX_OperatorAction_Track  ON dbo.OperatorAction (TrackingNumber, ActionAtUtc);
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_OpAction_Add
    @Type           nvarchar(30),
    @User           nvarchar(100) = NULL,
    @MachineId      nvarchar(20)  = NULL,
    @OrderCode      nvarchar(100) = NULL,
    @TrackingNumber nvarchar(100) = NULL,
    @PackJobID      int           = NULL,
    @Detail         nvarchar(400) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    -- the job (box) tells the tracking number and order code
    IF @PackJobID IS NOT NULL
    BEGIN
        SELECT @TrackingNumber = COALESCE(@TrackingNumber, p.OrderNumber), @OrderCode = COALESCE(@OrderCode, p.OrderCode)
        FROM dbo.PackJob p WHERE p.PackJobID = @PackJobID;
    END
    -- the tracking number tells the order code (newest job of the box)
    IF @OrderCode IS NULL AND @TrackingNumber IS NOT NULL
        SELECT TOP (1) @OrderCode = p.OrderCode FROM dbo.PackJob p WHERE p.OrderNumber = @TrackingNumber ORDER BY p.PackJobID DESC;

    INSERT dbo.OperatorAction (UserName, MachineId, ActionType, OrderCode, TrackingNumber, PackJobID, Detail)
    VALUES (@User, @MachineId, @Type, @OrderCode, @TrackingNumber, @PackJobID, @Detail);

    SELECT SCOPE_IDENTITY() AS ActionID;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_OpAction_GetUnsent
    @Max int = 100
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP (@Max) ActionID, ActionAtUtc, UserName, MachineId, ActionType, OrderCode, TrackingNumber, PackJobID, Detail
    FROM dbo.OperatorAction
    WHERE SentAt IS NULL
    ORDER BY ActionID;
END
GO

/* @Ids = comma separated ActionIDs that the web server accepted. */
CREATE OR ALTER PROCEDURE dbo.sp_OpAction_MarkSent
    @Ids nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE a SET SentAt = SYSDATETIME(), LastError = NULL, Attempts = Attempts + 1
    FROM dbo.OperatorAction a
    JOIN (SELECT TRY_CONVERT(bigint, LTRIM(RTRIM(value))) AS Id FROM STRING_SPLIT(@Ids, ',')) x ON x.Id = a.ActionID
    WHERE a.SentAt IS NULL;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_OpAction_MarkFailed
    @Ids   nvarchar(max),
    @Error nvarchar(400)
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE a SET LastError = LEFT(@Error, 400), Attempts = Attempts + 1
    FROM dbo.OperatorAction a
    JOIN (SELECT TRY_CONVERT(bigint, LTRIM(RTRIM(value))) AS Id FROM STRING_SPLIT(@Ids, ',')) x ON x.Id = a.ActionID
    WHERE a.SentAt IS NULL;
END
GO

/* The actions for one order (all its boxes) or one box, newest first. SentAt tells whether the web server has them. */
CREATE OR ALTER PROCEDURE dbo.sp_OpAction_ForOrder
    @OrderCode      nvarchar(100) = NULL,
    @TrackingNumber nvarchar(100) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP (200) ActionID, ActionAtUtc, UserName, MachineId, ActionType, OrderCode, TrackingNumber, PackJobID, Detail,
           CASE WHEN SentAt IS NULL THEN 0 ELSE 1 END AS Sent
    FROM dbo.OperatorAction
    WHERE (@OrderCode IS NOT NULL AND OrderCode = @OrderCode) OR (@TrackingNumber IS NOT NULL AND TrackingNumber = @TrackingNumber)
    ORDER BY ActionAtUtc DESC, ActionID DESC;
END
GO
