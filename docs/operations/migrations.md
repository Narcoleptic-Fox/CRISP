---
title: Migrations
description: Adding a migration, applying it with the Migrator directly or through a bastion, and reading its exit codes.
nav_order: 3
---

# Migrations

Schema changes are EF Core migrations, applied by `CRISP.Migrator` as a deliberate step. The server
never calls `Migrate()`; a deploy that forgets this step fails loudly on the first query rather
than quietly altering a production schema on boot.

## Prerequisites

- `dotnet tool restore` once per clone (`dotnet-ef` is pinned in `.config/dotnet-tools.json`)
- No database is needed to add a migration: the design-time factory uses a fixed provider
  configuration

## Add a migration

```bash
dotnet ef migrations add <Name> --project src/CRISP.Server --startup-project src/CRISP.Server --output-dir Data/Migrations
```

Review the generated `Up()` before committing. Things to look for:

- A column rename generated as drop-and-add (data loss). Replace with `RenameColumn`.
- A new non-nullable column with no default on a table that has rows.
- Provider-specific types you did not intend (`ObjectKeyColumn` exists precisely so the stored-file
  key column is right on every provider).

A solution generated with a non-default provider, without the sample, or without authentication
ships **no** migration; the first one is `InitialCreate` and the integration fixture refuses to run
until it exists.

## Apply it

::: tabs

== tab "Direct"
```bash
DATABASE_HOST=db.internal DATABASE_PORT=5432 DATABASE_NAME=app DATABASE_USER=app DATABASE_PASSWORD=$DBPASS \
  dotnet run --project src/CRISP.Migrator
```

== tab "Connection string"
```bash
ConnectionStrings__default="Host=db.internal;Database=app;Username=app;Password=${DBPASS};" \
  dotnet run --project src/CRISP.Migrator
```

== tab "Through a bastion"
```bash
BASTION_HOST=bastion.example.com BASTION_USERNAME=ec2-user BASTION_KEY_PATH=~/.ssh/bastion.pem \
DATABASE_HOST=app-db.cluster.rds.amazonaws.com DATABASE_PORT=5432 DATABASE_NAME=app DATABASE_USER=app DATABASE_PASSWORD=$DBPASS \
  dotnet run --project src/CRISP.Migrator
```
The tunnel is opened before EF touches the server and closed on exit. The parts form is required
here so the Migrator knows which host and port to forward.
:::

## Create the first admin

With `--auth entra`, only an admin can add users, so a new database lets nobody in. Set
`FIRST_ADMIN_EMAIL` on the first run, to the address that person's token carries (usually the one they
sign in with):

```bash
FIRST_ADMIN_EMAIL=ann@example.com ConnectionStrings__default="..." dotnet run --project src/CRISP.Migrator
```

| The database has | What happens |
| --- | --- |
| an active admin | Nothing. The setting can stay in the release job |
| no active admin, and no account with this email | The account is created as an admin |
| no active admin, but an account with this email | That account is activated and made an admin |

The last row is also the way back in when the only admin has been deactivated. Without the setting, the
Migrator warns when there is no active admin. Everyone else is added on the users page.

This is part of the Migrator and not of the server on purpose. Whoever runs the Migrator can already
change every row, so it gives them nothing new, and the running application has no way to hand out the
role.

## Read the result

```mermaid
flowchart TD
    A[Start] --> B{Settings usable?}
    B -->|no| X2[exit 2<br/>nothing touched]
    B -->|yes| C[Log N pending and their names]
    C --> D[MigrateAsync]
    D --> E{Still pending?}
    E -->|yes| X1[exit 1<br/>log which]
    E -->|no| X0[exit 0<br/>log total applied and latest]
    style X2 fill:#7a4a00,color:#fff
    style X1 fill:#7a1f1f,color:#fff
    style X0 fill:#1f6f3f,color:#fff
```

| Exit | Meaning | Do |
| --- | --- | --- |
| 0 | Applied and re-checked: nothing pending | Proceed with the deploy |
| 1 | `MigrateAsync` returned but the database still reports pending migrations | Stop the deploy; inspect the database's `__EFMigrationsHistory` against the assembly |
| 2 | No target: neither `ConnectionStrings__default` nor the `DATABASE_*` parts were set. Or `FIRST_ADMIN_EMAIL` is not an email address | Fix the environment; nothing was touched |
| other | Exception: wrong password, host unreachable, SQL error inside a migration | The log names it. A failed migration is rolled back per statement batch by the provider's transaction rules, which differ; check before re-running |

The Migrator does not print the SQL it runs (`Database.Command` is filtered to Warning) so the
summary lines are readable. Run with `Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=Information`
to see them.

## Rolling back

```bash
dotnet ef database update <PreviousMigration> --project src/CRISP.Server --startup-project src/CRISP.Server
```

This runs `Down()` and needs a live connection (`ConnectionStrings__default`). The Migrator has no
rollback mode on purpose: a downgrade in production is a decision, not a deploy step.

## Next steps

- [Deployment](/operations/deployment/) runs the Migrator as a job before the new image starts.
- [Database providers](/architecture/database-providers/) explains what differs per provider.
