/*
  CMC_Logiwa - History tab: orders that are NOT for the CMC (DEV)
  Adds sp_List_OtherOrders (the list for the History tab when "Other orders" is chosen) and re-creates sp_Client_List so the Client filter
  also offers clients that only have other-type orders. Local times are the UTC times moved by this PC's current offset.
  Nothing existing is changed or deleted. Safe to re-run. Run with an admin login in SSMS, after 001..017.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE dbo.sp_List_OtherOrders
    @Search nvarchar(100) = NULL,
    @From   datetime2(0)  = NULL,      -- local day, inclusive
    @To     datetime2(0)  = NULL,      -- local day after the last one, exclusive
    @Max    int           = 1000,
    @Client nvarchar(50)  = NULL       -- exact client code, NULL = all
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');
    DECLARE @offset int = DATEDIFF(MINUTE, GETUTCDATE(), GETDATE());

    SELECT TOP (@Max)
           o.OrderCode, o.ClientCode, o.OrderType, o.WarehouseCode, o.LogiwaStatus,
           o.FirstSeenUtc, o.StatusUtc,
           DATEADD(MINUTE, @offset, o.FirstSeenUtc) AS FirstSeenLocal,
           DATEADD(MINUTE, @offset, o.StatusUtc)    AS StatusLocal
    FROM dbo.OtherOrder o
    WHERE (@Search IS NULL OR o.OrderCode LIKE N'%' + @Search + N'%' OR o.ClientCode LIKE N'%' + @Search + N'%' OR o.OrderType LIKE N'%' + @Search + N'%'
                           OR EXISTS (SELECT 1 FROM dbo.ClientName n WHERE n.ClientCode = o.ClientCode AND n.ClientName LIKE N'%' + @Search + N'%'))
      AND (@From IS NULL OR DATEADD(MINUTE, @offset, o.FirstSeenUtc) >= @From)
      AND (@To   IS NULL OR DATEADD(MINUTE, @offset, o.FirstSeenUtc) <  @To)
      AND (@Client IS NULL OR o.ClientCode = @Client)
    ORDER BY o.FirstSeenUtc DESC, o.OrderCode;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Client_List
AS
BEGIN
    SET NOCOUNT ON;
    SELECT ClientCode FROM dbo.PackJob WHERE ClientCode IS NOT NULL AND ClientCode <> N''
    UNION
    SELECT ClientCode FROM dbo.PackJobArchive WHERE ClientCode IS NOT NULL AND ClientCode <> N''
    UNION
    SELECT ClientCode FROM dbo.OtherOrder WHERE ClientCode IS NOT NULL AND ClientCode <> N''
    ORDER BY ClientCode;
END
GO
