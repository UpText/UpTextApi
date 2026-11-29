# Signed SQL file downloads

File bytes remain in the existing tenant-scoped SQL `objects` table. This phase
adds protected URL issuance and short-lived download capabilities, without
changing uploads or moving existing data.

## Configuration

For services using `SqlSchema: crmapi`, the object schema defaults to `crm`.
Other services can opt into file downloads by setting
`Services:<service>:FileStorageSchema` and implementing the same internal file
procedures in their configured `SqlSchema`. Those procedures control the backing
storage schema. The configured database principal needs only the existing EXECUTE
permission on the API schema, not direct SELECT access to file tables.

Deploy `crmapi.file_download_lookup` and `crmapi.file_download_content` from the
CRM database project before starting the updated API. Both receive the trusted
tenant explicitly. Their names deliberately lack an HTTP verb suffix so the
generic REST executor cannot expose them as resources.

Optional global settings:

```json
{
  "FileUrls": {
    "LifetimeSeconds": 300,
    "SigningKey": "<shared secret reference>"
  }
}
```

`LifetimeSeconds` is clamped to 30–900 seconds. Grants never outlive the JWT used
to request them. `SigningKey` is resolved through the existing secret resolver;
if omitted, the existing `JWT_SECRET` is used with purpose-specific HMAC key
derivation. The resolved secret must be at least 32 UTF-8 bytes. All replicas
must use the same key. No replica-local keys or session storage are involved.
Environment variables use .NET's usual `FileUrls__SigningKey` and
`FileUrls__LifetimeSeconds` names. Rotating the signing key invalidates outstanding
links. Logout does not revoke an already issued link; its bounded expiry does.

## Endpoints

Both routes also support the `/swa` prefix.

- `POST /{service}/files/download-urls` requires the normal validated JWT with a
  tenant claim and a matching `service` claim. It accepts up to 100 `{bucketId, objectPath}` references in a
  `files` array and checks their existence in that tenant in one SQL query.
- The response contains a `files` array with `bucketId`, `objectPath`, `url` and
  `expiresAt`. Both missing and other-tenant files return null URL and expiry.
- `GET /{service}/files/content?token=…` validates a purpose-specific HMAC
  capability, including its service, tenant, bucket, path and expiry. It reads
  SQL with the signed tenant; unsigned query parameters cannot change access.
- The optional `filename` query parameter supplies a suggested save name and
  does not affect authorization. Raster images, PDFs and plain text can display
  inline; other types, including HTML and SVG, download as octet streams.
- Responses use `private, no-store`, `nosniff`, a sandbox CSP and `no-referrer`.
  Returned URLs are relative to the current root or `/swa` route, including PathBase.
- The generic legacy `GET objects` route returns 410 for file-enabled services,
  regardless of JWT or SQL deployment state. File issuance and retrieval never
  pass through the generic SQL response logger.

Capabilities are bearer secrets. Application hosting request-start/finish logging
is suppressed below Warning because those messages contain query strings.
Configure reverse proxies, ingress, APM and access logs to omit/redact the `token`
parameter and signing response bodies as well. Keep downloads on HTTPS.

## Deployment

Deploy UpTextAPI and the updated UpTextCRM together. Users with old JWTs lacking
a `service` claim must sign in again. Existing clients use
unsigned URLs and cannot download after this change. No data migration is needed.
Deploy the new `file_download_lookup` and `file_download_content` procedures first;
these are required by the API. Apply the tenant-scoped `crmapi.objects_get`
definition as defense in depth. The API's legacy-route guard still closes the
old route independently of that database deployment.

CRM records keep durable paths, not capabilities. Shared image/link components
resolve addresses at display time, renew mounted images before expiry/on focus,
and request fresh document URLs on click. Export and cropper reads also resolve
private references. Capabilities are held in memory, scoped to the authentication
session, and are not persisted in the query cache. Public login branding must use
bundled/public assets; tenant-private uploaded branding requires authentication.

The file access policy in this phase matches existing CRM tenant-wide access.
This is not note-level authorization. SQL file responses still buffer bytes as
before. Optional filesystem storage streams new file uploads and downloads;
see `filesystem-storage.md`. The signed URL contract does not depend on storage type.

## Verification

Run `dotnet test src/UpTextApi.Tests/UpTextApi.Tests.csproj` and the CRM tests for
`signedFileUrls`, `file-media`, `dataProvider`, notes and portable import. API tests
cover grant tampering/expiry, wrong service/key, tenant scoping, missing JWT,
batch limits, both URL prefixes, active content and the legacy-route guard.
Database access is isolated behind `ISqlFileStore` for those tests. The CRM's
`sqlwebapi/tests/file_download_execute_only.sql` checks the real database
permission boundary using an existing stored file: execute-only lookup/download
must succeed, direct table SELECT must remain unavailable, and other-tenant
lookup/download must return no rows. Run it as an administrator in a local/test
database with SQLCMD variable `ServiceUserName` set to the API database user.
