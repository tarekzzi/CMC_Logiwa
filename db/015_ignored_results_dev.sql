/*
  CMC_Logiwa - boxes the operator chose to ignore on the End of day tab (DEV)
  The End of day tab lists boxes whose weight and size are not in Logiwa. "Ignore" moves a box to the Ignored list of the same screen
  (it stays there until put back; it disappears from every list once it reaches Logiwa). This table only remembers the choice, per box
  (tracking number + PackJobID, the same key the web service uses). Nothing about the box itself is changed and nothing is deleted.
  Tables: dbo.IgnoredResult. Procedures: sp_Ignored_Add, sp_Ignored_Remove, sp_Ignored_List.
  Safe to re-run. Run with an admin login in SSMS, after 001..014.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'dbo.IgnoredResult', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IgnoredResult
    (
        TrackingNumber nvarchar(100) NOT NULL,
        PackJobID      int           NOT NULL,
        IgnoredAt      datetime2(0)  NOT NULL CONSTRAINT DF_IgnoredResult_At DEFAULT (SYSDATETIME()),
        IgnoredByUser  nvarchar(100) NULL,
        CONSTRAINT PK_IgnoredResult PRIMARY KEY (TrackingNumber, PackJobID)
    );
END
GO

/* @Items = JSON array like [{"t":"794916325340","p":100}, ...]. Already ignored boxes are left as they are. */
CREATE OR ALTER PROCEDURE dbo.sp_Ignored_Add
    @Items nvarchar(max),
    @User  nvarchar(100) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    INSERT dbo.IgnoredResult (TrackingNumber, PackJobID, IgnoredByUser)
    SELECT j.t, j.p, @User
    FROM OPENJSON(@Items) WITH (t nvarchar(100) '$.t', p int '$.p') j
    WHERE j.t IS NOT NULL AND j.p IS NOT NULL
      AND NOT EXISTS (SELECT 1 FROM dbo.IgnoredResult i WHERE i.TrackingNumber = j.t AND i.PackJobID = j.p);

    SELECT @@ROWCOUNT AS Added;
END
GO

/* Puts boxes back on the normal lists. Same JSON as sp_Ignored_Add. */
CREATE OR ALTER PROCEDURE dbo.sp_Ignored_Remove
    @Items nvarchar(max)
AS
BEGIN
    SET NOCOUNT ON;

    DELETE i
    FROM dbo.IgnoredResult i
    JOIN OPENJSON(@Items) WITH (t nvarchar(100) '$.t', p int '$.p') j ON j.t = i.TrackingNumber AND j.p = i.PackJobID;

    SELECT @@ROWCOUNT AS Removed;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Ignored_List
AS
BEGIN
    SET NOCOUNT ON;
    SELECT TrackingNumber, PackJobID, IgnoredAt, IgnoredByUser FROM dbo.IgnoredResult;
END
GO
