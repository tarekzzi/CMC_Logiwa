/* ============================================================================
   Demo: copy LabelData, LabelDataLen and MatchLab from PackJobID 85 (good Australia Post label, MatchLab 1JDQ13003019, tracking 794915352750, packed OK on the machine 2026-11-27)
   to PackJobID 104 (order SO0002-DECTST-1-1, tracking 794916774751). Chosen by PackJobID, not by tracking number.
   Changes only those three columns on 104. Status and everything else stay as they are.
   DEV packing PC database only (Local_CMC_Logiwa_DEV). Safe to run twice.

   Refuses to run if 104 is InProgress (a box on the machine right now).
   The label of 92 has no ^LH margin line (native Australia Post ZPL): the printer may print it shifted. Untested.
   The sync from the web VM can overwrite LabelData again while the job is not packed: run this just before the demo.
   104 shows OrderStatus NoLabel. Whether the machine enquiry (ENQ) accepts a NoLabel job after the copy is NOT tested.
   ============================================================================ */
SET NOCOUNT ON;

DECLARE @From int = 85, @To int = 104;

SELECT N'BEFORE' AS Step, PackJobID, OrderNumber, MatchLab, LabelDataLen, OrderStatus, IsCurrent, LEFT(LabelData, 60) AS LabelStart
FROM dbo.PackJob WHERE PackJobID IN (@From, @To) ORDER BY PackJobID;

IF NOT EXISTS (SELECT 1 FROM dbo.PackJob WHERE PackJobID = @To)
BEGIN RAISERROR(N'PackJobID %d does not exist.', 16, 1, @To); RETURN; END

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
