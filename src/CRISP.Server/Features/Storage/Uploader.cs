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
    ICurrentUser currentUser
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
    private async ValueTask<(Guid Id, string Name)> FindAsync(CancellationToken cancellationToken) =>
        await currentUser.GetCaller(cancellationToken)
            ?? throw RejectedException.Forbidden("No application account exists for this identity.");
//#endif
}
