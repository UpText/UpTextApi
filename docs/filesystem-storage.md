# Optional filesystem storage

SQL Server remains the default. With no `Services:<service>:FileStorage:RootPath`
(or an empty/whitespace value), new uploads store their bytes in SQL as before.
Configure an existing absolute directory to store new file bytes on disk instead.
This feature belongs to the SQLWebAPI app path; Supabase and FakeRest are unchanged.

Example settings to merge into the existing service configuration:

```json
{
  "Services": {
    "crmapi": {
      "FileStorage": {
        "RootPath": "/data/attachments",
        "MaxUploadBytes": 104857600
      }
    }
  }
}
```

Environment equivalents are `Services__crmapi__FileStorage__RootPath` and
`Services__crmapi__FileStorage__MaxUploadBytes`. The default limit is 100 MiB.
Reverse proxies may impose a smaller independent request limit.

## Files and metadata

The API writes new filesystem uploads to a unique temporary file below the root,
computes SHA-256 and byte count while streaming, flushes it, then moves it to its
final name without overwriting an existing file. Only afterward does it publish
metadata with the internal `file_upload_create` SQL procedure. New physical keys use
`<service>/<tenant-name>/<bucket>/<generated-document-id>.<extension>`, for example
`crmapi/demo/attachments/0123456789abcdef0123456789abcdef.pdf`. The tenant name is
a durable identifier, read-only in the CRM and update procedure, and protected
against UPDATE by a database trigger; `display_name` remains editable.

Lowercase ASCII letters, digits, hyphens and underscores remain readable. Other
UTF-8 bytes are percent-encoded (including uppercase letters, dots, separators and
percent signs) to avoid traversal and collisions on case-insensitive filesystems.
Very long encoded components use a `~` plus SHA-256 fallback to fit filesystem
limits. Extensions come from a fixed MIME mapping; unknown types use `.bin`.
They do not validate the file's contents. Original filenames and client paths
cannot choose disk locations. Symbolic links in storage paths are
rejected. The root must be dedicated to the API and writable only by trusted users.

`crm.objects` keeps metadata for both modes: `storage_kind`, `storage_key`, type,
length and checksum. Filesystem rows have `data = NULL`; SQL rows keep their
binary data. SQL access continues through stored procedures with EXECUTE-only
permissions. No direct table SELECT grants are needed.

There is no transaction spanning disk and SQL. If SQL registration fails after
bytes have been finalized, the file is retained: the SQL transaction might have
committed before a connection failure. This can leave an unreferenced file and
must not be handled by blindly deleting the final bytes. Interrupted uploads
clean up their own temporary file when possible; a killed process can leave a
`.upload-*` file. No automatic orphan purge is included.

## Upload and signed download endpoints

`POST /{service}/files?bucket_id=attachments` receives the raw file bytes with the
file MIME type in `Content-Type`. It requires a valid bearer JWT with matching
`service` and `tenant`. It returns HTTP 201 with the durable `object_path`, bucket,
size, SHA-256 and `storage_kind`, never the physical storage key or root.
The `/swa/{service}/files` alias is supported. Oversized requests return 413;
missing/unwritable configured storage returns 503 without falling back to SQL.
The limit is enforced while reading, even without `Content-Length`.

The SQLWebAPI CRM uploader uses this endpoint for notes, company logos, contact
avatars, sales avatars, imports and configuration logos. Existing durable CRM
file references and the signed URL contract are unchanged. Signed downloads
choose the recorded storage kind, and support byte ranges for images/documents.
Filesystem responses stream from disk; SQL downloads retain their existing
binary buffering. SQL-mode binary uploads are bounded and buffered for SQL.

Legacy generic `POST objects` remains available in SQL-default mode. With a
filesystem root configured it returns 410 so older clients cannot silently write
new files into SQL instead. Upgrade the CRM with the API before enabling the root.
Legacy unsigned downloads remain disabled in both modes.

## Availability and existing files

The API never creates a missing configured root. The `file-storage` readiness
check verifies directory access and write/delete permissions. A missing mount,
invalid root or permission failure is an error, not a request to use SQL.

Existing hashed filesystem keys remain readable in place, with no migration or
renaming. Reads accept only the recorded key matching the authorized row's legacy
hashed layout or new readable layout. Signed tokens and logical IDs are unchanged.

Existing SQL files remain readable when filesystem uploads are enabled, including
if the configured directory is temporarily unavailable. Existing filesystem files
still require their original root after new uploads are switched back to SQL.
Removing the root setting changes new-write behavior; it does not migrate existing
files back into SQL. Keep the same root/mount contents while such files exist.
There is no automatic migration or deletion of existing files in this phase.

The directory must remain outside the web/static root. No HTTP server should
serve its contents directly. Back up this directory together with SQL metadata.
Deleting notes or tenants can leave physical files retained without references;
plan any physical cleanup against all live references and the backup policy.

## Single Ubuntu host / Docker Compose

Use the optional `compose.storage.yaml` in UpCrmCompose. Set
`SHARED_STORAGE_PATH=/srv/uptextcrm/attachments` in `.env`, create the directory
with ownership matching the image's non-root API user, and run:

```sh
docker compose -f compose.yaml -f compose.storage.yaml up --build -d
```

All API containers on this host can mount the same directory. No NFS or storage
service is required. Starting with the base Compose file alone keeps SQL as the
default for new uploads. The directory is ordinary host data, independent of the
container lifecycle; removing containers must not remove it.

## Deployment and verification

1. Deploy the updated CRM database project: nullable `data`, storage columns and
   constraint, `file_upload_create`, updated `file_download_content`, and the
   `tenants_name_readonly` trigger.
2. Deploy updated API/CRM builds with the root absent. Verify SQL uploads and
   existing signed downloads first.
3. Optionally mount and configure the filesystem root. No binary migration is
   necessary. All API instances serving those files need the same root contents
   and signing key. Older API versions cannot read filesystem rows.

UpCrmCompose includes the refreshed DACPAC. Its optional overlay requires updated
API and CRM images containing this feature; `up --build` does not rebuild the
app images in that repository, only the database initializer.

Tests include SQL-default and mixed reads, filesystem streaming across instances,
byte ranges, JWT/signature and tenant checks, missing directories, symbolic links,
upload limits, cancellation and interrupted SQL registration. Run the CRM SQL
scripts `file_storage_modes.sql` and `file_download_execute_only.sql` against a
local/test database with `ServiceUserName` set to the restricted API user.

## Upload body timeouts

Authenticated HTTP/1.x binary uploads have a 30-second startup grace period,
configurable with `Services__crmapi__FileStorage__UploadGracePeriodSeconds`
(2–300 seconds). The API preserves Kestrel's minimum bytes/second rate and any
longer server-wide grace; it does not disable slow-request protection. The
per-request override is not applied to HTTP/2+, which retains its server policy.
Unauthenticated requests do not receive the extended upload grace.

A request-body timeout returns HTTP 408 with a retry message, not a filesystem
503. Kestrel body-size rejections remain HTTP 413. Failed partial uploads are
cleaned up and never published in SQL metadata. A timeout means the server stopped
receiving the body quickly enough; it does not establish a disk permission error
or that the file exceeded the upload size limit.
