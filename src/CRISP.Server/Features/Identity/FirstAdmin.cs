using CRISP.Core.Identity;
using CRISP.Server.Data;
using CRISP.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace CRISP.Server.Features.Identity;

/// <summary>
/// Gives a deployment its first admin. Only an admin can add users, so an empty database would
/// otherwise let nobody in.
/// </summary>
/// <remarks>
/// The Migrator calls this, never the server: whoever can run it already has full access to the
/// database, so it grants nothing new, and the running application gets no way to hand out the role.
/// </remarks>
public static class FirstAdmin
{
    /// <summary>What <see cref="EnsureAsync"/> did.</summary>
    public enum Outcome
    {
        /// <summary>There is an active admin already, so nothing changed.</summary>
        AlreadyPresent,

        /// <summary>A new account was created.</summary>
        Created,

        /// <summary>The account with this email existed and was made an active admin.</summary>
        Promoted,
    }

    /// <summary>Whether anyone can manage users. A deactivated admin cannot.</summary>
    public static Task<bool> ExistsAsync(ApplicationDbContext db, CancellationToken cancellationToken = default) =>
        db.Set<UserEntity>().AnyAsync(u => u.IsActive && u.Role == Roles.Admin, cancellationToken);

    /// <summary>
    /// Makes this account the admin, unless there is an active one. Safe to run on every deployment.
    /// </summary>
    /// <param name="db">The database to add the account to.</param>
    /// <param name="email">The address the identity provider puts in the person's token.</param>
    /// <param name="cancellationToken">A token that cancels the operation.</param>
    public static async Task<Outcome> EnsureAsync(
        ApplicationDbContext db, string email, CancellationToken cancellationToken = default)
    {
        if (await ExistsAsync(db, cancellationToken))
            return Outcome.AlreadyPresent;

        var user = await db.Set<UserEntity>().FirstOrDefaultAsync(u => u.Email == email, cancellationToken);
        var outcome = user is null ? Outcome.Created : Outcome.Promoted;
        if (user is null)
        {
            // The email doubles as the username until the person is renamed on the users page.
            user = new UserEntity { Username = email, Email = email };
            db.Add(user);
        }

        user.Role = Roles.Admin;
        user.IsActive = true;
        await db.SaveChangesAsync(cancellationToken);

        return outcome;
    }

    /// <summary>What is wrong with an email the first admin is to have, or <c>null</c>.</summary>
    public static string? FindProblem(string email)
    {
        var result = new CreateUserValidator().Validate(
            new CreateUser { Username = email, Email = email, Role = Roles.Admin, IsActive = true });
        return result.IsValid ? null : string.Join(" ", result.Errors.Select(error => error.ErrorMessage));
    }
}
