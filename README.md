# pf-todo-mcp

A self-hosted MCP server that lets Claude read and manage your **Microsoft To Do** tasks through Microsoft Graph.
Built on **.NET 11** (SDK 11.0.101) with the official MCP C# SDK (`ModelContextProtocol.AspNetCore` 2.4.1).

## Tools

| Tool | What it does |
| --- | --- |
| `list_task_lists` | Lists your To Do lists (flags "Tasks", the default list). |
| `list_tasks` | Lists tasks in a list (by id or by name). Only open tasks by default. |
| `create_task` | Creates a task with notes, due date (`YYYY-MM-DD`), reminder (`YYYY-MM-DDTHH:MM`) and importance. |
| `update_task` | Changes title, notes, due date, reminder or importance. Can clear the due date or the reminder. |
| `complete_task` | Marks a task as completed, or reopens it with `reopen=true`. |

There is no tool to delete tasks. Dates are interpreted in `America/Santiago` (configurable).

## How sign-in works

Claude requires OAuth with Dynamic Client Registration (DCR) and PKCE. Entra ID doesn't offer DCR and, when used
directly, requires a verified domain as the Application ID URI. To avoid both, this server acts as its own
authorization server in front of Entra:

1. Claude calls `/mcp` without a token and gets a `401` pointing to `/.well-known/oauth-protected-resource/mcp`.
2. Claude reads `/.well-known/oauth-authorization-server`, registers itself at `/register` and opens `/authorize`.
3. The server sends you to sign in with Microsoft (your tenant) and you come back to `/oauth/callback`.
4. Claude redeems the code at `/token` and receives the server's own tokens. Those tokens carry your user's Graph
   tokens, encrypted with ASP.NET Data Protection. The server **stores nothing in a database**.
5. Every tool call uses your Graph token with the delegated `Tasks.ReadWrite` permission.

Security details:

- Only Claude's redirect URI (`https://claude.ai/api/mcp/auth_callback`) and Claude Code's loopback URIs are accepted.
- `AllowedUsers` limits who can connect, on top of the Entra app being single-tenant.
- Authorization codes and refresh tokens are single-use (refresh tokens rotate on every refresh).
- The Data Protection keys must persist (see below). If they are lost, Claude asks you to reconnect.
- Designed for **a single instance**: code reuse detection lives in memory.

## Requirements

- .NET 11 SDK (`dotnet --version` ≥ 11.0.100).
- Azure CLI (`az`) signed in to the subscription you'll deploy to.
- Permission to register applications in your Entra tenant (pfdigital.cl).

## Step 1: create the Web App (to get its address)

The public address is needed to register the app in Entra, so the App Service comes first.

```bash
az webapp list-runtimes --os linux | grep DOTNET
```

If `DOTNETCORE:11.0` is listed, continue with **option A**. If it isn't, use **option B** (container) in step 4.

```bash
RG=rg-pf-todo-mcp
APP=pf-todo-mcp            # must be unique in Azure
LOCATION=brazilsouth

az group create -n $RG -l $LOCATION
az appservice plan create -g $RG -n plan-$APP --is-linux --sku B1
az webapp create -g $RG -p plan-$APP -n $APP --runtime "DOTNETCORE:11.0"
az webapp update -g $RG -n $APP --https-only true
az webapp config set -g $RG -n $APP --always-on true

HOST=$(az webapp show -g $RG -n $APP --query defaultHostName -o tsv)
echo "https://$HOST"
```

Keep that URL: it is your `PublicBaseUrl`. New apps may get a name with a suffix
(for example `pf-todo-mcp-abc123.brazilsouth-01.azurewebsites.net`); use exactly what the command prints.

## Step 2: register the app in Entra ID

In the [Entra admin center](https://entra.microsoft.com):

1. **Applications > App registrations > New registration**
   - Name: `PF To Do MCP`
   - Supported account types: **Accounts in this organizational directory only (single tenant)**
   - Redirect URI: platform **Web**, value `https://<HOST>/oauth/callback`
2. In **Overview**, copy the **Application (client) ID** and the **Directory (tenant) ID**.
3. **Certificates & secrets > Client secrets > New client secret**. Copy the **Value** (it is shown only once).
   Note the expiry date: it has to be renewed before then.
4. **API permissions > Add a permission > Microsoft Graph > Delegated permissions** and add:
   `Tasks.ReadWrite`, `User.Read`, `offline_access`, `openid`, `profile`.
5. Optional but recommended: **Grant admin consent for PF Digital**, so you aren't asked for consent when connecting.

You don't need to expose an API, set an Application ID URI, or verify a domain.

The Azure CLI equivalent:

```bash
az ad app create --display-name "PF To Do MCP" --sign-in-audience AzureADMyOrg \
  --web-redirect-uris "https://$HOST/oauth/callback"
```

(it's still worth reviewing the permissions and the secret in the portal).

## Step 3: configure the Web App

```bash
az webapp config appsettings set -g $RG -n $APP --settings \
  TodoMcp__PublicBaseUrl="https://$HOST" \
  TodoMcp__Entra__TenantId="<tenant-id>" \
  TodoMcp__Entra__ClientId="<client-id>" \
  TodoMcp__Entra__ClientSecret="<client-secret>" \
  TodoMcp__AllowedUsers__0="<your-user>@pfdigital.cl" \
  TodoMcp__TimeZone="America/Santiago" \
  DataProtection__KeysPath="/home/data-protection-keys"
```

- `/home` is persistent on App Service Linux, which is why the keys go there.
- Better still, keep the secret in Key Vault and use a
  [Key Vault reference](https://learn.microsoft.com/azure/app-service/app-service-key-vault-references)
  for `TodoMcp__Entra__ClientSecret`.
- `AllowedUsers` takes several entries: `TodoMcp__AllowedUsers__1=...`. Empty = any user in the tenant.

## Step 4: deploy

### Option A: code (native .NET 11 on App Service)

```bash
dotnet publish src/PfTodoMcp -c Release -o publish
(cd publish && zip -r ../app.zip .)
az webapp deploy -g $RG -n $APP --src-path app.zip --type zip
```

### Option B: container (if App Service doesn't offer .NET 11 yet)

The `Dockerfile` uses the official `mcr.microsoft.com/dotnet/sdk:11.0` and `aspnet:11.0` images.
With Azure Container Apps, which builds the image in the cloud:

```bash
az containerapp up -g $RG -n $APP -l $LOCATION --source . --ingress external --target-port 8080
az containerapp update -g $RG -n $APP --min-replicas 1 --max-replicas 1
HOST=$(az containerapp show -g $RG -n $APP --query properties.configuration.ingress.fqdn -o tsv)
```

Container Apps disks don't persist, so the keys go to a blob:

```bash
STG=stpftodomcp$RANDOM
az storage account create -g $RG -n $STG -l $LOCATION --sku Standard_LRS
az storage container create --account-name $STG -n dataprotection
az containerapp identity assign -g $RG -n $APP --system-assigned
PRINCIPAL=$(az containerapp show -g $RG -n $APP --query identity.principalId -o tsv)
az role assignment create --assignee $PRINCIPAL --role "Storage Blob Data Contributor" \
  --scope $(az storage account show -g $RG -n $STG --query id -o tsv)

az containerapp update -g $RG -n $APP --set-env-vars \
  TodoMcp__PublicBaseUrl="https://$HOST" \
  TodoMcp__Entra__TenantId="<tenant-id>" \
  TodoMcp__Entra__ClientId="<client-id>" \
  TodoMcp__Entra__ClientSecret="<client-secret>" \
  TodoMcp__AllowedUsers__0="<your-user>@pfdigital.cl" \
  DataProtection__BlobUri="https://$STG.blob.core.windows.net/dataprotection/keys.xml"
```

With this option, the Entra redirect URI (step 2) is `https://<container-apps-fqdn>/oauth/callback`.

## Step 5: check that it responds

```bash
curl https://$HOST/healthz
curl -i -X POST https://$HOST/mcp            # should return 401 with WWW-Authenticate: Bearer resource_metadata="..."
curl https://$HOST/.well-known/oauth-protected-resource/mcp
curl https://$HOST/.well-known/oauth-authorization-server
```

## Step 6: connect it in Claude

1. In Claude, go to **Settings > Plugins > Add custom connector** (at the end of the list).
   If your Settings shows **Connections**, the option is there.
2. Name: `Microsoft To Do`. URL: `https://<HOST>/mcp`.
3. Leave the OAuth Client ID and Client Secret under advanced settings empty: Claude registers itself.
4. Press **Connect**, sign in with your PF Digital account and accept the permissions.

Try asking Claude: "What tasks do I have pending in To Do?".

## Local development

```bash
cd src/PfTodoMcp
dotnet user-secrets set "TodoMcp:Entra:TenantId" "<tenant-id>"
dotnet user-secrets set "TodoMcp:Entra:ClientId" "<client-id>"
dotnet user-secrets set "TodoMcp:Entra:ClientSecret" "<client-secret>"
dotnet run --launch-profile http
```

In development `PublicBaseUrl` is `http://localhost:5106`. To test sign-in locally, also add
`http://localhost:5106/oauth/callback` as a redirect URI (Web platform) in the Entra app.
You can test with [MCP Inspector](https://github.com/modelcontextprotocol/inspector) pointed at `http://localhost:5106/mcp`.

## Tests

```bash
dotnet test
```

40 tests: the full OAuth flow (registration, PKCE, code and refresh token reuse, expired or tampered tokens,
allowed users, browser cookie), the tools against a simulated Graph (Chile local time dates, lists by name, errors)
and configuration validation. They run on Microsoft Testing Platform (see `global.json`).

## Configuration

| Key | Default | Description |
| --- | --- | --- |
| `TodoMcp:PublicBaseUrl` | (required) | Public `https://host`, without a path. |
| `TodoMcp:McpPath` | `/mcp` | Path of the MCP endpoint. |
| `TodoMcp:Entra:TenantId` | (required) | Entra tenant. `common` or `consumers` for personal accounts. |
| `TodoMcp:Entra:ClientId` / `ClientSecret` | (required) | The app registered in step 2. |
| `TodoMcp:AllowedUsers` | empty | List of UPNs allowed to connect. |
| `TodoMcp:AllowedRedirectUris` | Claude + loopback | Redirect URIs accepted at `/register`. |
| `TodoMcp:TimeZone` | `America/Santiago` | Time zone for due dates and reminders. |
| `TodoMcp:RefreshTokenLifetime` | `90.00:00:00` | Lifetime of the server's own refresh token. |
| `DataProtection:KeysPath` | empty | Persistent folder for the keys (App Service: `/home/...`). |
| `DataProtection:BlobUri` | empty | Blob for the keys, using managed identity (Container Apps). |

## Maintenance

- **Entra secret**: renew it before it expires and update `TodoMcp__Entra__ClientSecret`.
- **Revoke access**: delete the keys folder or blob and restart; every token stops working.
  You can also revoke the user's sessions in Entra.
