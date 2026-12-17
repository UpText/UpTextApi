# UpTextApi

**Your stored procedures are your API.**

UpTextApi lets SQL professionals build, secure, document, and monitor REST APIs
directly from SQL Server without writing application code.

[Quick Start](#quick-start) · [Live demo](#see-uptextapi-in-action) · [Production deployment](#production-deployment) · [Troubleshooting](#troubleshooting) · [Documentation](#documentation)

## Why UpTextApi?

- **Build APIs in SQL.** Write stored procedures in your usual SQL editor. A procedure named `customers_get` handles GET requests for customers.
- **Control the SQL that runs.** Choose the queries, inspect their execution plans, and tune them in SQL Server.
- **Apply least privilege.** Grant the service account `EXECUTE` on a dedicated API schema. Grant additional permissions only for features that need them, such as SQL logging.
- **Use verified identity in your queries.** Define JWT claims in your login procedure. UpTextApi validates the token and passes matching claims to parameters such as `@auth_tenant`.
- **Use built-in password hashing.** UpTextApi hashes and verifies passwords with Argon2id. With `@passwordHash`, your procedures store only the salted hash.
- **Separate infrastructure from business logic.** UpTextApi handles HTTP routing, token validation, and JSON serialization. Your business rules stay in SQL.
- **Get automatic API documentation.** UpTextApi generates an OpenAPI document for each service. Explore and test the endpoints in Swagger UI.
- **Troubleshoot production issues.** Use built-in SQL logging to see which procedures ran, how long they took, and which calls failed.
- **Deploy endpoints independently.** Add or change stored procedures in the configured schema without rebuilding the API application.
- **Reduce maintenance.** Keep the endpoint definition in the procedure without maintaining separate controllers, data access code, object mappings, or handwritten API documentation.

## See UpTextApi in action

[Open UpTextCRM](https://crm.uptext.com/#login/demo/demo@local.com) and sign in
with tenant `demo`, email `demo@local.com`, and password `demo123+`. Browse
companies and contacts, then open [api.uptext.com](https://api.uptext.com)
and enter `DemoKey` as the HomeKey to explore the `crmapi` service.

**Run the complete application with Docker.** The live demo uses
[UpCrmCompose](https://github.com/UpText/UpCrmCompose). Follow the setup
instructions in that repository to start SQL Server, initialize the CRM
database, and run UpTextApi and the UpTextCRM web app with Docker Compose.

[How UpTextCRM uses SQL Server](docs/uptextcrm.md) explains how the procedures
use JWT claims to keep each tenant's records separate.

## How It Works

<img src="docs/diagrams/architecture.png" alt="An app sends HTTP requests to UpTextApi, which executes stored procedures in SQL Server" width="800">

Your application sends HTTP requests to UpTextApi. UpTextApi invokes the
corresponding SQL Server stored procedure and returns the result to the
application. You write the procedures in your existing SQL editor, and the API
layer calls them without generating dynamic SQL for your queries.

The first URL segment selects a service. Each service has a database connection
and a procedure schema. One container can host several services.

For a service and schema both named `api`, the HTTP method determines the
procedure suffix. These abbreviated calls show the routing. UpTextApi also
binds request fields and output parameters declared by the procedure.

| HTTP request | Stored procedure call |
| --- | --- |
| `GET /api/customers` | `EXEC api.customers_get` |
| `GET /api/customers/1` | `EXEC api.customers_get @id = 1` |
| `POST /api/customers` | `EXEC api.customers_post` |
| `PUT /api/customers/1` | `EXEC api.customers_put @id = 1` |
| `DELETE /api/customers/1` | `EXEC api.customers_delete @id = 1` |

The [API reference](docs/api-reference.md) covers parameter
binding, paging, sorting, filtering, and binary responses.

## Requirements

| Component | Required for the Docker setup? |
| --- | --- |
| SQL Server | Yes, either local or remote |
| Docker with Compose | Yes, Docker Desktop in Linux container mode or Docker Engine with Compose |
| .NET on the host | No, the image includes the runtime |
| IIS, Entity Framework, Visual Studio, or C# | No |
| Azure subscription | No |

## Quick Start

Use an existing SQL Server database and Docker Compose on Windows, macOS, or
Linux. You only need the API container. No .NET SDK or `.env` file is required.

### 1. Prepare your database (optional)

Skip this step if you already have a dedicated login that can connect to your
database and execute procedures in your API schema.

**Why use a service account from the start?** A personal or administrator login
can hide missing permissions during testing. Using `upservice` from the first
request lets you test with the permissions the API will actually use. The
script grants access to connect and execute procedures in `api` without granting
direct table access. You can also rotate the API password independently of
your own login.

In SQL Server Management Studio (SSMS), select your application database and
run the script with an account that can create logins, schemas, and users and
grant permissions. Replace `REPLACE_ME` with a strong, unique password for a
new login. Use a dedicated schema because the grant covers both existing and
future procedures in it.

```sql
IF SUSER_ID(N'upservice') IS NULL
BEGIN
    CREATE LOGIN [upservice] WITH PASSWORD = 'REPLACE_ME';
END;

IF NOT EXISTS (SELECT 1 FROM sys.sql_logins WHERE name = N'upservice')
    THROW 50001, 'Expected upservice to be a SQL Server login.', 1;

IF SCHEMA_ID(N'api') IS NULL
    EXEC(N'CREATE SCHEMA [api] AUTHORIZATION [dbo];');

IF DATABASE_PRINCIPAL_ID(N'upservice') IS NULL
    CREATE USER [upservice] FOR LOGIN [upservice];

IF NOT EXISTS (
    SELECT 1 FROM sys.database_principals
    WHERE name = N'upservice' AND sid = SUSER_SID(N'upservice')
)
    THROW 50002, 'Check the existing upservice user and login mapping.', 1;

GRANT CONNECT TO [upservice];
GRANT EXECUTE ON SCHEMA::[api] TO [upservice];
GO
```

You can rerun the script. It creates only missing objects and reapplies the
grants. It preserves existing passwords and any broader permissions, so check
those before reusing an account. [SQL logging](docs/sql-logging.md) requires additional
permissions if you enable it.

### 2. Create your first endpoint

Run this example in the same database. It replaces the definition of
`api.hello_get` if it already exists. To keep an existing endpoint, skip
this step and test that endpoint in step 4.

```sql
CREATE OR ALTER PROCEDURE api.hello_get
AS
BEGIN
    SET NOCOUNT ON;
    SELECT DB_NAME() AS DatabaseName, 'Hello from UpTextApi!' AS Message;
END;
GO
```

### 3. Start UpTextApi

[Download docker-compose.yml](https://raw.githubusercontent.com/UpText/UpTextApi/main/docker-compose.yml)
into a private folder outside source control. Edit the connection string in
that file. Replace `MyDb` with your database name and `REPLACE_ME` with your
password. If you use a different SQL Server login, replace `upservice` with
its name. Write `$$` for a literal dollar sign and `''` for
a single quote inside the YAML single-quoted value.

The example uses `host.docker.internal,1433` for SQL Server on the Docker host.
Enable TCP/IP on that port or specify your server and port. The sample disables
encryption for local testing. Use TLS with certificate validation for remote SQL Server.

Use the existing login password if `upservice` was already present.
For another schema, uncomment `Services__api__SqlSchema` and set its value.

Open a terminal in the folder containing `docker-compose.yml` and run the following command. This works on Windows, macOS and Linux using any shell.

```sh
docker compose up -d
```

Open [localhost:5092/ping](http://localhost:5092/ping) to check that the API responds.
To see the temporary HomeKey for Swagger, run `docker compose logs uptextapi`.

### 4. Test your API

Open [localhost:5092/api/hello](http://localhost:5092/api/hello).
Seeing your database name confirms the API reached SQL Server. The example
is public to callers who can reach the API. Remove it after testing with
`DROP PROCEDURE api.hello_get` if you created it for this exercise.

## Explore

Open [the home page](http://localhost:5092), enter the temporary HomeKey from
the container logs, and choose **Swagger UI for api**. Try a request and
compare it with the procedure in SSMS.

- [Complete CRUD demo](docs/crud-demo.md) walks through a sample database.
- [SQL generator](docs/sql-generator.md) generates starter procedures from tables in `dbo`.
- [JWT authentication](docs/authentication.md) protects individual endpoints. The HomeKey protects developer tools only.
- [SQL logging](docs/sql-logging.md) records calls and execution times when configured. It is off by default.

The Quick Start sets `ASPNETCORE_ENVIRONMENT=Evaluation` and publishes port 5092
on loopback only. Each start generates a fresh HomeKey and JWT signing key.
Only the HomeKey appears in the logs. Previous tokens and keys expire on restart.
Keep this mode local. Run `docker compose down` when finished.

## Production Deployment

Use [docker-compose.production.yml](docker-compose.production.yml) with
[.env.example](.env.example) in a separate private folder. Copy `.env.example`
to `.env` and fill in all three settings. Keep credentials out of source control.
Stop the evaluation container first if it is using port 5092.

The example connection string targets local testing. For production, use the
SQL Server hostname on its trusted certificate and set
`Encrypt=True;TrustServerCertificate=False;` before starting the container.

| Setting | What to enter |
| --- | --- |
| `UPTEXT_SQL_CONNECTION` | Set the database and password. Keep `upservice` if you created it in the Quick Start. Keep the outer single quotes so Compose treats `$` literally. |
| `UPTEXT_JWT_SECRET` | A private signing key for JWTs. Generate 32 random bytes and encode them as 64 hexadecimal characters. |
| `UPTEXT_HOME_KEY` | A separate random key for Swagger, the SQL generator, and logs. Use the same generation method. |

```sh
docker compose -f docker-compose.production.yml config --quiet
docker compose -f docker-compose.production.yml up -d
```

Open [the home page](http://localhost:5092) on the server and enter
`UPTEXT_HOME_KEY` to access the developer tools. Try an endpoint to check SQL connectivity.

Production and staging require persistent keys at startup. Compose passes
`UPTEXT_HOME_KEY` and `UPTEXT_JWT_SECRET` to the container as `SQLWEBAPI__HOMEKEY`
and `JWT_SECRET`. The default JWT issuer is `UpTextApi`, the audience is
`UpTextApiClient`, and tokens last eight hours.

### HTTPS and reverse proxy

The production file publishes the API on `127.0.0.1:5092`. Configure an HTTPS
reverse proxy on the same host to forward requests to `http://127.0.0.1:5092`.
Use a certificate for your public hostname and check `/ping` through the public
URL. Keep the API port bound to loopback.

### Update the container

Run these commands from the production folder to pull the latest image,
apply it, and check the container status.

```sh
docker compose -f docker-compose.production.yml pull
docker compose -f docker-compose.production.yml up -d
docker compose -f docker-compose.production.yml ps
```

After editing `.env` or the Compose file, rerun just the `up -d` command.
To troubleshoot startup, run `docker compose -f docker-compose.production.yml logs --tail 100 uptextapi`.

### CORS configuration

If a browser application calls the API from another origin, add its exact
origin under `services.uptextapi.environment` in the production Compose file.
Use one numbered entry per origin, starting at zero.

```yaml
      Cors__AllowedOrigins__0: "https://app.example.com"
      Cors__AllowedOrigins__1: "https://admin.example.com"
```

Omit these entries for same-origin applications. By default, UpTextApi sends
no CORS allow headers.

### SQL logging and retention

SQL logging is optional and asynchronous. Request and response bodies can make
the log table grow quickly. [Configure SQL logging](docs/sql-logging.md) to
grant the required permissions, choose a retention period, and monitor storage.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| `/ping` works but database calls fail | Check the SQL Server host, TCP port, and firewall. Inside the container, `localhost` refers to the container itself. |
| SQL Server rejects the login | Check SQL authentication, the password, and the login's user mapping in the target database. |
| Procedure not found | Check the service name, schema, HTTP method suffix, and `EXECUTE` permission. |
| Swagger or the SQL generator returns 401 | Enter the current HomeKey on the home page. In evaluation mode, check the latest startup message with `docker compose logs uptextapi`. |
| An API endpoint returns 401 | Check the bearer token and the claims required by the procedure's `@auth_*` parameters. |
| New procedure parameters are missing | Parameter definitions are cached for up to five minutes. Body-only changes do not need a cache refresh. |
| No SQL log entries appear | Check `SqlLog__ConnectionString`, table permissions, and the service name in the URL. Two services using the same database have separate counts. |
| Database storage is filling up | Check the size of the log table and the response bodies. Retention limits age, not total size. |

## Documentation

| Guide | What it covers |
| --- | --- |
| [Complete CRUD demo](docs/crud-demo.md) · [customers.sql](samples/customers.sql) | Create a sample database and test all four HTTP methods. |
| [API reference](docs/api-reference.md) | Map routes, parameters, responses, and OpenAPI metadata. |
| [SQL generator](docs/sql-generator.md) | Generate procedures from existing tables. |
| [Authentication](docs/authentication.md) · [Microsoft Entra](docs/entra-login.md) | Verify passwords, issue JWTs, and protect endpoints. |
| [SQL logging](docs/sql-logging.md) | Set up permissions, retention, and per-service monitoring. |
| [File storage](docs/filesystem-storage.md) · [Signed files](docs/signed-files.md) | Store attachments and provide download links. |
| [UpTextCRM](docs/uptextcrm.md) | Explore multi-tenancy and run the CRM stack locally. |
| [Development](docs/development.md) | Run from source, debug, and build a local image. |

## Contributing

When reporting an issue, include the HTTP method, route, expected result,
and a minimal SQL example. Remove passwords, tokens, and customer data.
For code changes, see the [development guide](docs/development.md).
