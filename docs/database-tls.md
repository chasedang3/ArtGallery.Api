# PostgreSQL TLS configuration

The API and provisioning CLI share the same Npgsql connection builder. Configure the normal `ConnectionStrings:DefaultConnection` value with the database endpoint and `SSL Mode=VerifyFull`, then supply the Supabase CA file path separately as `Database:RootCertificate`.

The shared builder requires `Database:RootCertificate`, requires `VerifyFull`, and rejects `Trust Server Certificate=true`. It applies the configured CA path to both the API's `AppDbContext` and the provisioning connection. The certificate file itself must be installed or mounted on the machine/container; do not commit it or put its machine-specific absolute path in source-controlled settings.

## Local development

With the official certificate at `%USERPROFILE%\.postgresql\prod-ca-2021.crt`, configure the non-secret path in User Secrets:

```powershell
dotnet user-secrets set "Database:RootCertificate" "$env:USERPROFILE\.postgresql\prod-ca-2021.crt" --project ArtGallery.Api\ArtGallery.Api.csproj
```

Keep the connection string in User Secrets as well. Do not print it when inspecting configuration.
For provisioning, also set `Provisioning:AllowedDatabaseHost` to the exact approved hostname, without a scheme or port.

## Production deployment

With `ASPNETCORE_ENVIRONMENT=Production`, supply these process environment variables (or their equivalent through the hosting platform's secret/configuration manager):

- `ConnectionStrings__DefaultConnection`: the full Npgsql connection string from the deployment secret manager. It must specify the approved host, `Port=5432`, `Database=artgallery`, and `SSL Mode=VerifyFull`. Do not enable `Trust Server Certificate`.
- `Database__RootCertificate`: the absolute path to the official Supabase Root CA certificate mounted into the application process. Install/mount the certificate separately; do not commit it or put it in source-controlled settings.
- `Provisioning__AllowedDatabaseHost`: the exact approved database hostname, with no scheme or port. The provisioning guard compares it to the connection host.

`ConnectionStrings__DefaultConnection` is the process-level source for the Npgsql connection string. If diagnostics report `TrustServerCertificate=true`, correct that variable in the external secret/configuration source that supplies it; the application rejects `true` and does not silently overwrite it. Remove the `Trust Server Certificate` keyword or set it to `false` exactly once. Do not put a `Root Certificate` keyword in the connection string; provide the CA path only through `Database__RootCertificate`.

`Program.cs` clears the default configuration sources, loads `appsettings.json` and `appsettings.Production.json`, adds User Secrets only when the environment is Development, and then adds environment variables at highest priority. Production therefore does not fall back to Development User Secrets. At Production startup, the shared `DatabaseConnectionConfiguration` builder validates database/TLS configuration immediately; missing connection string, missing/unavailable Root CA file, SSL modes other than VerifyFull, or `Trust Server Certificate=true` fail startup. The same builder remains the single source for the `AppDbContext` Npgsql settings. Provisioning also stops before database session startup if the approved hostname is missing or does not match.

The official CA must be readable by the process at the configured path. For a container, mount the certificate read-only and set `Database__RootCertificate` to its in-container path. For local work, use the already-installed approved CA file and do not copy it into the repository.

### One-time local Production preflight environment

Run the following PowerShell example from the `ArtGallery.Api` project directory. It sets process-level values only, reads the complete connection string without echoing it, checks that the CA file exists, and restores prior environment values afterward. It then invokes the dedicated read-only `preflight-initial-accounts` command. The command validates Production configuration and TLS, opens the configured database connection, checks database identity, and reads only the two intended account statuses and Admin role status. It never provisions users or roles.

```powershell
$names = @(
	'ASPNETCORE_ENVIRONMENT',
	'DOTNET_ENVIRONMENT',
	'ConnectionStrings__DefaultConnection',
	'Database__RootCertificate',
	'Provisioning__AllowedDatabaseHost'
)
$previous = @{}
foreach ($name in $names) {
	$previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}

$connectionStringSecure = Read-Host 'Enter the corrected approved Npgsql connection string (Trust Server Certificate=false or omitted; no inline Root Certificate)' -AsSecureString
$connectionStringPointer = [IntPtr]::Zero
try {
	$connectionStringPointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($connectionStringSecure)
	$env:ASPNETCORE_ENVIRONMENT = 'Production'
	$env:DOTNET_ENVIRONMENT = 'Production'
	$env:ConnectionStrings__DefaultConnection = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($connectionStringPointer)

	$rootCertificatePath = Join-Path $env:USERPROFILE '.postgresql\prod-ca-2021.crt'
	if (-not (Test-Path -LiteralPath $rootCertificatePath -PathType Leaf)) {
		throw 'The approved Root CA file is not available at the configured local path.'
	}

	$env:Database__RootCertificate = (Resolve-Path -LiteralPath $rootCertificatePath).Path
	$env:Provisioning__AllowedDatabaseHost = 'aws-1-ap-northeast-1.pooler.supabase.com'

	dotnet run --project .\ArtGallery.Api.csproj --configuration Release -- preflight-initial-accounts
}
finally {
	if ($connectionStringPointer -ne [IntPtr]::Zero) {
		[Runtime.InteropServices.Marshal]::ZeroFreeBSTR($connectionStringPointer)
	}
	$connectionStringSecure.Dispose()

	foreach ($name in $names) {
		if ($null -eq $previous[$name]) {
			Remove-Item -Path "Env:$name" -ErrorAction SilentlyContinue
		}
		else {
			[Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process')
		}
	}
}
```

The connection string is temporarily present in the PowerShell process environment so child processes can consume it; do not dump environment variables or enable command/environment tracing, and close the PowerShell process after the preflight. Validate configuration by reporting only whether each required setting is present, whether the CA file exists and matches the approved fingerprint, and the non-secret endpoint/TLS fields. Never print the connection string, username, password, or other credentials.

## Read-only post-provisioning verification

After provisioning has been separately authorized and completed, run the dedicated verifier from the project directory with the same Production process-level settings described above:

```powershell
dotnet run --project .\ArtGallery.Api.csproj --configuration Release -- verify-initial-accounts
```

`verify-initial-accounts` does not provision accounts or roles, start a transaction, run migrations, or save changes. It validates the Production environment, process configuration source, approved host/port/database, VerifyFull TLS policy, and approved currently valid Root CA before opening the database. It then verifies the connected endpoint and performs read-only queries for exact counts of the intended Admin account, Customer account, and Admin role, followed by their Admin membership state. `OVERALL|PASS` is emitted only when every required check succeeds. A failure is reported without printing credentials, account identifiers, or password hashes.
