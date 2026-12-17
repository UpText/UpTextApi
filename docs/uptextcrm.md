# UpTextCRM example

UpTextCRM shows how UpTextApi can serve as the backend for a complete CRM
application, with companies, contacts, deals, tasks, and notes. Its React frontend
calls the `crmapi` service over HTTP, and UpTextApi executes the corresponding
SQL Server stored procedures. CRM tables live in the `crm` schema, while API
procedures live in `crmapi`.

Sign in with tenant `demo`, email `demo@local.com`, and password `demo123+`. [Open UpTextCRM](https://crm.uptext.com/#login/demo/demo@local.com)

Enter `DemoKey` as the HomeKey to explore the API tools. [Open the UpTextApi home page](https://api.uptext.com)

## Multi-Tenant Architecture

Multiple organizations use the same application, API, and database. Shared CRM
tables carry a `tenant` value, and each tenant has its own users, configuration,
and CRM records.

At login, the user supplies a tenant and credentials. The login procedure checks
the account within that tenant, and UpTextApi issues a JWT containing the returned
identity claims. On authenticated requests, UpTextApi maps token claims to
procedure parameters such as `@auth_tenant`. CRM procedures use that value to
scope reads and writes to the signed-in tenant. For example, the contacts query
filters with `WHERE tenant = @auth_tenant`.

Tenant separation is therefore enforced by the SQL procedures using authenticated
claims. New procedures must apply the same tenant checks, including when looking
up related records.

## API home page and developer tools

The API home page provides a starting point for the configured services:

- **Logs**: view call and error totals, follow links to filtered log entries, and
  inspect request details, responses, SQL execution times, and errors.
- **Code generation**: generate starter CRUD stored procedures from SQL tables,
  then adapt them to the CRM's business rules and tenant checks.
- **Swagger UI**: browse the generated API documentation and try requests against
  the service, including authenticated endpoints with a bearer token.

Available tools depend on the deployment configuration. When a HomeKey is
configured, enter it on the home page to access logs, generation, and Swagger.
CRM endpoints use their own JWT authentication.

## Run the UpTextCRM stack with Docker Compose

The [UpCrmCompose project](https://github.com/UpText/UpCrmCompose) brings together:

- **UpTextCRM**: the browser frontend, using the `uptext/uptextcrm` image.
- **UpTextApi**: the REST API, using the `uptext/uptextapi` image.
- **SQL Server**: the CRM database, with persistent storage.
- **Database initialization**: a one-shot container that publishes the CRM database
  package (`dacpac`), configures the API database user, and seeds initial tenants.

With Git and Docker Compose installed, clone the repository and enter its directory:

```bash
git clone https://github.com/UpText/UpCrmCompose.git
cd UpCrmCompose
```

Copy the example configuration:

```bash
cp .env.example .env
```

Set the passwords, JWT secret, and public URLs in `.env`. Choose available ports, then start the stack from the `UpCrmCompose` directory.

```bash
docker compose up --build -d
```

Compose waits for SQL Server to become healthy and for database initialization to
complete before starting the API. Configuration connects the frontend to the API
and the API to SQL Server. An override also supports an existing SQL Server.

See the README in the UpCrmCompose repository for details.

[Back to UpTextApi](../README.md)
