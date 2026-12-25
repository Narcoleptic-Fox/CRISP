---
title: Validation and errors
description: FluentValidation around every service and at the REST edge, RouteIdBinder, RejectedException and the GlobalExceptionHandler status map.
nav_order: 4
---

# Validation and errors

## Validation — FluentValidation only

- Validators are **FluentValidation** `AbstractValidator<T>`, defined in Core beside the
  command. There is **no** parallel domain `Validate() → ValidationResult` method.
- Use `BaseValidator<T>` (extends `AbstractValidator<T>`) only when a caller needs
  **property-level** validation via its `ValidateValue` helper (e.g. live form fields).
- Register from both assemblies at startup:

```csharp
builder.Services.AddValidatorsFromAssemblies([typeof(CreateCommand).Assembly, typeof(Program).Assembly]);
```

- **Validation belongs to the service.** `FeatureExtensions.AddFeatures` calls
  `AddServiceValidation`, which wraps every registered `ICreateService`, `IModifyService`,
  `ICommandService` and `IQueryService`. The wrapper runs the request's validators before `Send`
  and throws `RejectedException.Invalid(errors)` on failure, so the rules hold for whoever calls:
  an endpoint, a background worker, an event handler or another service.
- **REST also checks at the edge.** `MapFeatures` puts `.WithValidation()` on the route group. The
  filter validates each endpoint argument and returns `Results.ValidationProblem(errors)` before
  the handler runs. It is the only check for an endpoint that takes a validated request but calls
  no command service, such as `UploadEndpoint`.
- An ordinary REST call is therefore validated twice. That is intended: validators hold only shape
  and length rules, so keep them free of I/O.
- **Services do not call validators.** By the time `Send` runs, shape and length rules have passed;
  the service enforces only business rules that need the database (uniqueness, existence).
- **Register services as the Core contract** (`ICreateService<CreateItem>`), not as the class or an
  interface of their own. The wrapper could not cover those, so startup fails and names the type.
- Code that writes entities directly through the `DbContext`, such as a bulk import, goes around
  both checks. Run the matching validator on each row.

```csharp
public sealed class CreateItemValidator : AbstractValidator<CreateItem>
{
    public CreateItemValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Item name is required.")
                            .MaximumLength(100).WithMessage("Item name must not exceed 100 characters.");
        RuleFor(x => x.Description).MaximumLength(1000).WithMessage("Description must not exceed 1000 characters.");
        RuleFor(x => x.Owner).MaximumLength(100).WithMessage("Owner must not exceed 100 characters.");
    }
}
```

## Error handling — throw, don't build responses

Handlers **throw**; a single `GlobalExceptionHandler` (`IExceptionHandler`) maps exceptions to
RFC 7807 `ProblemDetails`. Stack traces are exposed only in Development.

| Throw this | Becomes | `detail` returned outside Development? |
| --- | --- | --- |
| `RejectedException.Invalid(msg)` | 400 Bad Request | **yes** — the message is written for the caller. Thrown by validation, the response also has `errors` per property |
| `RejectedException.Forbidden(msg)` | 403 Forbidden | **yes** |
| `RejectedException.NotFound(msg)` | 404 Not Found | **yes** |
| `RejectedException.Conflict(msg)` | 409 Conflict | **yes** |
| `BadHttpRequestException` (ASP.NET Core could not read the request) | its own status | no |
| `OperationCanceledException` after the caller has gone | 499 Client Closed Request | no |
| anything else, `KeyNotFoundException` and `InvalidOperationException` included | 500 Internal Server Error | no |

`RejectedException` (`CRISP.Server.Common`) is the **one** exception type a handler throws on
purpose, and the only one whose message reaches the client in deployed environments. It is sealed,
has the four factories above, one for each `RejectionReason`, and has no hierarchy — do not subclass it per feature and do not
introduce `NotFoundException` / `ConflictException` types.

Why not just throw `KeyNotFoundException`? EF Core and LINQ throw `InvalidOperationException` and
friends for faults in the server's own code, with text that names entity types, key values and
internals. The handler cannot tell a service's rejection from one of those by type, so it treats
them all as faults: `500`, logged as an error, message withheld outside Development. A rejection
the user should read has to say so by being a `RejectedException`.

```csharp
var entity = await _items.FirstOrDefaultAsync(i => i.Id == command.Id, ct);
if (entity is null)
    throw RejectedException.NotFound($"Item with ID '{command.Id}' not found.");          // → 404

if (await _items.AnyAsync(i => i.Id != command.Id && i.Name == command.Name, ct))
    throw RejectedException.Conflict($"Item with name '{command.Name}' already exists."); // → 409
```

The exception carries a `RejectionReason`, not an HTTP status. `GlobalExceptionHandler` is where REST
turns the reason into a status code, so another transport can map the same reason to its own code.
Declare every rejection an endpoint can return, including `409`, with `.ProducesProblem(...)`.

Rejections are logged at Information. Only faults are logged as errors.

## Route ids are bound before validation

Minimal APIs bind the body and the route separately, so a command sent to `PUT /Items/{id}`
would arrive with `Id` empty and fail validation unless the caller repeated the id in the body.
`RouteIdBinder` (called by both `ValidationEndpointFilter` overloads) copies any `Guid` property
whose name matches a route value onto the bound argument **before** validation runs, and the route
wins over a disagreeing body value. Handlers still write `command with { Id = id }` so the
authority is visible at the call site.
