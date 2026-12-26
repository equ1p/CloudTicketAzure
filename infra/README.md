# CloudTicket Infrastructure (Bicep) & CI/CD

This directory contains the Azure Infrastructure as Code (Bicep) templates and post-deployment SQL script for CloudTicket, replacing the legacy `deploy.sh` script with key-less Managed Identity authentication, Private Endpoint connectivity to Azure SQL, Application Insights, and Azure Monitor alerts.

## Prerequisites

- [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli) with Bicep (`az bicep version`).
- An Azure subscription and a target resource group.
- Permissions on the target resource group to create resources and assign RBAC roles (`Contributor` + `User Access Administrator`, or `Owner`).
- A Microsoft Entra ID security group (recommended) or user to act as the Azure SQL Server administrator (note its display name and Object ID).

## 1. Deploy Infrastructure

Create the resource group (for example in `polandcentral`):

```bash
az group create \
  --name rg-cloudticket-polandcentral \
  --location polandcentral
```

Deploy using `infra/main.bicep` and override the required Entra SQL administrator parameters (never commit real object IDs):

```bash
az deployment group create \
  -g rg-cloudticket-polandcentral \
  -f infra/main.bicep \
  -p sqlAdminGroupName='<entra-sql-admin-group-name>' \
  -p sqlAdminGroupObjectId='<object-id>' \
  -p alertEmail='ops@example.com'
```

Or deploy with the `.bicepparam` file (Azure CLI reads `using './main.bicep'` from the parameter file, so `-f` is omitted when using a `.bicepparam` file):

```bash
az deployment group create \
  -g rg-cloudticket-polandcentral \
  -p infra/main.bicepparam \
  -p sqlAdminGroupName='<entra-sql-admin-group-name>' \
  -p sqlAdminGroupObjectId='<object-id>'
```

To validate the template locally without deploying:

```bash
az bicep build --file infra/main.bicep
```

Resource names use a deterministic `uniqueString(resourceGroup().id)` suffix, so re-running the deployment against the same resource group is idempotent.

### Key Outputs

After deployment, note the outputs (`az deployment group show ... --query properties.outputs`):

- `webAppName` / `webAppDefaultHostName`
- `functionAppName`
- `sqlServerFqdn` / `sqlDatabaseName`
- `webAppPrincipalId` / `functionAppPrincipalId`

## 2. Post-Deploy SQL Identity Grant (One-Time)

Azure SQL is deployed with Entra-only authentication (`azureADOnlyAuthentication: true`) and `publicNetworkAccess: 'Disabled'`. After the first infrastructure deployment, grant the Web App's system-assigned managed identity access to the application database:

1. Connect to the application database (`sqldb-cloudticket`, **not** `master`) as a member of `sqlAdminGroupName` from inside the VNet (for example via a jump host/Bastion, VNet-integrated Cloud Shell, or a temporary private connection).
2. Open [sql/grant-identities.sql](./sql/grant-identities.sql), replace `<webAppName>` with the `webAppName` deployment output, and execute it.

This creates the external database user for the Web App and adds it to `db_datareader`, `db_datawriter`, and `db_ddladmin` (`db_ddladmin` is needed so EF Core migrations can run on startup when `Database__MigrateOnStartup=true`). The Function App does not access Azure SQL and needs no database permissions.

## 3. GitHub Actions CI/CD Setup (OIDC)

Workflows in `.github/workflows/`:

- **`ci.yml`**: Runs on pushes to `main` and pull requests. Builds and tests the .NET 11 solution (excluding `Category=KnownDefect` tests) and runs frontend ESLint + Vite production build.
- **`deploy.yml`**: Triggered manually via `workflow_dispatch` with an optional `deploy_infra` boolean input. Authenticates to Azure using OpenID Connect (OIDC) with no long-lived credentials, optionally deploys `infra/main.bicep`, builds the React SPA into `CloudTicketAzure/wwwroot/` on the runner, publishes both .NET projects, and deploys to the Web App and Function App.

### Configure Entra Federated Identity Credential

1. Create a Microsoft Entra ID App Registration (or User-Assigned Managed Identity) for GitHub Actions.
2. Add a **Federated credential** for your repository (scenario: *GitHub Actions deploying Azure resources*) scoped to the branch (for example `main`) or deployment environment you trigger deploys from.
3. Assign RBAC roles to that service principal on the target Resource Group:
   - `Contributor` + `User Access Administrator` if running `deploy.yml` with `deploy_infra=true` (needed to create resources and RBAC role assignments).
   - `Website Contributor` is sufficient if `deploy_infra` is always `false`.

### Configure GitHub Repository Secrets & Variables

**Repository Secrets** (`Settings -> Secrets and variables -> Actions -> Secrets`):

| Secret | Description |
| --- | --- |
| `AZURE_CLIENT_ID` | Application (client) ID of the Entra app / managed identity |
| `AZURE_TENANT_ID` | Microsoft Entra tenant ID |
| `AZURE_SUBSCRIPTION_ID` | Target Azure subscription ID |

**Repository Variables** (`Settings -> Secrets and variables -> Actions -> Variables`):

| Variable | Required when | Description |
| --- | --- | --- |
| `AZURE_RESOURCE_GROUP` | `deploy_infra=true` | Target resource group name |
| `SQL_ADMIN_GROUP_NAME` | `deploy_infra=true` | Display name of the Entra SQL admin group/user |
| `SQL_ADMIN_GROUP_OBJECT_ID` | `deploy_infra=true` | Object ID of the Entra SQL admin group/user |
| `SQL_SKU_NAME` | Optional | SQL Database SKU name (defaults to `S0`) |
| `ALERT_EMAIL` | Optional | Email address for alert Action Group (empty skips Action Group) |
| `WEB_APP_NAME` | `deploy_infra=false` | Existing Web App name (auto-populated from Bicep outputs when `deploy_infra=true`) |
| `FUNC_APP_NAME` | `deploy_infra=false` | Existing Function App name (auto-populated from Bicep outputs when `deploy_infra=true`) |

## Known Limitations

- **Service Bus Basic has no Private Endpoints**: Private Link for Azure Service Bus requires the Premium tier. Service Bus stays on its public endpoint with local SAS auth disabled (`disableLocalAuth: true`) and RBAC-only access.
- **Storage Account on public endpoint**: Storage remains on its public endpoint so Azure services and Functions host management work without extra private networking cost, but shared-key access and anonymous blob access are disabled (`allowSharedKeyAccess: false`, `allowBlobPublicAccess: false`) and access is enforced via Entra RBAC.
- **Shared Linux B1 App Service Plan**: Both the Web App and the Function App share a single B1 plan to keep costs low. They share CPU/memory and cannot scale independently or use zone redundancy.
- **Legacy `deploy.sh`**: The root `deploy.sh` script is kept for historical reference only and uses SQL passwords, shared keys, and `0.0.0.0` SQL firewall rules. Do not use it for new deployments.
