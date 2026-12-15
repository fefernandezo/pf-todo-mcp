# pf-todo-mcp

Servidor MCP propio para que Claude lea y gestione tus tareas de **Microsoft To Do** a través de Microsoft Graph.
Hecho en **.NET 11** (SDK 11.0.101) con el SDK oficial de MCP para C# (`ModelContextProtocol.AspNetCore` 2.4.1).

## Herramientas que expone

| Herramienta | Qué hace |
| --- | --- |
| `list_task_lists` | Lista tus listas de To Do (marca cuál es "Tareas", la por defecto). |
| `list_tasks` | Lista tareas de una lista (por id o por nombre). Por defecto solo pendientes. |
| `create_task` | Crea una tarea con notas, vencimiento (`AAAA-MM-DD`), recordatorio (`AAAA-MM-DDTHH:MM`) e importancia. |
| `update_task` | Cambia título, notas, vencimiento, recordatorio o importancia. Puede quitar vencimiento o recordatorio. |
| `complete_task` | Marca una tarea como completada, o la reabre con `reopen=true`. |

No hay herramienta para borrar tareas. Las fechas se interpretan en `America/Santiago` (configurable).

## Cómo funciona el inicio de sesión

Claude exige OAuth con registro dinámico de clientes (DCR) y PKCE. Entra ID no ofrece DCR y, si se usa directo, pide un
dominio verificado como Application ID URI. Para evitar ambas cosas, este servidor actúa como su propio servidor de
autorización delante de Entra:

1. Claude llama a `/mcp` sin token y recibe `401` con la dirección de `/.well-known/oauth-protected-resource/mcp`.
2. Claude lee `/.well-known/oauth-authorization-server`, se registra solo en `/register` y abre `/authorize`.
3. El servidor te manda a iniciar sesión en Microsoft (tu tenant) y vuelve a `/oauth/callback`.
4. Claude canjea el código en `/token` y recibe tokens del servidor. Esos tokens llevan cifrados (ASP.NET Data Protection)
   los tokens de Graph de tu usuario. El servidor **no guarda nada en base de datos**.
5. Cada llamada a una herramienta usa tu token de Graph con el permiso delegado `Tasks.ReadWrite`.

Detalles de seguridad:

- Solo se aceptan las redirect URIs de Claude (`https://claude.ai/api/mcp/auth_callback`) y las de loopback de Claude Code.
- `AllowedUsers` limita quién puede conectarse, además de que la app de Entra es de un solo tenant.
- Los códigos de autorización y los refresh tokens se usan una sola vez (se rotan en cada refresh).
- Las llaves de Data Protection deben persistir (ver abajo). Si se pierden, Claude pide volver a conectar.
- Pensado para **una sola instancia**: la detección de reuso de códigos vive en memoria.

## Requisitos

- .NET SDK 11 (`dotnet --version` ≥ 11.0.100).
- Azure CLI (`az`) con sesión iniciada en la suscripción donde lo vas a publicar.
- Permiso para registrar aplicaciones en tu tenant de Entra (pfdigital.cl).

## Paso 1: crear la Web App (para conocer su dirección)

La dirección pública se necesita para registrar la app en Entra, así que primero se crea el App Service.

```bash
az webapp list-runtimes --os linux | grep DOTNET
```

Si aparece `DOTNETCORE:11.0`, sigue con la **opción A**. Si no aparece, usa la **opción B** (contenedor) del paso 4.

```bash
RG=rg-pf-todo-mcp
APP=pf-todo-mcp            # debe ser único en Azure
LOCATION=brazilsouth

az group create -n $RG -l $LOCATION
az appservice plan create -g $RG -n plan-$APP --is-linux --sku B1
az webapp create -g $RG -p plan-$APP -n $APP --runtime "DOTNETCORE:11.0"
az webapp update -g $RG -n $APP --https-only true
az webapp config set -g $RG -n $APP --always-on true

HOST=$(az webapp show -g $RG -n $APP --query defaultHostName -o tsv)
echo "https://$HOST"
```

Guarda esa URL: es tu `PublicBaseUrl`. Las apps nuevas pueden tener un nombre con sufijo
(por ejemplo `pf-todo-mcp-abc123.brazilsouth-01.azurewebsites.net`); usa exactamente el que muestra el comando.

## Paso 2: registrar la app en Entra ID

En el [centro de administración de Entra](https://entra.microsoft.com):

1. **Applications > App registrations > New registration**
   - Nombre: `PF To Do MCP`
   - Supported account types: **Accounts in this organizational directory only (single tenant)**
   - Redirect URI: plataforma **Web**, valor `https://<HOST>/oauth/callback`
2. En **Overview**, copia el **Application (client) ID** y el **Directory (tenant) ID**.
3. **Certificates & secrets > Client secrets > New client secret**. Copia el **Value** (se ve una sola vez).
   Anota la fecha de vencimiento: hay que renovarlo antes.
4. **API permissions > Add a permission > Microsoft Graph > Delegated permissions** y agrega:
   `Tasks.ReadWrite`, `User.Read`, `offline_access`, `openid`, `profile`.
5. Opcional pero recomendado: **Grant admin consent for PF Digital**, así no te pide consentimiento al conectar.

No hace falta exponer una API, ni Application ID URI, ni dominio verificado.

Con Azure CLI sería equivalente:

```bash
az ad app create --display-name "PF To Do MCP" --sign-in-audience AzureADMyOrg \
  --web-redirect-uris "https://$HOST/oauth/callback"
```

(los permisos y el secreto igual conviene revisarlos en el portal).

## Paso 3: configurar la Web App

```bash
az webapp config appsettings set -g $RG -n $APP --settings \
  TodoMcp__PublicBaseUrl="https://$HOST" \
  TodoMcp__Entra__TenantId="<tenant-id>" \
  TodoMcp__Entra__ClientId="<client-id>" \
  TodoMcp__Entra__ClientSecret="<client-secret>" \
  TodoMcp__AllowedUsers__0="<tu-usuario>@pfdigital.cl" \
  TodoMcp__TimeZone="America/Santiago" \
  DataProtection__KeysPath="/home/data-protection-keys"
```

- `/home` es persistente en App Service Linux, por eso las llaves quedan ahí.
- Mejor aún, guarda el secreto en Key Vault y usa una
  [referencia de Key Vault](https://learn.microsoft.com/azure/app-service/app-service-key-vault-references)
  en `TodoMcp__Entra__ClientSecret`.
- `AllowedUsers` acepta varios: `TodoMcp__AllowedUsers__1=...`. Vacío = cualquier usuario del tenant.

## Paso 4: publicar

### Opción A: código (.NET 11 nativo en App Service)

```bash
dotnet publish src/PfTodoMcp -c Release -o publish
(cd publish && zip -r ../app.zip .)
az webapp deploy -g $RG -n $APP --src-path app.zip --type zip
```

### Opción B: contenedor (si App Service todavía no ofrece .NET 11)

El `Dockerfile` usa las imágenes oficiales `mcr.microsoft.com/dotnet/sdk:11.0` y `aspnet:11.0`.
Con Azure Container Apps, que construye la imagen en la nube:

```bash
az containerapp up -g $RG -n $APP -l $LOCATION --source . --ingress external --target-port 8080
az containerapp update -g $RG -n $APP --min-replicas 1 --max-replicas 1
HOST=$(az containerapp show -g $RG -n $APP --query properties.configuration.ingress.fqdn -o tsv)
```

En Container Apps el disco no persiste, así que las llaves van a un blob:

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
  TodoMcp__AllowedUsers__0="<tu-usuario>@pfdigital.cl" \
  DataProtection__BlobUri="https://$STG.blob.core.windows.net/dataprotection/keys.xml"
```

Con esta opción, la redirect URI de Entra (paso 2) es `https://<fqdn-de-container-apps>/oauth/callback`.

## Paso 5: comprobar que responde

```bash
curl https://$HOST/healthz
curl -i -X POST https://$HOST/mcp            # debe dar 401 con WWW-Authenticate: Bearer resource_metadata="..."
curl https://$HOST/.well-known/oauth-protected-resource/mcp
curl https://$HOST/.well-known/oauth-authorization-server
```

## Paso 6: conectarlo en Claude

1. En Claude, **Settings > Plugins > Add custom connector** (al final de la lista).
   Si tu Settings muestra **Connections**, la opción está ahí.
2. Nombre: `Microsoft To Do`. URL: `https://<HOST>/mcp`.
3. Deja vacíos el OAuth Client ID y el Client Secret de las opciones avanzadas: Claude se registra solo.
4. Pulsa **Connect**, inicia sesión con tu cuenta de PF Digital y acepta los permisos.

Prueba pidiéndole a Claude: "¿qué tareas tengo pendientes en To Do?".

## Desarrollo local

```bash
cd src/PfTodoMcp
dotnet user-secrets set "TodoMcp:Entra:TenantId" "<tenant-id>"
dotnet user-secrets set "TodoMcp:Entra:ClientId" "<client-id>"
dotnet user-secrets set "TodoMcp:Entra:ClientSecret" "<client-secret>"
dotnet run --launch-profile http
```

En desarrollo `PublicBaseUrl` es `http://localhost:5106`. Para probar el login en local agrega también
`http://localhost:5106/oauth/callback` como redirect URI (plataforma Web) en la app de Entra.
Puedes probar con [MCP Inspector](https://github.com/modelcontextprotocol/inspector) apuntando a `http://localhost:5106/mcp`.

## Pruebas

```bash
dotnet test
```

40 pruebas: flujo OAuth completo (registro, PKCE, reuso de códigos y refresh tokens, tokens vencidos o alterados,
usuarios permitidos, cookie del navegador), herramientas contra un Graph simulado (fechas en hora de Chile,
listas por nombre, errores) y validaciones de configuración. Usan Microsoft Testing Platform (ver `global.json`).

## Configuración

| Clave | Por defecto | Descripción |
| --- | --- | --- |
| `TodoMcp:PublicBaseUrl` | (obligatoria) | `https://host` público, sin ruta. |
| `TodoMcp:McpPath` | `/mcp` | Ruta del endpoint MCP. |
| `TodoMcp:Entra:TenantId` | (obligatoria) | Tenant de Entra. `common` o `consumers` para cuentas personales. |
| `TodoMcp:Entra:ClientId` / `ClientSecret` | (obligatorias) | App registrada en el paso 2. |
| `TodoMcp:AllowedUsers` | vacío | Lista de UPN que pueden conectarse. |
| `TodoMcp:AllowedRedirectUris` | Claude + loopback | Redirect URIs aceptadas en `/register`. |
| `TodoMcp:TimeZone` | `America/Santiago` | Zona para vencimientos y recordatorios. |
| `TodoMcp:RefreshTokenLifetime` | `90.00:00:00` | Vida del refresh token propio. |
| `DataProtection:KeysPath` | vacío | Carpeta persistente para las llaves (App Service: `/home/...`). |
| `DataProtection:BlobUri` | vacío | Blob para las llaves, con identidad administrada (Container Apps). |

## Mantenimiento

- **Secreto de Entra**: renuévalo antes de que venza y actualiza `TodoMcp__Entra__ClientSecret`.
- **Cortar el acceso**: borra la carpeta o blob de llaves y reinicia; todos los tokens dejan de valer.
  También puedes revocar las sesiones del usuario en Entra.
