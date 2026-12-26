/*
 * CloudTicket — Grant Azure SQL permissions to the Web App managed identity
 *
 * When to run:
 *   Run this script once after the initial Bicep deployment, connected to the
 *   application database (for example `sqldb-cloudticket`, NOT `master`) as the
 *   Microsoft Entra ID SQL administrator (`sqlAdminGroupName`).
 *
 * Network access:
 *   Because the SQL Server is provisioned with `publicNetworkAccess = 'Disabled'`
 *   and reachable via a Private Endpoint in `snet-pe`, execute this from inside
 *   the VNet (for example, a jump host/Bastion, VNet-integrated Cloud Shell, or
 *   an approved temporary private path).
 *
 * Placeholders to replace before running:
 *   <webAppName>  The `webAppName` output from the Bicep deployment
 *                 (e.g. `app-cloudticket-xxxxxxxxxxxxx`). The system-assigned
 *                 managed identity display name matches the Web App name.
 *
 * Notes:
 *   - `db_ddladmin` is required because the API applies EF Core migrations on
 *     startup (`Database__MigrateOnStartup=true`).
 *   - The Function App does not access Azure SQL and requires no database user.
 */

IF NOT EXISTS (
    SELECT 1
    FROM sys.database_principals
    WHERE name = N'<webAppName>'
)
BEGIN
    CREATE USER [<webAppName>] FROM EXTERNAL PROVIDER;
END;
GO

ALTER ROLE db_datareader ADD MEMBER [<webAppName>];
ALTER ROLE db_datawriter ADD MEMBER [<webAppName>];
ALTER ROLE db_ddladmin ADD MEMBER [<webAppName>];
GO
