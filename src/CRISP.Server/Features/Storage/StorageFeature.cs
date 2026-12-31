using Asp.Versioning;
using CRISP.Core.Common;
using CRISP.Core.Storage;

namespace CRISP.Server.Features.Storage;

public class StorageFeature : IFeature
{
    public IServiceCollection AddFeature(IServiceCollection services)
    {
        services.AddScoped<Uploader>();
        services.AddScoped<ICommandService<CreatePresignedUploadUrl, PendingUpload>, CreateUploadService>();
        services.AddScoped<ICommandService<AttachFile, StoredFile>, AttachFileService>();

        return services;
    }

    public IEndpointRouteBuilder MapFeature(IEndpointRouteBuilder app)
    {
        // Users
        var group = app.MapGroup(nameof(Storage))
            .WithTags(nameof(Storage));
        // v1 
        var v1 = group.HasApiVersion(new ApiVersion(1, 0));
        // Authorized Endpoints
        var v1Authorized = v1;
        DownloadEndpoint.Map(v1Authorized);
        UploadEndpoint.Map(v1Authorized);
        AttachEndpoint.Map(v1Authorized);
        DeleteEndpoint.Map(v1Authorized);

        return app;
    }
}
