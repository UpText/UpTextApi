# API reference

## Routes and procedure parameters

The first path segment selects a service. UpTextApi looks up that service's
connection and schema, then combines the resource name and HTTP method.
See the [route mapping table](../README.md#how-it-works).

The main route is:

```text
/{service}/{resource}
/{service}/{resource}/{id}
```

UpTextApi caches parameter definitions for five minutes per service and
procedure. After adding or changing a parameter, allow up to five minutes
for the cached definition to expire. Editing only the procedure body does
not require a metadata refresh.

## Useful Stored Procedure Conventions

UpTextApi recognizes the following stored procedure conventions.

- `@id` is filled from `/resource/{id}` when not present in the query string
- `@requestBody` receives the raw request body
- `@requestHeaders` receives request headers as JSON
- `@url` receives the full request URL
- `@passwordHash` can be derived from an incoming `password`
- `@body` output can replace the normal response payload
- `@total_rows` output can control paging totals
- non-zero SQL return values are used as HTTP status codes

## Binary Responses

Stored procedures can also return files or images.

If a result contains:

- first column named `content_type`
- second column containing bytes

then `UpTextApi` returns that as a binary HTTP response.

## Paging, Sorting, And Filtering

UpTextApi populates the following parameters when a stored procedure declares them.

- `@first_row`
- `@last_row`
- `@sort_field`
- `@sort_order`
- `@filter`

Example request:

```bash
curl --get "http://localhost:5092/api/customers" --data-urlencode 'range=[0,24]' --data-urlencode 'sort=["Name","ASC"]' --data-urlencode 'filter=ada'
```

This Bash example requests the first 25 matching records, sorted by name.
The [customers demo](crud-demo.md) treats `filter` as a text search.
For paged collection responses, set `@total_rows OUTPUT` to the full count
before paging so the client receives the correct `Content-Range` total.

## OpenAPI And Swagger UI

`UpTextApi` generates documentation automatically.

Built-in docs endpoints:

- `/swagger.json` for the app-level OpenAPI document
- `/{service}/swagger.json` for service-specific SQL-generated OpenAPI
- `/docs` for Swagger UI
- `/docs/{service}` for a service Swagger UI page

Enter the HomeKey on the home page to use Swagger UI. For a direct request,
set `HOME_KEY` in your shell and send it in a header.

```bash
curl -H "X-Home-Key: $HOME_KEY" http://localhost:5092/api/swagger.json
```

### Add better docs with `<resource>_openapi`

You can enrich generated docs with a companion procedure:

```text
api.customers_openapi
```

It returns rows describing summaries, descriptions, parameter descriptions, tags, and response descriptions.

Example:

```sql
CREATE OR ALTER PROCEDURE api.customers_openapi
AS
SELECT
    operation,
    class,
    name,
    property,
    value
FROM (VALUES
    ('*',      'parameter', 'Id',    'description', 'customer id'),
    ('get',    'operation', '',      'summary',     'Get one or many customers'),
    ('post',   'operation', '',      'summary',     'Create a customer'),
    ('put',    'operation', '',      'summary',     'Update a customer'),
    ('delete', 'operation', '',      'summary',     'Delete a customer'),
    ('*',      'response',  '404',   'description', 'customer not found')
) AS Data(operation, class, name, property, value);
GO
```

For the full list of metadata fields, see [`ServiceOpenApi.md`](ServiceOpenApi.md).

[Back to UpTextApi](../README.md)
