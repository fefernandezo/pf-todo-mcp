# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Self-hosted MCP server (ASP.NET Core, **.NET 11**) that lets Claude read and manage Microsoft To Do tasks
through Microsoft Graph. Deployed by the owner to Azure (App Service or Container Apps); see README.md.

Talk to the user in **Spanish**. Everything in the repo (code, comments, log and error messages, tool
descriptions, test names, README, commit messages) is in **English**.

## Hard rules

- `dotnet test` must be green before every commit or push (the pre-commit hook enforces it). Never skip,
  disable or weaken a test to get green.
- Do not deploy to Azure or change the Entra app registration: those steps are the owner's.
- Never commit secrets: Entra client secret, `.keys/` (Data Protection keys), `appsettings.Local.json`,
  publish profiles. Local secrets go in `dotnet user-secrets` (UserSecretsId `pf-todo-mcp`).

## Commands (repo root)

```bash
dotnet build                                      # TreatWarningsAsErrors is on
dotnet test                                       # all tests (Microsoft Testing Platform, xunit.v3)
dotnet test --project tests/PfTodoMcp.Tests --filter-method "*Refresh_rotates*"   # one test
dotnet test --project tests/PfTodoMcp.Tests --filter-class "PfTodoMcp.Tests.UnitTests"
dotnet run --project src/PfTodoMcp --launch-profile http   # http://localhost:5106, MCP at /mcp
docker build -t pf-todo-mcp .                     # image listens on 8080
```

Tests run on Microsoft Testing Platform (`global.json` sets `"test": {"runner": "Microsoft.Testing.Platform"}`),
so VSTest options like `--filter "FullyQualifiedName~X"` do not apply; use `--filter-method` / `--filter-class`.
Do not add `Microsoft.NET.Test.Sdk` or `xunit.runner.visualstudio` back. In cloud sessions the .NET 11 SDK is
provisioned by `.claude/hooks/session-start.sh`; set `DOTNET_CLI_TELEMETRY_OPTOUT=1`.

## Architecture

The server is its **own OAuth 2.1 authorization server in front of Microsoft Entra ID**. Claude requires
Dynamic Client Registration and PKCE; Entra offers no DCR and, used directly, needs a verified-domain
Application ID URI. So:

1. `/mcp` without a token returns 401 with `resource_metadata` (RFC 9728). `Program.cs` pins
   `ResourceMetadataUri` to `PublicBaseUrl`, and `OAuthEndpoints` also serves the protected resource metadata
   at both `/.well-known/oauth-protected-resource/mcp` and the root, independent of the request Host.
2. Claude reads `/.well-known/oauth-authorization-server` (RFC 8414), registers at `/register` (RFC 7591),
   and opens `/authorize`, which redirects to Entra (confidential web client, delegated `Tasks.ReadWrite`).
3. Entra returns to `/oauth/callback`; the server redeems the Entra code, checks `AllowedUsers`, and redirects
   back to Claude with its own code. `/token` handles `authorization_code` and `refresh_token`.

**Stateless by design, no database.** Everything the server issues (client_id, state, code, access and refresh
tokens) is a record from `Auth/Payloads.cs`, serialized and encrypted with ASP.NET Data Protection via
`TokenProtector`, each with its own purpose string so one kind can never be used as another. The access token
carries the user's Graph access token; the refresh token carries the Entra refresh token. Consequences:

- Data Protection keys must persist (`DataProtection:KeysPath` or `DataProtection:BlobUri`); losing them
  invalidates every token. Changing the payload records or purpose strings logs everyone out.
- Single-use enforcement for codes and refresh tokens lives in `OneTimeUseCache` (in memory), so the server
  is designed for **one instance**.
- `TodoBearerHandler` (scheme `PfTodoBearer`) validates the server's access tokens and exposes the Graph token
  as a claim; `HttpContextGraphTokenSource` reads it for `GraphTodoClient`. The MCP transport is stateless HTTP.

**Graph and tools.** `GraphTodoClient` is a typed `HttpClient` over Graph v1.0 `/me/todo` (no Graph SDK);
paging only follows `nextLink`s that point to Graph. `Tools/TodoTools.cs` defines the MCP tools
(`list_task_lists`, `list_tasks`, `create_task`, `update_task`, `complete_task`; no delete on purpose).
Lists resolve by id, then case-insensitive name, and null means the default list. Graph failures become
`McpException` messages in `TodoTools.Run`. `TodoDates` converts between local time (`TodoMcp:TimeZone`,
default `America/Santiago`, sent to Graph as the Windows id `Pacific SA Standard Time`) and Graph's
`dateTimeTimeZone`. To Do keeps only the date for `dueDateTime` and `completedDateTime`: a due date written
through Graph, and every completion date, comes back at 00:00 UTC, so `TodoDates.ToLocalDate` reads a value at
exactly 00:00 UTC as the date itself and converts any other value (app-set due dates are local midnight in UTC).
`FakeGraphHandler` mimics this. Importance also accepts the Spanish aliases `baja`/`media`/`alta`.

**Configuration** is the `TodoMcp` section (`Options/TodoMcpOptions.cs`), validated at startup by
`TodoMcpOptionsValidator` (`ValidateOnStart`). `PublicBaseUrl` must be scheme and host only, https except
localhost. Redirect URIs: exact match, except http loopback (`localhost`, `127.0.0.1`), which matches on any
port (RFC 8252) for Claude Code.

## Tests

`tests/PfTodoMcp.Tests/TestHost.cs` hosts the real app with `WebApplicationFactory`, swapping in
`FakeEntraClient` and `FakeGraphHandler` plus a controllable `TimeProvider`. `TestApp` drives the whole flow
the way Claude does (`RegisterAsync`, `AuthorizeAsync`, `RedeemAsync`, `RefreshAsync`, `ConnectAsync`) and
returns an MCP client (`McpClientAsync`). Anything time-based must use the injected `TimeProvider` (not
`DateTime.UtcNow` or the real clock), or expiry tests break.

## Claude Code setup (`.claude/`)

- `hooks/session-start.sh`: in cloud sessions installs the .NET 11 SDK (apt, else copied from the
  `mcr.microsoft.com/dotnet/sdk:11.0` image).
- `hooks/pre-commit-gate.sh`: blocks `git commit`/`git push` until `dotnet test` passes for changes under
  `src/` or `tests/`. Humans can bypass with `PFTODO_SKIP_GATE=1`.
- `agents/code-review.md`: review agent with the OAuth and token checks specific to this repo; run it before
  committing changes under `src/PfTodoMcp/Auth/`.
- `settings.json`: `az` and `git push` ask first; force pushes and `git reset --hard` are denied.
