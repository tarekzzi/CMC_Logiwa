/* ============================================================================
   Test only (DEV packing PC database Local_CMC_Logiwa_DEV): give the two boxes of order SO0002-2boxes-DEC03
   (PackJobID 115 = tracking 794917823245, PackJobID 116 = tracking 794917823256, both NoLabel) the Australia Post label and MatchLab
   of tracking 794915352750 (the box ending 50, its current job is 114, MatchLab 1JDQ13003019), so the CMC machine can match them and the result and the SUCCESS mark can be tested end to end.

   Copies LabelData, LabelDataLen and MatchLab from the current job of that tracking number to jobs 115 and 116, and sets OrderStatus to Ready when it was NoLabel
   (the machine enquiry refuses a NoLabel job; the web sync does the same when a real label arrives). Changes nothing else.
   Both boxes get the SAME label and MatchLab: this worked for the two boxes of SO0002-2Boxes-Nov27 (jobs 110 and 114, MatchLab 1JDQ13003019).

   The source is found by its tracking number (current job). Refuses to run if the source has no label or MatchLab, if 115/116 do not exist or are not
   the expected tracking numbers, or if one of them is InProgress. Safe to run twice.
   Run it just before packing: the sync from the web VM can overwrite LabelData while a job is Ready or NoLabel.
   SUCCESS also needs a Logiwa plate for each tracking number (box type SHB 6X8X10), see the tracker.
   ============================================================================ */
USE [Local_CMC_Logiwa_DEV];
SET NOCOUNT ON;

DECLARE @FromTracking nvarchar(100) = N'794915352750', @From int;
SELECT TOP 1 @From = PackJobID FROM dbo.PackJob WHERE OrderNumber = @FromTracking AND IsCurrent = 1 ORDER BY PackJobID DESC;
DECLARE @Targets TABLE (PackJobID int PRIMARY KEY, Tracking nvarchar(100));
INSERT @Targets VALUES (115, N'794917823245'), (116, N'794917823256');

SELECT N'BEFORE' AS Step, PackJobID, OrderNumber, MatchLab, LabelDataLen, OrderStatus, IsCurrent, LEFT(LabelData, 40) AS LabelStart
FROM dbo.PackJob WHERE PackJobID = @From OR PackJobID IN (SELECT PackJobID FROM @Targets) ORDER BY PackJobID;

IF NOT EXISTS (SELECT 1 FROM dbo.PackJob WHERE PackJobID = @From AND NULLIF(LabelData, N'') IS NOT NULL AND NULLIF(MatchLab, N'') IS NOT NULL)
BEGIN RAISERROR(N'The source job (tracking 794915352750, current job) was not found or has no label or MatchLab. Nothing changed.', 16, 1); RETURN; END

IF EXISTS (SELECT 1 FROM @Targets t WHERE NOT EXISTS (SELECT 1 FROM dbo.PackJob p WHERE p.PackJobID = t.PackJobID AND p.OrderNumber = t.Tracking))
BEGIN RAISERROR(N'A target job does not exist or has a different tracking number than expected. Nothing changed.', 16, 1); RETURN; END

IF EXISTS (SELECT 1 FROM dbo.PackJob WHERE PackJobID IN (SELECT PackJobID FROM @Targets) AND OrderStatus = N'InProgress')
BEGIN RAISERROR(N'A target job is InProgress (on the machine). Nothing changed.', 16, 1); RETURN; END

UPDATE t
SET    t.LabelData    = s.LabelData,
       t.LabelDataLen = s.LabelDataLen,
       t.MatchLab     = s.MatchLab,
       t.OrderStatus  = CASE WHEN t.OrderStatus = N'NoLabel' THEN N'Ready' ELSE t.OrderStatus END
FROM   dbo.PackJob t
JOIN   dbo.PackJob s ON s.PackJobID = @From
WHERE  t.PackJobID IN (SELECT PackJobID FROM @Targets);

SELECT N'AFTER' AS Step, PackJobID, OrderNumber, MatchLab, LabelDataLen, OrderStatus, IsCurrent, LEFT(LabelData, 40) AS LabelStart
FROM dbo.PackJob WHERE PackJobID = @From OR PackJobID IN (SELECT PackJobID FROM @Targets) ORDER BY PackJobID;
