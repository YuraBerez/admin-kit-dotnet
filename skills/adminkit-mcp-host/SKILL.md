---
name: adminkit-mcp-host
description: Use when a developer wants to add the AdminKit MCP server (package AdminKit.Mcp) to an ASP.NET Core host, issue an agent token in the admin profile, connect Claude Code, Claude Desktop or another Streamable HTTP MCP client, or troubleshoot 401, 403, mfa_required and missing tools in tools/list.
---

# Wiring AdminKit.Mcp into a host

`AdminKit.Mcp` adds a stateless Streamable HTTP MCP endpoint to an AdminKit admin. Agents use personal
tokens of an admin and get that admin's permissions. Full reference: `docs/mcp.md` in the
admin-kit-dotnet repository. For the agent side, see the skill `adminkit-mcp`.

## 1. Install

```bash
dotnet add package AdminKit.Mcp
```

Use exactly the same version as `AdminKit` and the provider package (`AdminKit.Mcp` uses internal
types of the core). It needs `ModelContextProtocol.AspNetCore` `[2.4.1, 3.0.0)`, which comes with it.

## 2. Register and map

```csharp
builder.Services.AddAdminKit(o => o.UsePostgreSql(connectionString))
    .AddEntity<ShopDb, Product>("products", e => { /* columns, fields, operations */ })
    .AddMcp(mcp =>
    {
        // Every registered entity is readable by default. Writes are opt-in for each entity:
        mcp.Entity("products", e => e.AllowCreate().AllowUpdate().AllowActions("entities.products.delete"));
        mcp.Entity("customers", e => e.AllowUpdate().RevealSensitive());
        mcp.ExcludeEntity("payments");        // not readable over MCP
        mcp.FeatureFlags.AllowWrites = true;   // needs AddFeatureFlags; off by default
    });

app.MapAdminKit(); // also maps {prefix}/adminkit_mcp, e.g. /admin/adminkit_mcp
```

- `AddMcp` adds the module `adminkit_mcp` with the permissions `adminkit_mcp.use` and
  `adminkit_mcp.tokens.manage` (sensitive). **No built-in role has them.** Give `adminkit_mcp.use` to a
  role on the roles page, or nobody can issue or use a token.
- The endpoint is `POST {prefix}/adminkit_mcp` (default prefix `/admin`), inside the admin branch, so
  the host and IP allowlist and security headers of the admin apply.
- A host MCP server in the same process must be stateless (the SDK 2.x default). `MapAdminKit` throws
  for a stateful one.
- The start fails with one message per problem for a bad opt-in, for example `AllowUpdate()` on an
  entity without an EF concurrency token, a delete opt-in with a cascading dependent, or a write
  opt-in on an entity with a handler (needs `TrustHandler()`). See "Start errors" in `docs/mcp.md`.

### Options

| Option | Default | Range |
|---|---|---|
| `Entity(key, e => ...)` | every entity readable | `AllowCreate()`, `AllowUpdate()`, `AllowActions(ids)`, `RevealSensitive()`, `TrustHandler()` |
| `ExcludeEntity(key)` | none | entity is not reachable over MCP |
| `FeatureFlags.AllowWrites` | `false` | needs the feature flags module |
| `MaxTokenLifetime` | 30 days | 1 to 30 days |
| `TokenIdleTimeout` | 7 days | 1 to 7 days |
| `RowBudgetPerHour` | 1,000 | 50 to 10,000 |
| `RateLimits.CallsPerMinute` | 120 | above 0 |
| `RateLimits.WriteCallsPerMinute` | 20 | above 0, at most `CallsPerMinute` |
| `RateLimits.FailedAuthenticationsPerMinute` | 10 | above 0 |

A value out of range throws `ArgumentOutOfRangeException` from `AddMcp`. Limits are per process: N
instances allow N times the numbers.

Behind a proxy, call `UseForwardedHeaders` (with `KnownProxies` or `KnownNetworks`) before
`MapAdminKit`, or all clients share one failed-authentication limit.

## 3. Issue a token

An admin issues tokens in the browser, in the admin, not over MCP:

1. Sign in to the admin (an admin with `adminkit_mcp.use`, in an MFA session if the token must do
   sensitive things such as the audit log or flag writes).
2. Open the profile sessions page (`{prefix}/profile/sessions`). The section **MCP tokens** has
   **New token**.
3. Give a name (1 to 100 characters), a lifetime (1, 7 or 30 days, up to `MaxTokenLifetime`) and
   keep **Read only** on unless the agent must write (it is on by default).
4. Confirm that it is you: enter the current code of the authenticator app (or your password when you
   have no two-factor authentication). The code of the sign-in is already used: wait for the next
   one. Wrong codes count toward the sign-in lockout (5 tries, then 15 minutes). A read-write token
   needs an MFA session.
5. **Create token**. The token (`akmcp_...`, 49 characters) shows **once**, with a copy button.
   Store it in a secret store or an environment variable. It is never shown again, and it is not in
   logs or the audit log.

A token is MFA-grade only when it is issued in an MFA session, and only until that session ends (its
sign-in time plus the session absolute timeout, 8 hours by default), never after the token expires.
Issue it early in a fresh MFA sign-in for the longest window. Sensitive permissions (audit log, flag
writes) work only in that window; after it the calls return `mfa_required` and you issue a new token. An admin has at most 10 usable tokens.

A token stops when it expires, is revoked, is idle for `TokenIdleTimeout`, the admin is deactivated,
or the admin's token stamp changes (password change or reset, "sign out everywhere", role change,
deactivate and reactivate, 2FA reset or re-enrollment, new recovery codes). A normal sign-out does
not stop it.

## 4. Connect a client

The server URL is `https://<host>/admin/adminkit_mcp`. Authentication is only
`Authorization: Bearer <token>`. Use HTTPS outside local development.

### Claude Code

```bash
claude mcp add --transport http adminkit https://admin.example.com/admin/adminkit_mcp \
  --header "Authorization: Bearer $ADMINKIT_MCP_TOKEN"
```

Or a project `.mcp.json` (the variable is expanded from the environment, so no secret is committed):

```json
{
  "mcpServers": {
    "adminkit": {
      "type": "http",
      "url": "https://admin.example.com/admin/adminkit_mcp",
      "headers": { "Authorization": "Bearer ${ADMINKIT_MCP_TOKEN}" }
    }
  }
}
```

Check with `claude mcp list`, or `/mcp` inside Claude Code.

### Claude Desktop

`claude_desktop_config.json` starts local (stdio) servers. Bridge to the HTTP endpoint with
`mcp-remote`:

```json
{
  "mcpServers": {
    "adminkit": {
      "command": "npx",
      "args": [
        "mcp-remote",
        "https://admin.example.com/admin/adminkit_mcp",
        "--header",
        "Authorization:${ADMINKIT_AUTH}"
      ],
      "env": { "ADMINKIT_AUTH": "Bearer <paste the token here>" }
    }
  }
}
```

The config file holds the token in clear text: keep it private. Restart Claude Desktop after a
change. (A custom connector in the Claude Desktop UI expects OAuth, which this endpoint does not
offer.)

### Any Streamable HTTP client

`POST https://<host>/admin/adminkit_mcp` with the headers `Authorization: Bearer <token>`,
`Content-Type: application/json` and `Accept: application/json, text/event-stream`, and a JSON-RPC
body. The server is stateless: no `initialize` call is needed before `tools/list` or `tools/call`.

```bash
curl -s https://admin.example.com/admin/adminkit_mcp \
  -H "Authorization: Bearer $ADMINKIT_MCP_TOKEN" \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
```

The answer can be one SSE `data:` line with the JSON-RPC result. `GET` and `DELETE` are not
supported (`401` without a token).

## 5. Troubleshooting

### 401

`WWW-Authenticate: Bearer`. The token was not accepted:

- no `Authorization: Bearer ...` header, a typo, or a client that dropped the header on redirect (use
  the final HTTPS URL);
- the token expired (lifetime), was revoked, or was idle for `TokenIdleTimeout`;
- the admin's token stamp changed (password, role, 2FA, "sign out everywhere"), or the admin is
  deactivated: issue a new token;
- the request carried the admin **cookie** (`WWW-Authenticate: Bearer error="invalid_request"`):
  the endpoint never accepts cookies, so do not send a browser session to it;
- too many failures from the client address (`429` with `Retry-After`; 10 a minute by default).

A found token is cached for up to 10 seconds, so a revoke can take that long on another instance.

### 403

- An `Origin` header on the request: MCP clients are not browsers. Do not call the endpoint from a
  web page, and make sure a proxy or a tool does not add `Origin`.
- The admin has no `adminkit_mcp.use` permission (grant it to a role).

### Tool errors

- `mfa_required`: the call needs a sensitive permission and the token is outside its MFA window.
  Issue a new token from a session that did the 2FA step.
- `missing_permission`: the admin has no permission for that call (for example `entities.<key>.read`,
  `audit.read`, `flags.view`). Fix the role, not the agent.
- `token_not_valid`: a write or reveal re-checked the token in the database and refused it.
- `rate_limited` and HTTP `429`: the write limit and the call limit.

### Tools missing from `tools/list`

- Only read tools show: the token is **read only** (the default). Issue a token without it.
- No `create_row` / `update_row` / `run_row_action`: no entity has `AllowCreate()`, `AllowUpdate()` or
  `AllowActions(...)`, or the admin lacks the permission (`entities.<key>.create`, `.update` or the
  action's permission) on every opted-in entity.
- No flag tools: the host has no `AddFeatureFlags`. Only `list_feature_flags`: `FeatureFlags.AllowWrites`
  is `false`, or the admin has no `flags.manage`.
- An entity is not listed: it is excluded, not registered, or the admin lacks `entities.<key>.read`.
- A hidden tool called by name gets `tool_unavailable` (or `read_only_token` for a read-only token).
