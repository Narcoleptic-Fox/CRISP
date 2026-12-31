//#if (IncludeAuth)
using CRISP.Server.Common;
//#endif

namespace CRISP.Server.Features.Storage;

/// <summary>
/// Who is uploading: the id their scratch keys are issued under, and the name recorded on the file.
/// </summary>
/// <remarks>
/// Without authentication everyone is the same uploader, under the "System" name the audit
/// interceptor writes.
/// </remarks>
internal sealed class Uploader(
//#if (IncludeAuth)
    ICurrentUser currentUser,
    IHttpContextAccessor httpContextAccessor
//#endif
)
{
    public ValueTask<(Guid Id, string Name)> GetAsync(CancellationToken cancellationToken)
    {
        var uploader = ValueTask.FromResult((Guid.Empty, "System"));
//#if (IncludeAuth)
        uploader = FindAsync(cancellationToken);
//#endif
        return uploader;
    }

//#if (IncludeAuth)
    private async ValueTask<(Guid Id, string Name)> FindAsync(CancellationToken cancellationToken)
    {
        // An API key has no user account. Its own id keeps its uploads apart from everyone else's.
        if (Guid.TryParse(httpContextAccessor.HttpContext?.User.FindFirst("api_key_id")?.Value, out var apiKeyId))
            return (apiKeyId, currentUser.Username);

        var user = await currentUser.Get(cancellationToken)
            ?? throw RejectedException.Forbidden("No application account exists for this identity.");

        return (user.Id, user.Username);
    }
//#endif
}
