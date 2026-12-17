# CloudTicket

An Azure-backed ticket purchasing application demonstrating transactional outbox messaging, idempotent HTTP mutations, and optimistic concurrency control.

![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat-square)
![ASP.NET Core](https://img.shields.io/badge/ASP.NET_Core-11.0-512BD4?style=flat-square)
![EF Core](https://img.shields.io/badge/EF_Core-11.0.1-512BD4?style=flat-square)
![React 19](https://img.shields.io/badge/React-19-61DAFB?style=flat-square&logo=react&logoColor=black)
![Vite 8](https://img.shields.io/badge/Vite-8-646CFF?style=flat-square&logo=vite&logoColor=white)
![Azure](https://img.shields.io/badge/Azure-SQL_%7C_Storage_%7C_Service_Bus_%7C_Functions-0078D4?style=flat-square)

## Overview

CloudTicket is a full-stack event ticketing system built with ASP.NET Core, React, and Azure managed services. It models a high-contention purchase workflow where each ticket represents a single inventory item that can be bought at most once.

When multiple buyers click "Buy" simultaneously or a client retries a timed-out request, naive implementations risk double-selling tickets, creating duplicate orders, or losing post-purchase notifications if a broker call fails after the database commits. CloudTicket addresses these failure modes with atomic SQL state transitions, database-enforced uniqueness, idempotency keys persisted in Azure Table Storage, and asynchronous confirmation delivery through an outbox relay and an isolated Azure Function worker.

**Key features**

- **Browse & inspect events**: Filter available and sold tickets and view buyer details on [EventsPage.jsx](./cloudticket-frontend/src/pages/EventsPage.jsx) and [TicketDetailPage.jsx](./cloudticket-frontend/src/pages/TicketDetailPage.jsx).
- **Safe concurrent checkout**: Prevent double-sales using SQL `rowversion` concurrency tokens and a unique constraint on `Orders.TicketId`.
- **Idempotent purchase endpoint**: Require an `Idempotency-Key` header on `POST /api/tickets/buy` and replay cached `2xx` responses on retries.
- **Reliable async notifications**: Persist domain events in SQL alongside the order, publish to Azure Service Bus `email-queue` via a background worker, and process messages in an isolated Azure Function.
- **Order history & user switching**: Switch between seeded users in the header and view per-user purchase history on [MyOrdersPage.jsx](./cloudticket-frontend/src/pages/MyOrdersPage.jsx).

## Architecture

The ASP.NET Core API hosts the vertical-slice REST endpoints, serves the built React SPA from `wwwroot`, and runs `OutboxProcessor` as a hosted background service.

```mermaid
flowchart LR
    SPA["React 19 SPA"] -->|"/api/*"| API["ASP.NET Core API"]
    subgraph Host["ASP.NET Core Process"]
        API
        Outbox["OutboxProcessor - 5s poll"]
    end
    API -->|"Check and save Idempotency-Key"| Table["Azure Table Storage - IdempotencyKeys"]
    API -->|"Single SaveChangesAsync transaction"| SQL["Azure SQL Database"]
    Outbox -->|"Read unprocessed rows"| SQL
    Outbox -->|"Publish TicketPurchasedEvent"| SB["Azure Service Bus - email-queue"]
    SB -->|"ServiceBusTrigger"| Func["Azure Function - EmailSenderFunction"]
```

### Purchase flow

Every `POST /api/tickets/buy` request passes through `IdempotencyMiddleware` before reaching `TicketService`, covering first-time purchases, idempotent retries, and concurrent conflict handling:

```mermaid
sequenceDiagram
    participant Client as React SPA
    participant MW as IdempotencyMiddleware
    participant Table as Azure Table Storage
    participant Svc as TicketService
    participant SQL as Azure SQL
    participant Outbox as OutboxProcessor
    participant SB as Service Bus email-queue
    participant Fn as EmailSenderFunction

    Client->>MW: POST /api/tickets/buy with Idempotency-Key
    alt Missing Idempotency-Key
        MW-->>Client: 400 Bad Request
    else Header present
        MW->>Table: GetEntityAsync by Idempotency-Key
        alt Cache hit
            Table-->>MW: Cached JSON response
            MW-->>Client: 200 OK replay
        else Cache miss
            Table-->>MW: 404 Not Found
            MW->>Svc: BuyTicketAsync
            Svc->>SQL: Load Ticket and User
            alt Ticket already IsSold or RowVersion conflict
                Svc-->>MW: 409 Conflict
                MW-->>Client: 409 Conflict without caching
            else Ticket available
                Svc->>SQL: Single SaveChangesAsync - Ticket, Order, OutboxMessage
                SQL-->>Svc: Committed
                Svc-->>MW: 200 OK BuyTicketResponse
                MW->>Table: UpsertEntityAsync - 2xx response body
                MW-->>Client: 200 OK BuyTicketResponse
            end
        end
    end

    loop Every 5 seconds
        Outbox->>SQL: Query 20 unprocessed OutboxMessages
        Outbox->>SB: SendMessageAsync to email-queue
        Outbox->>SQL: Mark ProcessedOn or record Error
    end
    SB->>Fn: Trigger EmailSenderFunction
```

## Engineering highlights

- **Transactional Outbox**: Calling a message broker inside a request handler risks orphaned messages on rollback or lost messages if the broker fails after `COMMIT`. `TicketService` writes `Ticket`, `Order`, and `OutboxMessage` in a single `SaveChangesAsync` transaction, while `OutboxProcessor` polls every 5 seconds in batches of 20, records `Error` on failure, and retries on the next cycle. See [TicketService.cs](./CloudTicketAzure/Features/Tickets/TicketService.cs) and [OutboxProcessor.cs](./CloudTicketAzure/Infrastructure/Services/OutboxProcessor.cs).
- **Idempotency keys**: Network timeouts can cause clients to retry `POST /api/tickets/buy`. `IdempotencyMiddleware` enforces the `Idempotency-Key` header, caches `2xx` response bodies in Azure Table Storage (`IdempotencyKeys` table, partition `"idempotency"`), and replays the stored `200 OK` JSON without re-executing `TicketService`. Non-`2xx` responses are not cached. See [IdempotencyMiddleware.cs](./CloudTicketAzure/Middleware/IdempotencyMiddleware.cs) and [IdempotencyService.cs](./CloudTicketAzure/Infrastructure/Services/IdempotencyService.cs).
- **Optimistic concurrency & DB uniqueness**: Two buyers checking availability at the same time can both read `IsSold == false`. `Ticket` carries a SQL `rowversion` token so EF Core raises `DbUpdateConcurrencyException` on `SaveChangesAsync` when the ticket row was modified after it was read and the `rowversion` no longer matches (mapped to `409 Conflict`), backed by a unique index (`IX_Orders_TicketId`) on `Orders.TicketId` as a database-level guarantee. See [TicketConfiguration.cs](./CloudTicketAzure/Infrastructure/Data/Configurations/TicketConfiguration.cs), [OrderConfiguration.cs](./CloudTicketAzure/Infrastructure/Data/Configurations/OrderConfiguration.cs), and [TicketService.cs](./CloudTicketAzure/Features/Tickets/TicketService.cs).
- **SQL transient fault retry**: Cloud database connections experience brief blips and failovers. EF Core is configured with `EnableRetryOnFailure` (up to 3 retries, max delay 5 seconds). See [Program.cs](./CloudTicketAzure/Program.cs).
- **Filtered indexes**: Unbounded scans over processed outbox history degrade as tables grow. Filtered index `IX_OutboxMessages_Unprocessed` (`[ProcessedOn] IS NULL`) backs the `OutboxProcessor` polling query, while `IX_Tickets_Available` (`[IsSold] = 0`) indexes only unsold tickets and is ready for availability queries (currently `GET /api/tickets` returns all tickets and filters client-side). See [TicketConfiguration.cs](./CloudTicketAzure/Infrastructure/Data/Configurations/TicketConfiguration.cs) and [OutboxMessageConfiguration.cs](./CloudTicketAzure/Infrastructure/Data/Configurations/OutboxMessageConfiguration.cs).
- **Isolated-worker Azure Function**: Generating ticket PDFs and sending email inside the checkout request adds latency and coupling. `EmailSenderFunction` runs out-of-process on `dotnet-isolated` (Functions v4, `.NET 11`), triggered by `email-queue`. See [EmailSenderFunction.cs](./CloudTicketAzure.Functions/EmailSenderFunction.cs) and [CloudTicketAzure.Functions.csproj](./CloudTicketAzure.Functions/CloudTicketAzure.Functions.csproj).
- **Vertical-slice structure**: Instead of sprawling service/repository layers across the whole app, endpoints are grouped by domain slice (`Tickets`, `Orders`, `Users`) with controllers projecting directly via `.Select(...)` and business errors returned as result tuples. See [TicketsController.cs](./CloudTicketAzure/Features/Tickets/TicketsController.cs), [OrdersController.cs](./CloudTicketAzure/Features/Orders/OrdersController.cs), and [UsersController.cs](./CloudTicketAzure/Features/Users/UsersController.cs).

## Tech stack

| Layer | Technologies |
| --- | --- |
| Backend API | .NET 11, ASP.NET Core, EF Core 11.0.1 (SQL Server), Microsoft.AspNetCore.OpenApi 11.0.1 |
| Background Worker | Azure Functions v4 (`dotnet-isolated`, .NET 11), `Azure.Functions.Sdk` 1.1.0, `Microsoft.Azure.Functions.Worker` 2.52.0, ServiceBus Extension 5.24.0 |
| Frontend SPA | React 19, Vite 8, React Router 7, React Bootstrap 2, Bootstrap 5, Axios, React Toastify, React Icons, `uuid` |
| Cloud & Messaging | Azure SQL Database (Basic), Azure Table Storage (`Azure.Data.Tables` 12.11.0), Azure Service Bus (Basic, `Azure.Messaging.ServiceBus` 7.20.1), Azure App Service (Linux B1) |

## Project structure

```text
CloudTicketAzure/
├── CloudTicketAzure/                       # ASP.NET Core API & hosted SPA host
│   ├── Core/
│   │   ├── Entities/                       # User, Ticket (RowVersion), Order, OutboxMessage
│   │   └── Interfaces/                     # IIdempotencyService, IServiceBusPublisher
│   ├── Features/                           # Vertical slices: Tickets, Orders, Users
│   ├── Infrastructure/
│   │   ├── Data/                           # ApplicationDbContext, seed data, EF configurations
│   │   └── Services/                       # IdempotencyService, OutboxProcessor, ServiceBusPublisher
│   ├── Middleware/                         # IdempotencyMiddleware for POST /api/tickets/buy
│   ├── Migrations/                         # EF Core schema & seed migrations
│   ├── wwwroot/                            # Built SPA static assets served in production
│   └── Program.cs                          # DI, SQL retry, middleware pipeline, CORS, OpenAPI
├── CloudTicketAzure.Functions/             # Isolated Azure Functions worker project
│   ├── EmailSenderFunction.cs              # ServiceBusTrigger("email-queue") consumer
│   └── Program.cs                          # FunctionsApplication host setup
├── cloudticket-frontend/                   # React 19 + Vite 8 SPA
│   ├── src/api/                            # Axios client (/api base URL)
│   ├── src/context/                        # UserContext (header user picker state)
│   ├── src/hooks/                          # useApi data-fetching hook
│   ├── src/pages/                          # Home, Events, TicketDetail, MyOrders, PurchaseSuccess
│   └── vite.config.js                      # Dev proxy (/api -> http://localhost:5121)
├── CloudTicketAzure.slnx                   # Solution file
└── deploy.sh                               # Azure CLI resource provisioning script
```

## API reference

In `Development`, the OpenAPI document is exposed at `/openapi/v1.json`. All JSON payloads use `camelCase`.

| Method | Endpoint | Description |
| --- | --- | --- |
| `GET` | `/api/tickets` | List all tickets (`id`, `eventName`, `price`, `isSold`, `userId`) |
| `GET` | `/api/tickets/{id}` | Get ticket details by GUID, including `buyerName` when sold |
| `POST` | `/api/tickets/buy` | Purchase a ticket; requires `Idempotency-Key` header |
| `GET` | `/api/orders?userId={guid}` | List orders for a user, ordered newest first |
| `GET` | `/api/users` | List seeded users (`id`, `email`, `name`) |

### Example: `POST /api/tickets/buy`

```bash
curl -X POST http://localhost:5121/api/tickets/buy \
  -H "Content-Type: application/json" \
  -H "Idempotency-Key: 550e8400-e29b-41d4-a716-446655440000" \
  -d '{
    "ticketId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
    "userId": "11111111-1111-1111-1111-111111111111"
  }'
```

Sample `200 OK` response:

```json
{
  "orderId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "ticketId": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
  "eventName": "Ocean Elzy Concert",
  "totalAmount": 1500.00,
  "purchaseDate": "2026-12-17T12:00:00Z",
  "message": "Ticket purchased successfully! You will receive a confirmation email shortly."
}
```

Re-sending the same request with the same `Idempotency-Key` returns the cached `200 OK` JSON body from Azure Table Storage.

| Status | Condition | Body |
| --- | --- | --- |
| `400 Bad Request` | Missing or blank `Idempotency-Key` header | `{ "error": "The 'Idempotency-Key' header is required for this endpoint." }` |
| `404 Not Found` | `ticketId` or `userId` does not exist | `{ "error": "Ticket not found." }` or `{ "error": "User not found." }` |
| `409 Conflict` | Ticket already sold or concurrent `RowVersion` conflict | `{ "error": "Ticket has already been sold." }` or concurrency message |

## Getting started

### Prerequisites

- [.NET 11 SDK](https://dotnet.microsoft.com/) and `dotnet-ef` CLI tool (`dotnet tool install --global dotnet-ef --version 11.0.1`, or `dotnet tool update --global dotnet-ef --version 11.0.1` if already installed)
- [Node.js](https://nodejs.org/) (for building/running `cloudticket-frontend`)
- [Azure Functions Core Tools v4](https://learn.microsoft.com/azure/azure-functions/functions-run-local) (to run the worker locally)
- **Either** [Docker Desktop](https://www.docker.com/products/docker-desktop/) (recommended for local development with emulators — Option A) **or** Azure resources:
  - SQL Server or Azure SQL Database
  - Azure Storage account (for Azure Table Storage `IdempotencyKeys`)
  - Azure Service Bus namespace with an `email-queue` queue

### Option A: local emulators with Docker

Starts SQL Server 2022, Azurite (Blob, Queue, and Table Storage), and the Azure Service Bus emulator (`email-queue`) via Docker Compose.

> [!NOTE]
> SQL Server 2022 and the Azure Service Bus emulator only publish `linux/amd64` images. On Apple Silicon Macs, enable **Use Rosetta for x86_64/amd64 emulation on Apple Silicon** in Docker Desktop settings and ensure Docker has enough memory (SQL Server is capped at 2 GB; ~8 GB allocated to Docker Desktop works well).

1. Create `.env` from `.env.example`, set a strong `MSSQL_SA_PASSWORD`, and start the containers:

```bash
cp .env.example .env
docker compose up -d
```

2. Export the local connection strings, apply EF Core migrations (which seed 2 users and 10 tickets), and start the API:

```bash
export ConnectionStrings__DefaultConnection="Server=localhost,1433;Database=CloudTicket;User Id=sa;Password=<your MSSQL_SA_PASSWORD>;TrustServerCertificate=True"
export ConnectionStrings__AzureTableStorage="UseDevelopmentStorage=true"
export ConnectionStrings__AzureServiceBus="Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"

dotnet ef database update --project CloudTicketAzure
dotnet run --project CloudTicketAzure --launch-profile http
```

3. Start the frontend dev server in a second terminal (`http://localhost:5173`, proxies `/api` to `http://localhost:5121`):

```bash
cd cloudticket-frontend && npm ci && npm run dev
```

4. Start the Azure Function worker in a third terminal:

```bash
export AzureServiceBusConnection="Endpoint=sb://localhost;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;"
export AzureWebJobsStorage="UseDevelopmentStorage=true"

cd CloudTicketAzure.Functions && func start
```

5. Stop the containers when finished:

```bash
docker compose down      # stop containers, keep SQL Server and Azurite volumes
docker compose down -v   # stop containers and remove volumes
```

### Option B: Azure resources

#### 1. Configure connection strings

[CloudTicketAzure.csproj](./CloudTicketAzure/CloudTicketAzure.csproj) does not define a `UserSecretsId`, so initialize user secrets before setting connection strings:

```bash
dotnet user-secrets init --project CloudTicketAzure
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<your-sql-connection-string>" --project CloudTicketAzure
dotnet user-secrets set "ConnectionStrings:AzureTableStorage" "<your-table-storage-connection-string>" --project CloudTicketAzure
dotnet user-secrets set "ConnectionStrings:AzureServiceBus" "<your-service-bus-connection-string>" --project CloudTicketAzure
```

Update [CloudTicketAzure.Functions/local.settings.json](./CloudTicketAzure.Functions/local.settings.json) with your Service Bus connection string under `Values.AzureServiceBusConnection` (and `Values.AzureWebJobsStorage` if using Azurite or a Storage account), or set `AzureServiceBusConnection` as an environment variable instead. Because `local.settings.json` is tracked in git with placeholders, never commit real connection strings—if you edit it locally, run `git update-index --skip-worktree CloudTicketAzure.Functions/local.settings.json` first.

#### 2. Apply migrations & seed data

Apply the EF Core migrations, which create the schema and seed 2 users (`John Doe`, `Jane Smith`) and 10 event tickets:

```bash
dotnet ef database update --project CloudTicketAzure
```

#### 3. Run locally

Start each component in its own terminal:

```bash
# 1. API (http://localhost:5121)
dotnet run --project CloudTicketAzure --launch-profile http

# 2. Frontend dev server (http://localhost:5173, proxies /api -> http://localhost:5121)
cd cloudticket-frontend && npm ci && npm run dev

# 3. Azure Function worker
cd CloudTicketAzure.Functions && func start
```

## Deployment

### 1. Provision Azure infrastructure

Fill in `SQL_ADMIN` and `SQL_PASS` in [deploy.sh](./deploy.sh) and run it to provision resources in `polandcentral` (`rg-cloudticket-polandcentral`):

- Storage account (`Standard_LRS`) and `IdempotencyKeys` table
- Azure SQL Server, Basic SQL Database (`sqldb-cloudticket`), and `AllowAzureIps` firewall rule
- Azure Service Bus namespace (Basic SKU) and `email-queue`
- One Linux B1 App Service Plan hosting both the Web App (`DOTNETCORE|11.0`) and the Function App (`dotnet-isolated` 11, Functions v4)

### 2. Build the SPA into `wwwroot`

The ASP.NET Core API serves the production frontend from `CloudTicketAzure/wwwroot/` using `UseDefaultFiles`, `UseStaticFiles`, and `MapFallbackToFile("index.html")`:

```bash
cd cloudticket-frontend
npm ci
npm run build
rm -rf ../CloudTicketAzure/wwwroot/*
cp -R dist/* ../CloudTicketAzure/wwwroot/
```

### 3. Configure app settings & publish

Set the production connection strings in Azure App Service configuration:
- **Web App**: `ConnectionStrings:DefaultConnection`, `ConnectionStrings:AzureTableStorage`, `ConnectionStrings:AzureServiceBus`
- **Function App**: `AzureServiceBusConnection`

Publish both projects using the Zip Deploy publish profiles in [CloudTicketAzure/Properties/PublishProfiles](./CloudTicketAzure/Properties/PublishProfiles) and [CloudTicketAzure.Functions/Properties/PublishProfiles](./CloudTicketAzure.Functions/Properties/PublishProfiles) (or via `dotnet publish` / `az webapp deploy` / `func azure functionapp publish`).

## Limitations & roadmap

**Current limitations**

- **No authentication**: User identity is selected from a header dropdown backed by the two seeded users.
- **Simulated email & PDF generation**: [EmailSenderFunction.cs](./CloudTicketAzure.Functions/EmailSenderFunction.cs) logs the email payload and simulates PDF generation with a 1-second delay instead of calling an email provider or rendering a real PDF.
- **No automated tests or CI**: The solution contains no test projects and no CI/CD workflow files.
- **Hardcoded CORS origin**: [Program.cs](./CloudTicketAzure/Program.cs) restricts CORS to `http://localhost:5173`.
- **Unbounded outbox retries**: `OutboxProcessor` records `Error` on publish failures and retries on every 5-second poll with no max-retry threshold, backoff, or dead-letter queue handling.

**Next steps**

- Add integration tests with `WebApplicationFactory` and Testcontainers (SQL Server + Azurite) covering concurrent purchases and idempotency replay.
- Add retry limits, exponential backoff, and dead-letter status handling to `OutboxProcessor`.
- Replace simulated logging in `EmailSenderFunction` with real PDF generation (stored in Azure Blob Storage) and an email provider such as Azure Communication Services.
- Add authentication (ASP.NET Core Identity or Microsoft Entra ID) and derive `userId` from claims instead of the request body.
- Externalize CORS origins to configuration and add a GitHub Actions CI/CD pipeline for build, test, and Zip Deploy.

## Author

GitHub: [https://github.com/equ1p](https://github.com/equ1p)
