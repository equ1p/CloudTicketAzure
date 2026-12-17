# CloudTicket Frontend

React single-page application for CloudTicket. See the [root README](../README.md) for overall architecture, backend services, and Azure infrastructure.

## Tech Stack

- **React 19** & **Vite 8** (plain JavaScript / JSX, no TypeScript)
- **Bootstrap 5** & **react-bootstrap 2** for layout and UI components
- **react-router-dom 7** for client-side routing
- **axios** for HTTP requests
- **react-toastify** for toast notifications
- **react-icons** (`react-icons/bs`) for Bootstrap icons
- **uuid** for generating per-attempt `Idempotency-Key` headers

## Pages & Routes

Defined in [`src/App.jsx`](./src/App.jsx) inside the shared [`Layout`](./src/components/layout/Layout.jsx):

| Path | Page | Description |
| --- | --- | --- |
| `/` | [`HomePage`](./src/pages/HomePage.jsx) | Landing page with hero banner, feature cards, and navigation CTAs |
| `/events` | [`EventsPage`](./src/pages/EventsPage.jsx) | Lists all tickets with search by event name and availability filter |
| `/events/:id` | [`TicketDetailPage`](./src/pages/TicketDetailPage.jsx) | Displays ticket details, buyer info if sold, and purchase confirmation modal |
| `/my-orders` | [`MyOrdersPage`](./src/pages/MyOrdersPage.jsx) | Shows order history for the currently selected user |
| `/purchase-success` | [`PurchaseSuccessPage`](./src/pages/PurchaseSuccessPage.jsx) | Order confirmation summary after checkout (redirects to `/events` if no state) |

## Project Structure

```text
src/
├── api/          # apiClient.js — axios instance (/api base URL) and error interceptor
├── assets/       # Static image/SVG assets
├── components/
│   ├── common/   # LoadingSpinner, ErrorAlert, EmptyState
│   ├── layout/   # Header (user picker), Footer, Layout
│   ├── orders/   # OrderRow for the My Orders table
│   └── tickets/  # TicketCard for the Events grid
├── context/      # UserContext.jsx — loads GET /api/users and tracks currentUser
├── hooks/        # useApi.js — GET helper returning { data, loading, error, refetch }
├── pages/        # Route-level page components
├── styles/       # custom.css imported in main.jsx
├── App.jsx       # BrowserRouter and route definitions
└── main.jsx      # ReactDOM root, Bootstrap/Toast CSS, and App mount
```

## Scripts

Run from `cloudticket-frontend/`:

| Command | Script | Purpose |
| --- | --- | --- |
| `npm ci` | — | Install dependencies from `package-lock.json` |
| `npm run dev` | `vite` | Start the dev server on `http://localhost:5173` |
| `npm run build` | `vite build` | Build the production bundle into `dist/` |
| `npm run lint` | `eslint .` | Run ESLint across `.js` and `.jsx` files |
| `npm run preview` | `vite preview` | Preview the `dist/` production build locally |

## API Integration

- **Dev proxy**: [`vite.config.js`](./vite.config.js) proxies `/api` requests on port `5173` to the ASP.NET Core API at `http://localhost:5121`.
- **HTTP client**: [`src/api/apiClient.js`](./src/api/apiClient.js) configures `axios` with `baseURL: '/api'` and logs `err.response?.data?.error` on failed requests.
- **Data fetching**: [`src/hooks/useApi.js`](./src/hooks/useApi.js) wraps `apiClient.get(url)` and returns `{ data, loading, error, refetch }`.
- **Error shape**: API error responses use `{ error: "..." }`, which `useApi` and page handlers read from `err.response?.data?.error`.
- **Idempotent checkout**: `POST /api/tickets/buy` in [`TicketDetailPage.jsx`](./src/pages/TicketDetailPage.jsx) generates a fresh `uuid` v4 `Idempotency-Key` header per purchase attempt.
- **User selection**: There is no authentication; [`UserContext.jsx`](./src/context/UserContext.jsx) fetches `GET /api/users` on load and [`Header.jsx`](./src/components/layout/Header.jsx) lets you switch the active user.

## Building for Production

The ASP.NET Core API serves the built SPA from `CloudTicketAzure/wwwroot/`. After running `npm run build`, copy the contents of `dist/` into `../CloudTicketAzure/wwwroot/`:

```bash
npm run build
cp -r dist/* ../CloudTicketAzure/wwwroot/
```
