-- Run against EllamDev with sqlcmd -v Commit=0 to rehearse, or Commit=1 to apply.
-- Uses only recorded evidence from the current approved crawl and indexed detail
-- pages. Existing categories and primary telephone numbers are never overwritten.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET ARITHABORT ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET NUMERIC_ROUNDABORT OFF;
DECLARE @Commit bit = $(Commit);
DECLARE @SourceId uniqueidentifier = 'F594619F-0A7C-41DC-B775-B10446026CDE';
DECLARE @RunId uniqueidentifier, @LockResult int, @Categories int, @PrimaryPhones int, @ObservedPhones int;
SELECT TOP (1) @RunId = r.Id
FROM CrawlRuns r JOIN DiscoverySources s ON s.Id = r.SourceId
WHERE r.SourceId = @SourceId AND r.Status = 'Running' AND s.Status = 1 AND s.Revision = r.SourceRevision
  AND s.BaseUrl = 'https://asnafyab.ir/'
ORDER BY r.CreatedAt DESC;
IF @RunId IS NULL THROW 51080, 'No matching current Asnafyab crawl.', 1;

BEGIN TRANSACTION;
EXEC @LockResult = sys.sp_getapplock @Resource = N'Ellam:CrawlOrganizationCheckpoint',
    @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 15000;
IF @LockResult < 0 THROW 51081, 'Could not acquire crawl checkpoint lock.', 1;

-- Recheck inside the transaction so a changed source or stopped crawl is not used.
IF NOT EXISTS (SELECT 1 FROM CrawlRuns r JOIN DiscoverySources s ON s.Id=r.SourceId
               WHERE r.Id=@RunId AND r.Status='Running' AND s.Status=1 AND s.Revision=r.SourceRevision AND s.Id=@SourceId)
    THROW 51082, 'Crawl or source changed before backfill.', 1;

UPDATE o SET o.CategoryId = c.CategoryId, o.Category = c.Name, o.AutoCategorySourceId = c.Id
FROM Organizations o
JOIN CrawlPages p ON p.Url=o.SourceUrl AND p.RunId=@RunId
JOIN SourceCategories c ON c.Id=p.SourceCategoryId AND c.SourceId=@SourceId
WHERE o.SourceId=@SourceId AND p.Processed=1 AND p.CategoryAmbiguous=0
  AND o.CategoryId IS NULL AND (o.Category IS NULL OR LTRIM(RTRIM(o.Category))='');
SET @Categories=@@ROWCOUNT;

DECLARE @Phones TABLE (OrganizationId uniqueidentifier PRIMARY KEY, SourceUrl nvarchar(1000), Number nvarchar(50));
INSERT @Phones (OrganizationId,SourceUrl,Number)
SELECT o.Id,o.SourceUrl,SUBSTRING(o.SourceUrl,21,1000)
FROM Organizations o JOIN IndexedSourcePages p ON p.SourceId=o.SourceId AND p.Url=o.SourceUrl
WHERE o.SourceId=@SourceId AND p.PageType='BusinessDetail' AND (p.HttpStatus IS NULL OR p.HttpStatus BETWEEN 200 AND 299)
  AND o.SourceUrl LIKE 'https://asnafyab.ir/%'
  AND SUBSTRING(o.SourceUrl,21,1000) NOT LIKE '%[^0-9]%'
  AND LEN(SUBSTRING(o.SourceUrl,21,1000)) IN (8,10,11);

UPDATE o SET o.BusinessPhone=p.Number
FROM Organizations o JOIN @Phones p ON p.OrganizationId=o.Id
WHERE o.BusinessPhone IS NULL OR LTRIM(RTRIM(o.BusinessPhone))='';
SET @PrimaryPhones=@@ROWCOUNT;

INSERT OrganizationPhones (Id,OrganizationId,Number,SourceId,SourceUrl,FirstObservedAt,LastObservedAt)
SELECT NEWID(),p.OrganizationId,p.Number,@SourceId,p.SourceUrl,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET()
FROM @Phones p WHERE NOT EXISTS (SELECT 1 FROM OrganizationPhones existing
                                 WHERE existing.OrganizationId=p.OrganizationId AND existing.Number=p.Number);
SET @ObservedPhones=@@ROWCOUNT;

IF @Commit=1 COMMIT TRANSACTION; ELSE ROLLBACK TRANSACTION;
SELECT @Commit AS Applied,@Categories AS Categories,@PrimaryPhones AS PrimaryPhones,@ObservedPhones AS ObservedPhones;
