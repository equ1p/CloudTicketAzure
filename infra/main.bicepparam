using './main.bicep'

param namePrefix = 'cloudticket'
param sqlAdminGroupName = '<entra-sql-admin-group-name>'
param sqlAdminGroupObjectId = '<object-id>'
param sqlAdminPrincipalType = 'Group'
param sqlSkuName = 'S0'
param alertEmail = ''
