namespace CRISP.Server.Common;

/// <summary>
/// Why a request was refused, in terms that hold for any caller. Each transport maps a reason to
/// its own code at its edge; for REST that is the <c>GlobalExceptionHandler</c>.
/// </summary>
public enum RejectionReason
{
    /// <summary>The request itself is wrong: a value is missing, malformed or out of range.</summary>
    Invalid,

    /// <summary>The caller is known but may not do this.</summary>
    Forbidden,

    /// <summary>The record the request named does not exist, or is not visible to the caller.</summary>
    NotFound,

    /// <summary>The request conflicts with current state: a duplicate, a stale version, an invalid transition.</summary>
    Conflict,
}

/// <summary>
/// A request the application understood and refused, carrying a message written for the caller.
/// </summary>
/// <remarks>
/// <para>
/// This is the one exception type handlers throw on purpose, and the only one whose
/// <see cref="Exception.Message"/> the <c>GlobalExceptionHandler</c> returns to the client outside
/// development. Framework exceptions (<see cref="InvalidOperationException"/>,
/// <see cref="KeyNotFoundException"/> and friends) still map to a status code, but their messages
/// are withheld in deployed environments: EF Core and LINQ throw the same types with text that
/// names entities, keys and internals, and an exception type cannot tell the two apart.
/// </para>
/// <para>
/// There is deliberately no hierarchy and no HTTP status. Use the factories, which cover the four
/// <see cref="RejectionReason"/> values. Do not subclass it per feature.
/// </para>
/// </remarks>
public sealed class RejectedException : Exception
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    private RejectedException(
        RejectionReason reason,
        string message,
        IReadOnlyDictionary<string, string[]>? errors = null)
        : base(message)
    {
        Reason = reason;
        Errors = errors ?? NoErrors;
    }

    /// <summary>Why the request was refused.</summary>
    public RejectionReason Reason { get; }

    /// <summary>
    /// The messages for each property that failed validation. Empty unless a validator refused the
    /// request.
    /// </summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    /// <summary>The request was malformed in a way validation did not catch.</summary>
    /// <param name="message">What was wrong, written for the caller.</param>
    public static RejectedException Invalid(string message) =>
        new(RejectionReason.Invalid, message);

    /// <summary>A validator refused the request.</summary>
    /// <param name="errors">The messages for each property that failed.</param>
    public static RejectedException Invalid(IReadOnlyDictionary<string, string[]> errors) =>
        new(RejectionReason.Invalid, string.Join(" ", errors.Values.SelectMany(messages => messages)), errors);

    /// <summary>The caller is authenticated but may not do this.</summary>
    /// <param name="message">What they may not do, written for the caller.</param>
    public static RejectedException Forbidden(string message) =>
        new(RejectionReason.Forbidden, message);

    /// <summary>The record the request named does not exist (or is not visible to the caller).</summary>
    /// <param name="message">Which record, written for the caller.</param>
    public static RejectedException NotFound(string message) =>
        new(RejectionReason.NotFound, message);

    /// <summary>The request conflicts with current state: a duplicate, a stale version, an invalid transition.</summary>
    /// <param name="message">What it conflicts with, written for the caller.</param>
    public static RejectedException Conflict(string message) =>
        new(RejectionReason.Conflict, message);
}
