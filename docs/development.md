# Run From Source

This section is for developers who want to change or debug UpTextApi. Install
the .NET 10 SDK and run the following command from the repository root.

```sh
dotnet run --project src/UpTextApi/UpTextApi.csproj
```

To debug, open `src/UpTextApi/UpTextApi.csproj` in your IDE, select the `http`
launch profile, and start the debugger. Development uses `DemoKey` if no HomeKey
is configured.

## Application settings

The application reads [appsettings.json](../src/UpTextApi/appsettings.json).
For local overrides, create `src/UpTextApi/appsettings.Development.json`.
Environment variables override file settings. Keep real credentials out of
source control.

Minimal configuration example:

```json
{
  "SQLWEBAPI": { "HOMEKEY": "replace-with-a-private-home-key" },
  "JWT_SECRET": "replace-with-a-long-random-secret",
  "JWT_ISSUER": "UpTextApi",
  "JWT_AUDIENCE": "UpTextApiClient",
  "JWT_HOURS": "8",
  "Cors": {
    "AllowedOrigins": []
  },
  "Services": {
    "api": {
      "SqlSchema": "api",
      "TableSchema": "dbo",
      "SqlGenerator": true,
      "SqlConnectionString": "Server=localhost,1433;Initial Catalog=MyDb;User ID=upservice;Password=REPLACE_ME;Encrypt=False;TrustServerCertificate=True;"
    }
  }
}
```

Secret placeholders can be used inside configuration values that contain secrets, for example:

```json
{
  "Services": {
    "api": {
      "SqlConnectionString": "Server=localhost,1433;Initial Catalog=MyDb;User ID=upservice;Password={{secret:uptextapi_sql_password}};Encrypt=False;TrustServerCertificate=True;"
    }
  },
  "JWT_SECRET": "{{secret:uptextapi_jwt_secret}}"
}
```

At runtime, `{{secret:uptextapi_sql_password}}` is resolved from either an environment variable named `uptextapi_sql_password` or `UPTEXTAPI_SQL_PASSWORD`, or from a Docker Secret file at `/run/secrets/uptextapi_sql_password`. Set `UPTEXTAPI_SECRETS_DIRECTORY` to use a different secrets directory.

## Local SQL logging

For optional [SQL logging](sql-logging.md), add `SqlLog` alongside `Services`
in your local settings. This example connects directly to SQL Server on the
development machine.

```json
{
  "SqlLog": {
    "ConnectionString": "Server=localhost,1433;Initial Catalog=MyDb;User ID=upservice;Password=REPLACE_ME;Encrypt=False;TrustServerCertificate=True;",
    "Schema": "api",
    "TableName": "log",
    "QueueCapacity": 256,
    "CleanupEnabled": true,
    "RetentionDays": 30,
    "CleanupBatchSize": 5000
  }
}
```

## Build a local image

```sh
docker build -f src/UpTextApi/Dockerfile -t uptextapi:local src
```

To run this build, set `image: uptextapi:local` in your local Compose file.

## Project Layout

- [`src/UpTextApi/Program.cs`](../src/UpTextApi/Program.cs) bootstraps the API
- [`src/UpTextApi/Endpoints/SqlWebApi.cs`](../src/UpTextApi/Endpoints/SqlWebApi.cs) exposes the SQL-backed REST endpoints
- [`src/UpTextApi/Endpoints/ServiceOpenApi.cs`](../src/UpTextApi/Endpoints/ServiceOpenApi.cs) generates service-specific OpenAPI
- [`src/UpTextApi/Endpoints/SwaggerUi.cs`](../src/UpTextApi/Endpoints/SwaggerUi.cs) serves Swagger UI
- [`src/UpTextApi/Endpoints/SqlGenFunc.cs`](../src/UpTextApi/Endpoints/SqlGenFunc.cs) can generate CRUD stored procedure templates

[Back to UpTextApi](../README.md)
