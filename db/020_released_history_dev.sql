/*
  CMC_Logiwa - History tab: orders moved from manual packing to CMC packing (Release Shipment on the Not CMC orders tab) (DEV)
  - sp_List_ReleasedScans: one row per release (who, when, scanned value, order, client, what the machine did afterwards). This is the permanent,
    searchable record; the Not CMC orders tab only keeps the last 24 hours. Refused scans that were never released are NOT listed.
  - sp_List_History: the 016 version plus two columns, ReleasedBy and ReleasedAt, filled for boxes whose order was released (blank otherwise).
  Nothing is deleted. Safe to re-run. Run with an admin login in SSMS, after 001..019.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER PROCEDURE dbo.sp_List_ReleasedScans
    @Search nvarchar(100) = NULL,      -- part of the scanned value, order code, client code or name, or who released it
    @From   datetime2(0)  = NULL,      -- local day (release date), inclusive
    @To     datetime2(0)  = NULL,      -- local day after the last one, exclusive
    @Max    int           = 1000,
    @Client nvarchar(50)  = NULL       -- exact client code, NULL = all
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');

    ;WITH Rel AS (
        -- one row per release: releasing closes every open scan of the same value at once
        SELECT w.WrongScanID, w.ScannedAt, w.ScannedValue, w.MachineId, w.ScannedBy, w.ReleasedBy, w.ReleasedAt,
               ROW_NUMBER() OVER (PARTITION BY w.ScannedValue, w.ReleasedAt ORDER BY w.ScannedAt, w.WrongScanID) AS rn
        FROM dbo.WrongScan w
        WHERE w.Status = N'Released'
    )
    SELECT TOP (@Max)
           r.WrongScanID, r.ScannedAt, r.ScannedValue, r.MachineId, r.ScannedBy, r.ReleasedBy, r.ReleasedAt,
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
    ORDER BY r.ReleasedAt DESC, r.WrongScanID DESC;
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

    SELECT TOP (@Max) h.*, rel.ReleasedBy, rel.ReleasedAt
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
    ORDER BY h.ReceivedAt DESC, h.PackJobID DESC;
END
GO
