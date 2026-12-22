-- Manual QA only. No query text, bodies, paths, identifiers of people or filenames.
IF DB_NAME() <> N'db42454' THROW 51000, 'QA database required', 1;
DECLARE @now datetime2 = SYSUTCDATETIME();
DECLARE @sinceIST datetime2 = DATEADD(day,-7,DATEADD(minute,330,@now));
-- For a post-release check set @sinceIST to the release timestamp in India.
SELECT CONVERT(date,RequestTime) AS dayIST, COUNT_BIG(*) AS requests,
 COUNT_BIG(CASE WHEN DATALENGTH(RequestBody)>0 THEN 1 END) AS requestFields,
 COUNT_BIG(CASE WHEN DATALENGTH(ResponseBody)>0 THEN 1 END) AS responseFields,
 COUNT_BIG(CASE WHEN DATALENGTH(QueryString)>0 THEN 1 END) AS queryFields,
 COUNT_BIG(CASE WHEN DATALENGTH(IpAddress)>0 THEN 1 END) AS ipFields
FROM dbo.ApiLogs WHERE RequestTime>=@sinceIST
GROUP BY CONVERT(date,RequestTime) ORDER BY dayIST;

;WITH blobs AS (
 SELECT CASE WHEN ProductId IS NOT NULL THEN 'Product' WHEN CategoryId IS NOT NULL THEN 'Category' ELSE 'Other' END bucket, Data FROM dbo.Images
 UNION ALL SELECT 'Gallery', Data FROM dbo.Galleries
 UNION ALL SELECT 'Hero', Data FROM dbo.HomeHeroImages
), media AS (
 SELECT bucket, DATALENGTH(Data) bytes,
 CASE WHEN SUBSTRING(Data,1,4)=0x52494646 AND SUBSTRING(Data,9,4)=0x57454250 THEN 'WebP'
 WHEN SUBSTRING(Data,1,8)=0x89504E470D0A1A0A THEN 'PNG'
 WHEN SUBSTRING(Data,1,3)=0xFFD8FF THEN 'JPEG' ELSE 'Other' END encoding FROM blobs
)
SELECT bucket, encoding, COUNT_BIG(*) AS stored, MAX(bytes) largestBytes,
 COUNT_BIG(CASE WHEN bytes>1048576 THEN 1 END) oversized
FROM media GROUP BY bucket,encoding;

BEGIN TRY
 EXEC sys.sp_executesql N'
 SELECT q.query_id, p.plan_id,
 CASE WHEN qt.query_sql_text LIKE ''%ApiLogs%'' THEN ''Logs''
 WHEN qt.query_sql_text LIKE ''%Galleries%'' THEN ''Gallery''
 WHEN qt.query_sql_text LIKE ''%Images%'' THEN ''Images''
 WHEN qt.query_sql_text LIKE ''%Categories%'' THEN ''Categories''
 WHEN qt.query_sql_text LIKE ''%Products%'' THEN ''Products''
 ELSE ''Other'' END AS family,
 SUM(r.count_executions) executions,
 SUM(r.avg_duration*r.count_executions)/NULLIF(SUM(r.count_executions),0)/1000.0 avgMs,
 SUM(r.avg_logical_io_reads*r.count_executions)/NULLIF(SUM(r.count_executions),0) avgReads,
 MAX(r.max_duration)/1000.0 maxMs
 FROM sys.query_store_query q JOIN sys.query_store_query_text qt ON qt.query_text_id=q.query_text_id
 JOIN sys.query_store_plan p ON p.query_id=q.query_id
 JOIN sys.query_store_runtime_stats r ON r.plan_id=p.plan_id
 JOIN sys.query_store_runtime_stats_interval i ON i.runtime_stats_interval_id=r.runtime_stats_interval_id
 WHERE q.query_id IN (41,154,9,185) AND i.start_time>=DATEADD(day,-7,SYSUTCDATETIME())
 AND i.end_time<=SYSUTCDATETIME() AND r.execution_type=0
 GROUP BY q.query_id,p.plan_id,qt.query_sql_text';
END TRY
BEGIN CATCH
 SELECT ERROR_NUMBER() AS QueryStoreError;
END CATCH;
