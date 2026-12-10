/*
  CMC_Logiwa - AI question box: approved views, descriptions, audit (DEV)
  - Schema [ai]: the ONLY objects the AI's read-only login can read. No label data, no address, no phone, no tracking number.
      ai.Boxes    one row per box record (current and archived)
      ai.Orders   one row per order (current boxes only)
      ai.Clients  client code and name
    Every view and column has a description (extended property MS_Description). The Ask tab sends these descriptions, never any row, to the AI.
  - Rights: CMC_Logiwa_ai_dev gets SELECT on schema ai and is DENIED everything in dbo (the views still work: ownership chain).
  - dbo.AiQuestion: audit of every question (who, when, the question, the SQL that ran, rows, outcome).
  - sp_Ai_Schema, sp_Ai_LogQuestion, sp_Ai_ListQuestions: used by the app under the normal app login.
  Nothing is changed or deleted in existing tables. Safe to re-run. Run after 025.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF SCHEMA_ID(N'ai') IS NULL EXEC (N'CREATE SCHEMA [ai] AUTHORIZATION [dbo]');
GO

/* ---------------------------------------------------------------- ai.Boxes */
CREATE OR ALTER VIEW ai.Boxes
AS
    SELECT b.PackJobID, b.OrderCode, b.ClientCode, c.ClientName, b.OrderStatus AS Status, b.MachineId, b.ProcessedByUser AS Operator,
           b.JobCreatedDateTime AS ReceivedAt, b.ProcessStartedDateTime AS StartedAt, b.ProcessCompletedDateTime AS PackedAt,
           b.BoxSizeL AS LengthMm, b.BoxSizeW AS WidthMm, b.BoxSizeH AS HeightMm,
           NULLIF(b.BoxArea, 0) AS CartonAreaMm2, NULLIF(b.WeightCarton, 0) AS CartonWeightG, b.WeightScale AS BoxWeightG,
           b.IsCurrent, CAST(0 AS bit) AS Archived
    FROM dbo.PackJob b
    LEFT JOIN dbo.ClientName c ON c.ClientCode = b.ClientCode
    UNION ALL
    SELECT b.PackJobID, b.OrderCode, b.ClientCode, c.ClientName, b.OrderStatus, b.MachineId, b.ProcessedByUser,
           b.JobCreatedDateTime, b.ProcessStartedDateTime, b.ProcessCompletedDateTime,
           b.BoxSizeL, b.BoxSizeW, b.BoxSizeH,
           NULLIF(b.BoxArea, 0), NULLIF(b.WeightCarton, 0), b.WeightScale,
           b.IsCurrent, CAST(1 AS bit)
    FROM dbo.PackJobArchive b
    LEFT JOIN dbo.ClientName c ON c.ClientCode = b.ClientCode;
GO

/* --------------------------------------------------------------- ai.Orders */
CREATE OR ALTER VIEW ai.Orders
AS
    SELECT OrderCode, ClientCode, ClientName,
           COUNT(*) AS Boxes,
           SUM(CASE WHEN Status = N'Completed' THEN 1 ELSE 0 END) AS BoxesCompleted,
           MIN(PackedAt) AS FirstPackedAt, MAX(PackedAt) AS LastPackedAt,
           SUM(CASE WHEN Status = N'Completed' THEN BoxWeightG END) AS TotalBoxWeightG
    FROM ai.Boxes
    WHERE IsCurrent = 1 AND OrderCode IS NOT NULL
    GROUP BY OrderCode, ClientCode, ClientName;
GO

/* -------------------------------------------------------------- ai.Clients */
CREATE OR ALTER VIEW ai.Clients
AS
    SELECT ClientCode, ClientName FROM dbo.ClientName;
GO

/* ------------------------------------------------------------ descriptions */
DECLARE @d TABLE (Obj sysname, Col sysname NULL, Txt nvarchar(500));
INSERT @d (Obj, Col, Txt) VALUES
 (N'Boxes', NULL, N'One row per box record the packing PC has (current and archived). A box that was reset has an older record with IsCurrent = 0: to count real work use IsCurrent = 1. A packed box has Status = ''Completed''. Times are local (Sydney) time.'),
 (N'Boxes', N'PackJobID',      N'Internal id of the box record.'),
 (N'Boxes', N'OrderCode',      N'The order number (the order identifier). An order can have several boxes.'),
 (N'Boxes', N'ClientCode',     N'Client code.'),
 (N'Boxes', N'ClientName',     N'Client name (may be empty when unknown).'),
 (N'Boxes', N'Status',         N'Completed (packed by the CMC), Failed, Removed, InProgress, Ready, NoLabel.'),
 (N'Boxes', N'MachineId',      N'The CMC machine that packed the box.'),
 (N'Boxes', N'Operator',       N'User name of the operator who processed the box.'),
 (N'Boxes', N'ReceivedAt',     N'When the box record was received on this PC.'),
 (N'Boxes', N'StartedAt',      N'When the machine started the box.'),
 (N'Boxes', N'PackedAt',       N'When the box was finished (use this for "packed today / this month").'),
 (N'Boxes', N'LengthMm',       N'Box length in millimetres as measured by the machine.'),
 (N'Boxes', N'WidthMm',        N'Box width in millimetres.'),
 (N'Boxes', N'HeightMm',       N'Box height in millimetres.'),
 (N'Boxes', N'CartonAreaMm2',  N'Cardboard used for the box in square millimetres (packaging used). Empty when the machine reported none.'),
 (N'Boxes', N'CartonWeightG',  N'Weight of the cardboard in grams (packaging weight). Empty when not reported.'),
 (N'Boxes', N'BoxWeightG',     N'Weight of the packed box on the scale, in grams (order weight for single-box orders).'),
 (N'Boxes', N'IsCurrent',      N'1 = the current record of the box, 0 = replaced by a reset.'),
 (N'Boxes', N'Archived',       N'1 = the record is in the archive (older work).'),
 (N'Orders', NULL, N'One row per order (current boxes only). Use for "how many orders", "have we processed order N", order weights.'),
 (N'Orders', N'OrderCode',       N'The order number (the order identifier).'),
 (N'Orders', N'ClientCode',      N'Client code.'),
 (N'Orders', N'ClientName',      N'Client name.'),
 (N'Orders', N'Boxes',           N'Number of boxes of the order.'),
 (N'Orders', N'BoxesCompleted',  N'Number of boxes packed (Completed). The order is processed when BoxesCompleted = Boxes.'),
 (N'Orders', N'FirstPackedAt',   N'When the first box was finished.'),
 (N'Orders', N'LastPackedAt',    N'When the last box was finished.'),
 (N'Orders', N'TotalBoxWeightG', N'Total weight of the packed boxes in grams (the order weight).'),
 (N'Clients', NULL, N'Clients known to this PC.'),
 (N'Clients', N'ClientCode', N'Client code.'),
 (N'Clients', N'ClientName', N'Client name.');

DECLARE @o sysname, @c sysname, @t nvarchar(500);
DECLARE cur CURSOR LOCAL FAST_FORWARD FOR SELECT Obj, Col, Txt FROM @d;
OPEN cur;
FETCH NEXT FROM cur INTO @o, @c, @t;
WHILE @@FETCH_STATUS = 0
BEGIN
    DECLARE @id int = OBJECT_ID(N'ai.' + @o);
    IF @c IS NULL
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 1 AND major_id = @id AND minor_id = 0 AND name = N'MS_Description')
            EXEC sys.sp_updateextendedproperty N'MS_Description', @t, N'SCHEMA', N'ai', N'VIEW', @o;
        ELSE
            EXEC sys.sp_addextendedproperty N'MS_Description', @t, N'SCHEMA', N'ai', N'VIEW', @o;
    END
    ELSE
    BEGIN
        IF EXISTS (SELECT 1 FROM sys.extended_properties WHERE class = 1 AND major_id = @id AND minor_id = COLUMNPROPERTY(@id, @c, 'ColumnId') AND name = N'MS_Description')
            EXEC sys.sp_updateextendedproperty N'MS_Description', @t, N'SCHEMA', N'ai', N'VIEW', @o, N'COLUMN', @c;
        ELSE
            EXEC sys.sp_addextendedproperty N'MS_Description', @t, N'SCHEMA', N'ai', N'VIEW', @o, N'COLUMN', @c;
    END
    FETCH NEXT FROM cur INTO @o, @c, @t;
END
CLOSE cur; DEALLOCATE cur;
GO

/* ----------------------------------------------------------------- rights */
IF USER_ID(N'CMC_Logiwa_ai_dev') IS NOT NULL
BEGIN
    GRANT SELECT ON SCHEMA::[ai] TO [CMC_Logiwa_ai_dev];
    -- belt and braces: nothing in dbo (the views read dbo through the ownership chain, which ignores these)
    DENY SELECT, INSERT, UPDATE, DELETE, EXECUTE, ALTER, CONTROL ON SCHEMA::[dbo] TO [CMC_Logiwa_ai_dev];
    PRINT 'CMC_Logiwa_ai_dev: SELECT on schema ai only.';
END
ELSE
    PRINT 'The login CMC_Logiwa_ai_dev does not exist yet: run 025 first, then run this script again.';
GO

/* --------------------------------------------------------- audit of questions */
IF OBJECT_ID(N'dbo.AiQuestion', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AiQuestion
    (
        QuestionID  bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_AiQuestion PRIMARY KEY,
        AskedAt     datetime2(0)   NOT NULL CONSTRAINT DF_AiQuestion_At DEFAULT (SYSDATETIME()),
        UserName    nvarchar(100)  NULL,
        Question    nvarchar(1000) NOT NULL,
        SqlText     nvarchar(max)  NULL,
        RowsReturned int           NULL,
        DurationMs  int            NULL,
        Outcome     nvarchar(20)   NOT NULL,     -- Answered, TooManyRows, Refused, Failed
        Detail      nvarchar(400)  NULL
    );
    CREATE INDEX IX_AiQuestion_At ON dbo.AiQuestion (AskedAt);
END
GO

/* The approved views with their descriptions: this (and nothing else) goes to the AI with a question. */
CREATE OR ALTER PROCEDURE dbo.sp_Ai_Schema
AS
BEGIN
    SET NOCOUNT ON;
    SELECT v.name AS ViewName, CAST(vd.value AS nvarchar(500)) AS ViewDescription,
           c.name AS ColumnName, TYPE_NAME(c.user_type_id) AS DataType, CAST(cd.value AS nvarchar(500)) AS ColumnDescription
    FROM sys.views v
    JOIN sys.columns c ON c.object_id = v.object_id
    LEFT JOIN sys.extended_properties vd ON vd.class = 1 AND vd.major_id = v.object_id AND vd.minor_id = 0 AND vd.name = N'MS_Description'
    LEFT JOIN sys.extended_properties cd ON cd.class = 1 AND cd.major_id = v.object_id AND cd.minor_id = c.column_id AND cd.name = N'MS_Description'
    WHERE v.schema_id = SCHEMA_ID(N'ai')
    ORDER BY v.name, c.column_id;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Ai_LogQuestion
    @User         nvarchar(100) = NULL,
    @Question     nvarchar(1000),
    @SqlText      nvarchar(max) = NULL,
    @RowsReturned int           = NULL,
    @DurationMs   int           = NULL,
    @Outcome      nvarchar(20),
    @Detail       nvarchar(400) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    INSERT dbo.AiQuestion (UserName, Question, SqlText, RowsReturned, DurationMs, Outcome, Detail)
    VALUES (@User, LEFT(@Question, 1000), @SqlText, @RowsReturned, @DurationMs, @Outcome, LEFT(@Detail, 400));
    SELECT SCOPE_IDENTITY() AS QuestionID;
END
GO

/* @User NULL = everyone's (administrators); otherwise only that user's. Newest first. */
CREATE OR ALTER PROCEDURE dbo.sp_Ai_ListQuestions
    @User nvarchar(100) = NULL,
    @Max  int = 100
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TOP (@Max) QuestionID, AskedAt, UserName, Question, SqlText, RowsReturned, DurationMs, Outcome, Detail
    FROM dbo.AiQuestion
    WHERE @User IS NULL OR UserName = @User
    ORDER BY AskedAt DESC, QuestionID DESC;
END
GO
