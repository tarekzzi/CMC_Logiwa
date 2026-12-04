/*
  CMC_Logiwa - Carton (cardboard) report (DEV)
  The CMC reports, for every box it makes, the AREA of carton used (mm2, protocol field MSG_AREA) and the carton WEIGHT in grams
  (area x the specific gravity set on the CMC screen). They are stored on the box as BoxArea and WeightCarton. This script reads them:
  - vw_CartonWork: every finished box (current and archived) with its size, carton area, carton weight and the weight on the scale.
  - sp_Carton_Summary: the totals for the filters (boxes, boxes that reported an area, total and average area and weight).
  - sp_Carton_ByClient: the same totals per client.
  - sp_List_Cartons: one row per box, paged and sorted by the database like the other big lists (TotalRows column).
  Boxes where the CMC reported no area (BoxArea NULL or 0) are counted but left out of the totals and averages.
  Nothing is changed or deleted. Safe to re-run. Run with an admin login in SSMS, after 001..021.
*/
USE [Local_CMC_Logiwa_DEV];
GO
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

CREATE OR ALTER VIEW dbo.vw_CartonWork
AS
    SELECT PackJobID, OrderNumber, OrderCode, ClientCode, OrderStatus, MachineId, ProcessedByUser,
           COALESCE(ProcessCompletedDateTime, ProcessStartedDateTime) AS At,
           BoxSizeL, BoxSizeW, BoxSizeH, NULLIF(BoxArea, 0) AS BoxArea, NULLIF(WeightCarton, 0) AS WeightCarton, WeightScale,
           CAST(0 AS bit) AS Archived
    FROM dbo.PackJob
    WHERE OrderStatus IN (N'Completed', N'Failed', N'Removed')
    UNION ALL
    SELECT PackJobID, OrderNumber, OrderCode, ClientCode, OrderStatus, MachineId, ProcessedByUser,
           COALESCE(ProcessCompletedDateTime, ProcessStartedDateTime),
           BoxSizeL, BoxSizeW, BoxSizeH, NULLIF(BoxArea, 0), NULLIF(WeightCarton, 0), WeightScale,
           CAST(1 AS bit)
    FROM dbo.PackJobArchive
    WHERE OrderStatus IN (N'Completed', N'Failed', N'Removed');
GO

CREATE OR ALTER PROCEDURE dbo.sp_Carton_Summary
    @From   datetime2(0),             -- local day, inclusive
    @To     datetime2(0),             -- local day after the last one, exclusive
    @Search nvarchar(100) = NULL,     -- part of a tracking number or order code
    @Client nvarchar(50)  = NULL,     -- exact client code, NULL = all
    @Status nvarchar(20)  = N'Completed'
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');
    SELECT COUNT(*) AS Boxes,
           COUNT(BoxArea) AS WithArea,
           CAST(ISNULL(SUM(CAST(BoxArea AS bigint)), 0) AS bigint) AS TotalAreaMm2,
           AVG(CAST(BoxArea AS float)) AS AvgAreaMm2,
           CAST(ISNULL(SUM(CAST(WeightCarton AS bigint)), 0) AS bigint) AS TotalCartonG,
           AVG(CAST(WeightCarton AS float)) AS AvgCartonG,
           AVG(CAST(NULLIF(BoxSizeL, 0) AS float)) AS AvgL,
           AVG(CAST(NULLIF(BoxSizeW, 0) AS float)) AS AvgW,
           AVG(CAST(NULLIF(BoxSizeH, 0) AS float)) AS AvgH
    FROM dbo.vw_CartonWork
    WHERE At >= @From AND At < @To
      AND (@Client IS NULL OR ClientCode = @Client)
      AND (@Status IS NULL OR OrderStatus = @Status)
      AND (@Search IS NULL OR OrderNumber LIKE N'%' + @Search + N'%' OR OrderCode LIKE N'%' + @Search + N'%');
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_Carton_ByClient
    @From   datetime2(0),             -- local day, inclusive
    @To     datetime2(0),             -- local day after the last one, exclusive
    @Search nvarchar(100) = NULL,     -- part of a tracking number or order code
    @Client nvarchar(50)  = NULL,     -- exact client code, NULL = all
    @Status nvarchar(20)  = N'Completed',
    @SortBy nvarchar(30) = NULL,
    @Desc   bit          = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');
    SELECT ClientCode,
           COUNT(*) AS Boxes,
           COUNT(BoxArea) AS WithArea,
           CAST(ISNULL(SUM(CAST(BoxArea AS bigint)), 0) AS bigint) AS TotalAreaMm2,
           AVG(CAST(BoxArea AS float)) AS AvgAreaMm2,
           CAST(ISNULL(SUM(CAST(WeightCarton AS bigint)), 0) AS bigint) AS TotalCartonG,
           AVG(CAST(WeightCarton AS float)) AS AvgCartonG,
           AVG(CAST(NULLIF(BoxSizeL, 0) AS float)) AS AvgL,
           AVG(CAST(NULLIF(BoxSizeW, 0) AS float)) AS AvgW,
           AVG(CAST(NULLIF(BoxSizeH, 0) AS float)) AS AvgH
    FROM dbo.vw_CartonWork
    WHERE At >= @From AND At < @To
      AND (@Client IS NULL OR ClientCode = @Client)
      AND (@Status IS NULL OR OrderStatus = @Status)
      AND (@Search IS NULL OR OrderNumber LIKE N'%' + @Search + N'%' OR OrderCode LIKE N'%' + @Search + N'%')
    GROUP BY ClientCode
    ORDER BY
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN ClientCode END DESC,
        CASE WHEN @SortBy = N'Boxes' AND ISNULL(@Desc, 0) = 0 THEN COUNT(*) END ASC,
        CASE WHEN @SortBy = N'Boxes' AND @Desc = 1 THEN COUNT(*) END DESC,
        CASE WHEN @SortBy = N'TotalArea' AND ISNULL(@Desc, 0) = 0 THEN SUM(CAST(BoxArea AS bigint)) END ASC,
        CASE WHEN @SortBy = N'TotalArea' AND @Desc = 1 THEN SUM(CAST(BoxArea AS bigint)) END DESC,
        CASE WHEN @SortBy = N'AvgArea' AND ISNULL(@Desc, 0) = 0 THEN AVG(CAST(BoxArea AS float)) END ASC,
        CASE WHEN @SortBy = N'AvgArea' AND @Desc = 1 THEN AVG(CAST(BoxArea AS float)) END DESC,
        CASE WHEN @SortBy = N'TotalCarton' AND ISNULL(@Desc, 0) = 0 THEN SUM(CAST(WeightCarton AS bigint)) END ASC,
        CASE WHEN @SortBy = N'TotalCarton' AND @Desc = 1 THEN SUM(CAST(WeightCarton AS bigint)) END DESC,
        CASE WHEN @SortBy = N'AvgCarton' AND ISNULL(@Desc, 0) = 0 THEN AVG(CAST(WeightCarton AS float)) END ASC,
        CASE WHEN @SortBy = N'AvgCarton' AND @Desc = 1 THEN AVG(CAST(WeightCarton AS float)) END DESC,
        SUM(CAST(BoxArea AS bigint)) DESC, ClientCode;
END
GO

CREATE OR ALTER PROCEDURE dbo.sp_List_Cartons
    @From   datetime2(0),             -- local day, inclusive
    @To     datetime2(0),             -- local day after the last one, exclusive
    @Search nvarchar(100) = NULL,     -- part of a tracking number or order code
    @Client nvarchar(50)  = NULL,     -- exact client code, NULL = all
    @Status nvarchar(20)  = N'Completed',
    @Max    int          = 100,
    @Offset int          = 0,
    @SortBy nvarchar(30) = NULL,
    @Desc   bit          = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET @Search = NULLIF(LTRIM(RTRIM(@Search)), N'');
    SELECT PackJobID, OrderNumber AS TrackingNumber, OrderCode, ClientCode, OrderStatus, At AS FinishedAt,
           BoxSizeL, BoxSizeW, BoxSizeH, BoxArea, WeightCarton, WeightScale, MachineId, ProcessedByUser AS Operator, Archived,
           COUNT(*) OVER () AS TotalRows
    FROM dbo.vw_CartonWork
    WHERE At >= @From AND At < @To
      AND (@Client IS NULL OR ClientCode = @Client)
      AND (@Status IS NULL OR OrderStatus = @Status)
      AND (@Search IS NULL OR OrderNumber LIKE N'%' + @Search + N'%' OR OrderCode LIKE N'%' + @Search + N'%')
    ORDER BY
        CASE WHEN @SortBy = N'FinishedAt' AND ISNULL(@Desc, 0) = 0 THEN At END ASC,
        CASE WHEN @SortBy = N'FinishedAt' AND @Desc = 1 THEN At END DESC,
        CASE WHEN @SortBy = N'TrackingNumber' AND ISNULL(@Desc, 0) = 0 THEN OrderNumber END ASC,
        CASE WHEN @SortBy = N'TrackingNumber' AND @Desc = 1 THEN OrderNumber END DESC,
        CASE WHEN @SortBy = N'OrderCode' AND ISNULL(@Desc, 0) = 0 THEN OrderCode END ASC,
        CASE WHEN @SortBy = N'OrderCode' AND @Desc = 1 THEN OrderCode END DESC,
        CASE WHEN @SortBy = N'ClientCode' AND ISNULL(@Desc, 0) = 0 THEN ClientCode END ASC,
        CASE WHEN @SortBy = N'ClientCode' AND @Desc = 1 THEN ClientCode END DESC,
        CASE WHEN @SortBy = N'Status' AND ISNULL(@Desc, 0) = 0 THEN OrderStatus END ASC,
        CASE WHEN @SortBy = N'Status' AND @Desc = 1 THEN OrderStatus END DESC,
        CASE WHEN @SortBy = N'Size' AND ISNULL(@Desc, 0) = 0 THEN CAST(BoxSizeL AS bigint) * BoxSizeW * BoxSizeH END ASC,
        CASE WHEN @SortBy = N'Size' AND @Desc = 1 THEN CAST(BoxSizeL AS bigint) * BoxSizeW * BoxSizeH END DESC,
        CASE WHEN @SortBy = N'Area' AND ISNULL(@Desc, 0) = 0 THEN BoxArea END ASC,
        CASE WHEN @SortBy = N'Area' AND @Desc = 1 THEN BoxArea END DESC,
        CASE WHEN @SortBy = N'CartonWeight' AND ISNULL(@Desc, 0) = 0 THEN WeightCarton END ASC,
        CASE WHEN @SortBy = N'CartonWeight' AND @Desc = 1 THEN WeightCarton END DESC,
        CASE WHEN @SortBy = N'Weight' AND ISNULL(@Desc, 0) = 0 THEN WeightScale END ASC,
        CASE WHEN @SortBy = N'Weight' AND @Desc = 1 THEN WeightScale END DESC,
        CASE WHEN @SortBy = N'MachineId' AND ISNULL(@Desc, 0) = 0 THEN MachineId END ASC,
        CASE WHEN @SortBy = N'MachineId' AND @Desc = 1 THEN MachineId END DESC,
        CASE WHEN @SortBy = N'Operator' AND ISNULL(@Desc, 0) = 0 THEN ProcessedByUser END ASC,
        CASE WHEN @SortBy = N'Operator' AND @Desc = 1 THEN ProcessedByUser END DESC,
        At DESC, PackJobID DESC
    OFFSET @Offset ROWS FETCH NEXT @Max ROWS ONLY;
END
GO
