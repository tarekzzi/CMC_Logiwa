/* ============================================================================
   Test only: give the CURRENT job of tracking 794916325340 the label and MatchLab of PackJobID 92 (tracking 794915352750),
   so the CMC machine can match it and the result (weight/size) and the SUCCESS mark can be tested end to end.
   Copies LabelData, LabelDataLen and MatchLab from 92. Changes nothing else. DEV packing PC database only (Local_CMC_Logiwa_DEV).

   Any status is accepted except InProgress (a box that is on the machine right now). Safe to run twice.
   If the current job is Failed/Done: run this, then reset the job in the app; the reset copies the label and MatchLab into the new Ready job.
   The sync from the web VM can overwrite LabelData while a job is Ready (a new label arriving): run this just before packing.
   The label of 92 has no ^LH margin line (native Australia Post ZPL): the printer may print it shifted. Untested.
   ============================================================================ */
SET NOCOUNT ON;

DECLARE @From int = 92, @Tracking nvarchar(100) = N'794916325340', @To int;
SELECT TOP 1 @To = PackJobID FROM dbo.PackJob WHERE OrderNumber = @Tracking AND IsCurrent = 1 ORDER BY PackJobID DESC;
IF @To IS NULL
BEGIN RAISERROR(N'No current job for this tracking number.', 16, 1); RETURN; END

SELECT N'BEFORE' AS Step, PackJobID, OrderNumber, MatchLab, LabelDataLen, OrderStatus, IsCurrent, LEFT(LabelData, 60) AS LabelStart
FROM dbo.PackJob WHERE PackJobID IN (@From, @To) ORDER BY PackJobID;

IF NOT EXISTS (SELECT 1 FROM dbo.PackJob WHERE PackJobID = @From AND LabelData IS NOT NULL AND MatchLab IS NOT NULL)
BEGIN RAISERROR(N'PackJobID %d has no label or MatchLab to copy.', 16, 1, @From); RETURN; END

IF EXISTS (SELECT 1 FROM dbo.PackJob WHERE PackJobID = @To AND OrderStatus = N'InProgress')
BEGIN RAISERROR(N'PackJobID %d is InProgress (on the machine): not changed.', 16, 1, @To); RETURN; END

UPDATE t
SET    t.LabelData    = s.LabelData,
       t.LabelDataLen = s.LabelDataLen,
       t.MatchLab     = s.MatchLab
FROM   dbo.PackJob t
JOIN   dbo.PackJob s ON s.PackJobID = @From
WHERE  t.PackJobID = @To;

SELECT N'AFTER' AS Step, PackJobID, OrderNumber, MatchLab, LabelDataLen, OrderStatus, IsCurrent, LEFT(LabelData, 60) AS LabelStart
FROM dbo.PackJob WHERE PackJobID IN (@From, @To) ORDER BY PackJobID;
