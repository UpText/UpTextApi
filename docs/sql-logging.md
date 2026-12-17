# SQL logging

SQL logging is optional and asynchronous. Entries can include request and
response bodies, execution times, SQL calls, and error details. Restrict access
to the log table and the developer tools. Large responses can fill a database
even when retention is enabled. Monitor free space on the SQL Server volume
as well as space used by the table.

```sql
EXEC sys.sp_spaceused N'api.log';
```

Retention limits the age of entries. It does not cap the size of the table.
Adjust `SqlLog__RetentionDays` to match traffic and payload sizes.

A single background worker writes logs in queue order. Requests wait for space only when the in-memory queue is full (default 256 entries, configurable via `SqlLog__QueueCapacity`). Each entry can include the full response body. Reduce capacity if large responses put pressure on memory. `MsUsed` excludes queueing and log writes.

Shutdown drains pending entries until the host timeout. A crash, forced shutdown, or failed insert can lose logs. Failed inserts are logged as warnings and are not retried.

## Configure Docker Compose

To log to the same database, add these entries
under `services.uptextapi.environment` in [docker-compose.production.yml](../docker-compose.production.yml),
aligned with `Services__api__SqlConnectionString`. Prepare the log table and
permissions below before running `docker compose -f docker-compose.production.yml up -d` again.

```yaml
      SqlLog__ConnectionString: "${UPTEXT_SQL_CONNECTION:?Set UPTEXT_SQL_CONNECTION in .env}"
      SqlLog__Schema: api
      SqlLog__TableName: log
      SqlLog__CleanupEnabled: "true"
      SqlLog__RetentionDays: "30"
      SqlLog__CleanupBatchSize: "5000"
```

Inside Docker, `localhost` refers to the API container itself. Use `host.docker.internal` when SQL Server runs on your host machine, or the SQL Server container's service name when both containers share a Docker network. If SQL Server runs elsewhere, use its hostname. Set the logging connection string separately from `Services__api__SqlConnectionString`, even when both use the same database.

Use double underscores (`__`) for nested settings in Compose. The SQL user needs the permissions listed below.

Notes:

- `ConnectionString` enables SQL logging and installs the retention background service
- if `ConnectionString` is empty or absent, the retention background service is not installed
- `Schema` defaults to `dbo`, but `api` is recommended so the log table stays with the rest of the service objects
- `TableName` defaults to `log`
- the schema and table name must be simple SQL identifiers using letters, numbers, or `_`
- `CleanupEnabled` defaults to `true`
- `RetentionDays` defaults to `30`
- `CleanupBatchSize` defaults to `5000`

Retention cleanup runs once when the application starts and every 24 hours after
that. Rows older than `RetentionDays` are deleted in batches. Set
`CleanupEnabled` to `false` to retain rows indefinitely.

For local development, `UpTextApi` can create the log table automatically at startup if it does not already exist.

For production, it is better to have `dbo` pre-create `api.log` and grant
`INSERT`, `SELECT`, and `DELETE` to `upservice`. That keeps the runtime account
from needing table-creation permissions.

Recommended setup:

```sql
CREATE TABLE [api].[log](
    [Id] [int] IDENTITY(1,1) NOT NULL,
    [ApiName] [nvarchar](max) NULL,
    [SwaServer] [nvarchar](max) NULL,
    [MsUsed] [int] NULL,
    [TimeStamp] [datetime] DEFAULT GETDATE(),
    [ReturnValue] [int] NULL,
    [RequestBody] [nvarchar](max) NULL,
    [ReturnBody] [nvarchar](max) NULL,
    [ExecString] [nvarchar](max) NULL,
    [jwt] [nvarchar](max) NULL,
    [UnexpectedError] [nvarchar](max) NULL,
    CONSTRAINT [PK_api_log] PRIMARY KEY CLUSTERED ([Id] ASC)
);

CREATE INDEX [IX_log_TimeStamp] ON [api].[log] ([TimeStamp]);

GRANT INSERT, SELECT, DELETE ON [api].[log] TO upservice;
```

## Inspect calls

Use the home page with your HomeKey or supply the `X-Home-Key` header for direct
requests. Calls are grouped by the service in the URL. Two services that share
a database and SQL schema still have separate counts.

Read log entries with `GET /SqlLog`. All query parameters are optional:

- `service`: match the log row's `ApiName`
- `maxHours`: include entries from the last number of hours
- `aboveTime`: include entries taking longer than this number of milliseconds
- `OnlySqlError=true`: include entries with `ReturnValue >= 500`
- `UserError=true`: include entries with `ReturnValue >= 400` and `< 500`
- `Today=true`: include entries since SQL Server midnight
- `procedure`: include entries where `ExecString` starts with `exec {procedure}`
- `FromRow`: zero-based first row to return; defaults to `0`
- `ToRow`: zero-based last row to return, inclusive; defaults to `100`
- `sortBy`: `time`, `service`, `status`, `duration`, `server`, or `sqlExecution`; defaults to `time`
- `sortDirection`: `asc` or `desc`; defaults to `desc`

Rows are returned newest first by default. If both error flags are `true`, all entries with
`ReturnValue >= 400` are returned.

Open `/sql-log-view` for a browser-based query and paging interface. It displays
20 rows per page and applies the same filters as the JSON endpoint.

Get aggregate totals for one service with
`GET /ServiceLogStatus?service=api`. The response contains call, user-error, and
SQL-error counts for the past hour, since midnight in SQL Server's time zone,
and across all retained entries.

The home page displays these totals for every configured service. Each value
links to `/sql-log-view` with the matching service, time, and error filters.

Typical uses:

- trace API calls during development
- inspect request and response payloads when debugging procedure behavior
- monitor status codes and execution times
- capture unexpected SQL or application errors for later review

[Back to UpTextApi](../README.md)
