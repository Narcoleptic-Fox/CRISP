---
title: File storage
description: Presigned-URL upload and download against S3-compatible storage, the IHasStoredFiles marker, server-side copy, and user-scoped scratch keys.
nav_order: 7
---

# File storage

Files are uploaded/downloaded **directly to object storage via presigned URLs**; the server
never proxies bytes. Core exposes provider-agnostic contracts (`StoredFile`,
`CreatePresignedUploadUrl`, `CreatePresignedDownloadUrl`, `PresignedUrl`); the Server hides
S3/MinIO keys behind `IObjectStorage` (`S3ObjectStorage`, with `NullObjectStorage` for local).

```csharp
public interface IObjectStorage
{
    Task<PresignedUrl> CreateUploadUrlAsync(ObjectUploadUrlRequest request, CancellationToken ct = default);
    Task<PresignedUrl> CreateDownloadUrlAsync(ObjectDownloadUrlRequest request, CancellationToken ct = default);
    Task DeleteAsync(string objectKey, CancellationToken ct = default);
    Task CopyAsync(string sourceKey, string destinationKey, CancellationToken ct = default);
    Task<StoredObject?> GetObjectMetadataAsync(string objectKey, CancellationToken ct = default);
    Task<string> UploadAsync(string objectKey, Stream content, string contentType, CancellationToken ct = default);
}
```

Any entity that owns files implements the `IHasStoredFiles` marker
(`List<StoredFileObject> Files`); the storage feature uses it to associate uploads with the
owning record. Object keys, buckets, and paths stay server-side — clients only ever see
`StoredFile.Id` and presigned URLs. Wire with `AddObjectStorageInfrastructure(...)`.

## Scratch keys and the attach step

The server never sees the bytes, so it cannot assume they arrived. A file is recorded only by the
last of three steps:

```mermaid
sequenceDiagram
    participant C as Client
    participant S as Server
    participant O as Object storage
    C->>S: POST /Storage/upload
    S-->>C: scratch key and presigned URL
    C->>O: PUT the bytes
    C->>S: POST /Storage/attach with the scratch key
    S->>O: read size and type, copy to the final key
    S->>S: record the file on its owner
    S->>O: delete the scratch copy
    S-->>C: the stored file
```

`ScratchKeys.For(uploaderId, extension)` issues `scratch/{uploaderId}/{guid}{ext}`. On attach,
`ScratchKeys.BelongTo` re-derives the expected prefix from the caller and compares it against the
**normalised** key. No amount of `..` or doubled separators can make one uploader's prefix look like
another's, and a key this server never issued is simply not theirs. An API key uploads under its own
id; without authentication everyone shares one.

The size and content type on the record are the ones storage reports, not what the client claimed.
The copy fails when the source is absent, and the database is written only after it returns, so a
record can never describe bytes that do not exist. An upload that never finished is a `409`.

**Give the bucket a lifecycle rule that expires `scratch/` after a day.** Uploads that are never
attached stay there, and nothing else removes them.

`NullObjectStorage`, the provider for local work, remembers which keys it has presigned so the same
attach flow works with storage disabled, and refuses to copy a key it never issued. It stores no bytes,
so files attached this way have a size of 0.

## Configuration

| Key | Meaning |
| --- | --- |
| `ObjectStorage:Provider` | `None` (default) or `S3` |
| `ObjectStorage:BucketName` | The bucket |
| `ObjectStorage:Region` | AWS region, default `us-east-1` |
| `ObjectStorage:ServiceUrl` | An S3-compatible endpoint such as MinIO; when set, addressing uses it |
| `ObjectStorage:ForcePathStyle` | Path-style addressing (`https://s3.{region}.amazonaws.com/{bucket}/...`) |
| `ObjectStorage:AccessKey`, `SecretKey` | Static credentials; omit to use the AWS SDK's credential chain |
| `ObjectStorage:DefaultPresignedUrlExpirationMinutes` | Default 15 |

The configured bucket origin also feeds the client's Content-Security-Policy; see
[Security headers](/architecture/security-headers/).
