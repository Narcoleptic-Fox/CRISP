namespace CRISP.Core.Storage;

/// <summary>
/// Records an uploaded file on the entity that owns it. Send it after the upload has finished.
/// </summary>
[ExportTsInterface]
public sealed record AttachFile : ICommand<StoredFile>
{
    /// <summary>
    /// Gets the entity type that will own the file.
    /// </summary>
    public string EntityType { get; init; } = string.Empty;

    /// <summary>
    /// Gets the unique identifier of the entity that will own the file.
    /// </summary>
    public Guid EntityId { get; init; }

    /// <summary>
    /// Gets the scratch key returned with the upload URL.
    /// </summary>
    public string ScratchKey { get; init; } = string.Empty;

    /// <summary>
    /// Gets the original file name supplied by the client.
    /// </summary>
    public string OriginalFileName { get; init; } = string.Empty;
}

/// <summary>
/// Validates requests to attach an uploaded file.
/// </summary>
public sealed class AttachFileValidator : AbstractValidator<AttachFile>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AttachFileValidator"/> class.
    /// </summary>
    public AttachFileValidator()
    {
        RuleFor(x => x.EntityType)
            .NotEmpty().WithMessage("Entity type is required.")
            .MaximumLength(100).WithMessage("Entity type must not exceed 100 characters.");

        RuleFor(x => x.EntityId)
            .NotEmpty().WithMessage("Entity ID is required.");

        RuleFor(x => x.ScratchKey)
            .NotEmpty().WithMessage("Scratch key is required.")
            .MaximumLength(1024).WithMessage("Scratch key must not exceed 1024 characters.");

        RuleFor(x => x.OriginalFileName)
            .NotEmpty().WithMessage("Original file name is required.")
            .MaximumLength(255).WithMessage("Original file name must not exceed 255 characters.");
    }
}
