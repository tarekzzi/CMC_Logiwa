/*
  Web VM database - views that show the TRACKING NUMBER next to the order, so orders are easy to find.
  Nothing is changed in the tables and the web server does not need a new package: these are read-only views. Safe to re-run.
  Run on the web database (DEV or PRO) in SSMS. Then, for example:
      SELECT * FROM dbo.vw_OrdersWithTracking WHERE TrackingNumbers LIKE '%794919612635%';
      SELECT * FROM dbo.vw_ResultsWithOrder   WHERE TrackingNumber = '794919612635';
*/
USE [Logiwa_CMC_DEV];   -- change to Logiwa_CMC_PRO for PRO
GO


/* One row per order: its tracking number(s) (an order with several boxes has several, comma separated). */
CREATE OR ALTER VIEW dbo.vw_OrdersWithTracking
AS
    SELECT o.Id, o.OrderCode,
           (SELECT STRING_AGG(CAST(l.TrackingNumber AS nvarchar(100)), N', ') WITHIN GROUP (ORDER BY l.Id)
              FROM dbo.ShipmentLabels l WHERE l.ShipmentOrderId = o.Id) AS TrackingNumbers,
           (SELECT COUNT(*) FROM dbo.ShipmentLabels l WHERE l.ShipmentOrderId = o.Id) AS Labels,
           o.ClientId, o.ClientName, o.Status, o.LogiwaStatus, o.AttemptCount, o.LastError,
           o.SuccessMarkedAt, o.SuccessAttemptCount, o.SuccessGaveUp, o.SuccessLastError,
           o.ShipmentIdentifier, o.CreatedAt, o.UpdatedAt,
           CAST(o.CreatedAt AT TIME ZONE N'AUS Eastern Standard Time' AS datetime2(0)) AS CreatedAtLocal,   -- Sydney time (the stored times are UTC)
           CAST(o.UpdatedAt AT TIME ZONE N'AUS Eastern Standard Time' AS datetime2(0)) AS UpdatedAtLocal
    FROM dbo.ShipmentOrders o;
GO

/* The weight and size results of the boxes with the order code and client next to the tracking number. */
CREATE OR ALTER VIEW dbo.vw_ResultsWithOrder
AS
    SELECT r.Id, r.TrackingNumber, o.OrderCode, o.ClientName, r.PackJobId, r.MachineId, r.Status,
           r.AttemptCount, r.LastError, r.LastAttemptAt, r.NextAttemptAt, r.CompletedAt, r.SentAt,
           r.BoxWeightG, r.LengthMm, r.WidthMm, r.HeightMm,
           CAST(r.CompletedAt AT TIME ZONE N'AUS Eastern Standard Time' AS datetime2(0)) AS CompletedAtLocal,   -- Sydney time (the stored times are UTC)
           CAST(r.LastAttemptAt AT TIME ZONE N'AUS Eastern Standard Time' AS datetime2(0)) AS LastAttemptAtLocal,
           CAST(r.SentAt AT TIME ZONE N'AUS Eastern Standard Time' AS datetime2(0)) AS SentAtLocal
    FROM dbo.ShipmentResults r
    OUTER APPLY (SELECT TOP (1) o2.OrderCode, o2.ClientName
                   FROM dbo.ShipmentLabels l
                   JOIN dbo.ShipmentOrders o2 ON o2.Id = l.ShipmentOrderId
                  WHERE l.TrackingNumber = r.TrackingNumber
                  ORDER BY l.Id DESC) o;
GO
