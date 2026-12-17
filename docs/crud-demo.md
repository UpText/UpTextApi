# Complete CRUD Demo

This demo is written for a DBA working in SQL Server Management Studio (SSMS). At the end, you will have:

- a new SQL Server database
- an `api` schema that holds the REST-facing stored procedures
- an `upservice` login and user with minimal permissions
- a `dbo.customers` table with demo data
- CRUD stored procedures for `Customer`
- an `UpTextApi` container running from Docker Hub

## 1. Create the demo database in SSMS

[Download customers.sql](../samples/customers.sql) and open it in SSMS on a
development instance. Use an account that can create databases, logins, and
database objects. If `upservice` does not exist, change the initial value of
`@password` in the script to a unique password. Otherwise use the existing
login password in Compose.

Run the entire script. It creates `UpTextApiDemo` and seeds `dbo.customers`
when the table is new. Rerunning replaces the five demo procedures and preserves
existing rows. Use a dedicated demo database. The endpoints allow unauthenticated
writes, so keep the demo local.

## 2. Verify the database objects in SSMS

You should now see:

- database `UpTextApiDemo`
- schema `api`
- table `dbo.customers`
- procedures `api.customers_get`, `api.customers_post`, `api.customers_put`, `api.customers_delete`, and `api.customers_openapi`
- database user `upservice`

You can also validate the seed data directly in SSMS:

```sql
USE UpTextApiDemo;
GO

SELECT * FROM dbo.customers ORDER BY Id;
GO
```

To test the GET procedure directly in SSMS, supply its output parameter.

```sql
DECLARE @total_rows int;
EXEC api.customers_get @first_row = 0, @last_row = 24, @total_rows = @total_rows OUTPUT;
SELECT @total_rows AS MatchingCustomers;
```

## 3. Start the demo with Docker Compose

Start at [step 3 of the Quick Start](../README.md#3-start-uptextapi) with `Database=UpTextApiDemo` and the
`upservice` password from the demo setup. Run `docker compose up -d` after changing
the connection string. Get the new HomeKey from `docker compose logs uptextapi`
and enter it on the [home page](http://localhost:5092) before opening Swagger UI.

## 4. Try the endpoints

Open [the customers collection](http://localhost:5092/api/customers). A fresh
database returns Ada Lovelace, Grace Hopper, and Linus Torvalds. On the home page,
choose **Swagger UI for api** to try the operations below.

- `GET /api/customers`
- `GET /api/customers/{id}`
- `POST /api/customers`
- `PUT /api/customers/{id}`
- `DELETE /api/customers/{id}`

To fetch the OpenAPI document directly, set `HOME_KEY` to the temporary
HomeKey in your shell and run this Bash example.

```bash
curl -H "X-Home-Key: $HOME_KEY" http://localhost:5092/api/swagger.json
```

## 5. Optional command-line tests

Create a customer:

```bash
curl -X POST http://localhost:5092/api/customers \
  -H "Content-Type: application/json" \
  -d '{"name":"Margaret Hamilton","email":"margaret@example.com","city":"Boston"}'
```

Use the ID returned by the POST for the update and delete tests. The following
Bash example assumes the new customer has ID `4`. Check the ID before deleting.

```bash
id=4
curl -X PUT "http://localhost:5092/api/customers/$id" -H "Content-Type: application/json" -d '{"city":"Oslo"}'
curl -X DELETE "http://localhost:5092/api/customers/$id"
```

The GET procedure already supports [paging, sorting, and filtering](api-reference.md#paging-sorting-and-filtering).
POST and PUT pass `@total_rows OUTPUT` when they call it to return the saved row.

[Back to UpTextApi](../README.md)
