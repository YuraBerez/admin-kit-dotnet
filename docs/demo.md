# Demo host

The demo host is the sample host in [`samples/AdminKit.Sample`](../samples/AdminKit.Sample). It
shows a filled admin with one command. All data is made up (`example.com` addresses, neutral
names). Use it to look at AdminKit, or to read how a host uses each feature.

## Run it

You need .NET 10 and Docker.

```bash
docker compose up -d                       # PostgreSQL on 127.0.0.1:5432
dotnet run --project samples/AdminKit.Sample
```

Open `http://localhost:5080/admin` and sign in:

| Field | Value |
|---|---|
| Email | `demo@example.com` |
| Password | `Demo-only-passphrase-2026` |

The first sign-in enrolls the authenticator app (TOTP) and shows the recovery codes. This is the
real sign-in flow. Scan the code with any authenticator app.

Sign in right after the first start. Whoever signs in first enrolls the authenticator app.

> **Warning: never expose the demo host.** The demo password is public. The first sign-in enrolls
> the TOTP factor. On a host that a stranger can reach, that stranger can sign in first, enroll
> their own authenticator and become a SuperAdmin. Run the demo on `localhost` only: do not pass
> `--urls` with a public address, do not publish the container or port, and do not deploy it with
> `ASPNETCORE_ENVIRONMENT=Development`.

If port 5432 is in use, set `ADMINKIT_PG_PORT` for `docker compose`. Set the same port in
`ConnectionStrings__AdminKit`.

To start again with new data, remove the database and run the commands again:

```bash
docker compose down -v
```

## What the demo has

On the first start in Development, the host migrates the admin database, makes the demo SuperAdmin
and seeds the data. Later starts change nothing.

| Where | Data |
|---|---|
| Users, "Customers" | 12 customers in an EF Core table (plans free and pro, two blocked) |
| Users, "Members" | 8 members in ASP.NET Core Identity (two countries, some emails not confirmed) |
| Users, "Partners" | 5 partners in memory (one blocked) |
| Entities, "Products" | 8 products with variants, a sensitive purchase price and JSON attributes |
| Sample module | menu group "Sample", page "Orders" (16 orders), tab "Orders" on a customer, widget "Open orders", action "Flag customer" |
| Subscriptions | the catalog and the dead-letter page (StoreBilling with an in-memory store) |
| Feature flags | keys of four types in the group "Checkout" and "Content", and the endpoint `/remote-config` |
| Files | the local store, served at `/uploads` |
| MCP server | the endpoint `/admin/adminkit_mcp` for AI agents: the read tools for every entity and `update_row` for "Products" (the version is PostgreSQL `xmin`, so a stale version is a conflict). Create a token on `/admin/profile/sessions`. Guide: [mcp.md](mcp.md) |
| Dashboard | the user widgets, the health widget and the sample widget |
| Audit log | the demo admin entry and every change that you make |

## Safety

The demo password is public, and the demo host is for local Development use only. It is never for a
host that other people can reach. The host makes the demo SuperAdmin only when all of these are true:

- the environment is Development,
- the setting `Demo:CreateAdmin` is `true` (it is, in `appsettings.Development.json`),
- the database is new (the sample tables had no customers).

If creating the SuperAdmin fails, the host does not start and prints the reason. The customers are
already saved, so a start after that does not retry. To retry, remove the demo database with
`docker compose down -v` and start the host again.

Never copy these settings into a real host. A real host creates its first SuperAdmin with the
setup token. See [getting-started.md](getting-started.md#4-create-the-first-superadmin).

## Build your own host

[getting-started.md](getting-started.md) builds a small host from nothing. Then read the
`Program.cs` of the demo host for the optional parts: user stores, Identity users, entities,
StoreBilling, feature flags, files and the MCP server.

The demo host does not use `AdminKit.Quiz`. Its guide is [quiz.md](quiz.md).
