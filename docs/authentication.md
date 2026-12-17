# JWT Authentication

UpTextApi uses stored procedure names and parameters to issue JWTs and protect endpoints.

## 1. `login_post` can generate a token

If you create a procedure named `login_post`, `UpTextApi` can turn its result into a JWT response:

```text
POST /api/login
```

**UpTextApi does not store plaintext user passwords.** With the built-in
`@passwordHash` workflow, UpTextApi handles hashing and verification. Your
database stores only the salted **Argon2id** hash. You don't need to implement
password hashing in T-SQL.

- **Registration and password changes.** UpTextApi generates a fresh random
  salt and sends the encoded hash to your procedure through `@passwordHash`.
  Declare this parameter instead of `@password` to keep plaintext out of SQL Server.
- **Login.** Your procedure looks up the user and returns the stored hash through
  `@passwordHash nvarchar(256) OUTPUT`, along with a row or JSON object of claims.
  UpTextApi verifies the submitted password using a fixed-time hash comparison
  and removes the hash before building the JWT or response.

After successful verification, the API responds with
`200 OK` and `Content-Type: text/plain`. The response body is the raw JWT token,
without JSON wrapping or quotation marks.

If the account is missing or the password is incorrect, UpTextApi returns
`401 Unauthorized` with `{"message":"Invalid username or password"}`.

### Argon2id settings and SQL login procedure

Each hash uses a cryptographically random 16-byte salt, 19 MiB of memory,
2 iterations, parallelism 1, and a 32-byte result. The fresh salt means that
two users who choose the same password get different hashes.

Store the complete encoded value in a `varchar(256)` or `nvarchar(256)` column.
It includes the algorithm, version, parameters, salt, and hash.
Client-supplied `passwordHash`
values are ignored. A missing password supplies SQL NULL; creation procedures must
reject it, and update procedures must handle it explicitly.

`login_post` looks up the account by username and returns its stored hash, rather
than comparing a newly calculated hash in SQL. Adapt table and column names to your
database:

```sql
CREATE OR ALTER PROCEDURE api.login_post
    @username nvarchar(200),
    @passwordHash nvarchar(256) = NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET @passwordHash = NULL;

    SELECT @passwordHash = PasswordHash
    FROM dbo.Users
    WHERE Username = @username;

    IF @passwordHash IS NULL RETURN 401;

    SELECT Id AS userid, Username AS username
    FROM dbo.Users
    WHERE Username = @username;
    RETURN 200;
END;
```

Use a unique username constraint. Return only non-sensitive claims in the result
row; never SELECT the password hash into the result set. The API initializes the
output hash to NULL, verifies it after SQL completes, and rejects missing hashes,
unsupported hash formats, wrong passwords, and unsuccessful SQL status codes.
This lookup procedure runs **before** password verification: it must not record a
successful login or perform privileged side effects. Send credentials in a JSON
POST body over HTTPS, not in URLs.

## 2. `@auth_*` parameters protect endpoints

If a stored procedure has parameters like:

```sql
@auth_userid nvarchar(100)
```

then `UpTextApi`:

- expects `Authorization: Bearer <token>`
- validates the JWT
- reads the matching claim from the token
- injects it into the stored procedure parameter
- marks the endpoint as secured in OpenAPI

This example uses the same `dbo.Users` columns as `login_post`.

```sql
CREATE OR ALTER PROCEDURE api.profile_get
    @auth_userid nvarchar(100)
AS
SELECT
    Id AS userid,
    Username AS username
FROM dbo.Users
WHERE Id = @auth_userid;
GO
```

Call it:

```bash
curl http://localhost:5092/api/profile \
  -H "Authorization: Bearer YOUR_TOKEN"
```

## Protect the request body

Keep `@requestBody` off password-handling procedures. It contains the raw request,
including any submitted password. Pass only the parameters each procedure needs.
The HomeKey grants access to developer tools. API clients use a bearer token for
protected endpoints.

For Microsoft sign-in, see [Microsoft Entra login](entra-login.md).

[Back to UpTextApi](../README.md)
