namespace CRISP.Core.Storage;

/// <summary>
/// Where to send a file's bytes, and the key to attach it with once they have arrived.
/// </summary>
/// <param name="ScratchKey">The key to repeat in <see cref="AttachFile"/>. Only the caller it was issued to can use it.</param>
/// <param name="Upload">The temporary URL to send the bytes to.</param>
[ExportTsInterface]
public sealed record PendingUpload(string ScratchKey, PresignedUrl Upload);
