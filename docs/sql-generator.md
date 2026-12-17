# SQL Generator

`UpTextApi` can generate starter SQL for a table.

Routes:

- `/SqlGenerator`
- `/{service}/sql-generator`
- `/sql-generator/{service}/{tableSchema}` (HTML UI)

Open the generator from the home page after entering your HomeKey.
For a direct call, set `HOME_KEY` to that value in your shell. This Bash example
uses the [customers demo](crud-demo.md).

```bash
curl -H "X-Home-Key: $HOME_KEY" "http://localhost:5092/api/sql-generator?Table-schema=dbo&Table=customers&http-verb=all"
```

Review the generated SQL and run it in SSMS with a deployment account.
The API login needs visibility of the source table metadata to generate code.

Supported values for `http-verb`:

- `get`
- `post`
- `put`
- `delete`
- `all`

Optional flags:

- `Paging=true`
- `Sort=true`
- `Search=true`
- `Auth=true` (adds `@auth_email`)

Tables with a `tenant` column automatically receive a required `@auth_tenant`
parameter matching the column type, regardless of the `Auth` flag. Generated GET,
PUT, and DELETE procedures filter by `tenant = @auth_tenant`, including existence
checks. POST inserts the authenticated tenant, and PUT leaves the tenant unchanged.
POST and PUT pass authentication parameters to the generated GET procedure.

For the `api` service in Compose, set `Services__api__SqlGenerator` to `false` to disable SQL generation and
hide that service's generator link from the home page. The setting defaults to
`true` for backward compatibility.

Set `Services__api__TableSchema` to the schema containing the source tables.
It defaults to `dbo` and is included in the SQL generator UI URL.

[Back to UpTextApi](../README.md)
