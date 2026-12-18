# Environment configuration

The API uses ASP.NET Core configuration: `appsettings.json`, `appsettings.{Environment}.json`, and process environment variables. It does **not** automatically read `.env` files. Never commit real environment files or credentials.

| Environment | Configuration | Database/access policy |
| --- | --- | --- |
| Development | `appsettings.Development.json` or `.env.development.example` copied to `.env.development` for Compose | Local disposable PostgreSQL or separate development project; synthetic data only |
| Staging | Copy `.env.staging.example` to an ignored file; set those values in the hosting secret store | Independent staging project, credentials and signing key |
| Production | Copy `.env.production.example` to an ignored file; set those values in the hosting secret store | Independent production project, least-privilege application user, restricted operator access |

Development Compose: `docker compose --env-file .env.development up -d postgres`. For the optional API container, use the same env file and `up -d --build api`. The development template uses Compose variables (`POSTGRES_*`, `JWT_KEY`); staging/production templates list actual API process variables. Do not use the development Compose stack as production infrastructure.

For local `dotnet run` and EF migrations, explicitly set `ConnectionStrings__Postgres` to the same database/password used by Compose. Copying a `.env` file alone does not configure the .NET process. The EF design-time factory accepts that variable; its fallback is the original local development database.

Staging and production must supply `ConnectionStrings__Postgres`, `Jwt__Key` (a unique cryptographically random secret of at least 32 bytes), and `ASPNETCORE_ENVIRONMENT`. Set `Cors__AllowedOrigins__0`, `Cors__AllowedOrigins__1`, etc. to exact admin-site origins. The Staging environment configuration allows `https://campusupdatesuperadmintest.netlify.app`, `http://localhost:5173`, and `http://localhost:5174`; keep these staging origins out of production configuration. For Vercel, set `ASPNETCORE_ENVIRONMENT=Staging` on the staging project and set the `Cors__AllowedOrigins__0` through `Cors__AllowedOrigins__2` variables to those three origins so deployment environment variables do not override the staging defaults. Media storage uses Backblaze B2's S3-compatible API and requires `B2__Endpoint`, `B2__Region`, `B2__BucketName`, `B2__KeyId`, and `B2__ApplicationKey`. Create each bucket as **private**; downloads use authorized short-lived signed URLs. Use separate buckets and application keys for development, staging, and production; keep the key ID and application key in the hosting secret store. Base configuration has no usable database, signing-key, or B2 credential default. Replace every template placeholder before deployment.

For email, set `Email__ApiKey`, `Email__From`, and `Email__PasswordResetUrl` in the hosting secret store. `Email__PasswordResetUrl` must be the frontend password setup/reset page; Lead School Admin setup links expire after 15 minutes, while delegated administrator invitation links expire after 24 hours. Each link is single-use. For push notifications, set `Fcm__ServiceAccountJson` to the Firebase service account JSON as a hosting secret. Set `CRON_SECRET` to a long random value so scheduled notification retry requests can authenticate. Push delivery stays disabled when Firebase credentials are empty; notification inbox records still persist.

Apply migrations explicitly before starting the API:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef database update --project src/CampusUpdate.Infrastructure --startup-project src/CampusUpdate.Api
```

For the first production Cloud Run deployment, put the production runtime variables in an ignored local env file and set the GitHub repository secret `CLOUDRUN_PRODUCTION_ENV` from that file. The manual **Deploy production to Google Cloud Run** workflow builds from `main` in Google Cloud. It checks the production Neon connection, production B2 bucket, and B2 application key before deploying. The reusable **Apply database migrations** workflow runs pending EF Core migrations before staging or production deployment and can also be dispatched manually from `develop` or `main`. It reads production's database connection from `CLOUDRUN_PRODUCTION_ENV`. For staging it uses the `STAGING_DATABASE_CONNECTION_STRING` repository secret when set, or the existing Cloud Run service connection value. If that value is a secret reference, configure `STAGING_DATABASE_CONNECTION_STRING`. Keep the production database connection distinct from staging even if other settings are shared.

## Initial administrator

After applying migrations, an operator supplies `Bootstrap__Email`, `Bootstrap__Password` (at least 12 characters), `Bootstrap__SchoolName`, `Bootstrap__SchoolSlug`, and `Bootstrap__SchoolState` as process secrets. Then run:

```powershell
dotnet run --no-launch-profile --project src/CampusUpdate.Api -- --bootstrap-admin
```

This creates the first super administrator and institution (or uses an active matching slug), hashes the password, and writes an audit record atomically. It refuses to run if any super administrator exists. Remove bootstrap variables afterwards. No public signup can create administrators. Later school administrators are provisioned through the super-admin endpoints.

## Development fixtures

Set `ASPNETCORE_ENVIRONMENT=Development`, `ConnectionStrings__Postgres`, and `Seed__Password` (a local-only password of at least 12 characters), then run:

```powershell
dotnet run --no-launch-profile --project src/CampusUpdate.Api -- --seed-development
```

The command applies migrations and creates one synthetic FOCIT demo hierarchy, 100?400 levels, four users, published news/urgent announcement/event/sponsored fixtures and calendar metadata in one transaction. Re-running skips an existing `focit-demo` institution. It refuses non-Development environments. Accounts are `superadmin@campus-update.test`, `admin@campus-update.test`, `student@campus-update.test` and `staff@campus-update.test`, using the supplied password. The school data is a placeholder, not a verified FOCIT structure; the calendar image is served by a Development-only mock endpoint. Real calendar uploads use the configured private B2 bucket.

## External setup still required

- Provision independent development, staging and production database projects; verify migrations and backups for each.
- Choose an available API/database region together after measuring latency from Nigeria. No region is provisioned or latency claim made by this commit.
- Give developers development access, limit staging writers, and restrict production credentials/migrations to authorized operators. Record actual invitations/roles in the provider dashboard.
- Configure hosting secrets and allowed origins; verify HTTPS/proxy handling on the chosen host before release.

Do not mark these provider-side checklist items complete based on templates alone.
