# ADR-0007: Outbound Network Guard and Credential Encryption at Rest

## Status
Accepted (2026-12-17)

## Context
S3 endpoints and tracker URLs come from the user, so the server could be pointed at its own
internal network. Storage credentials were stored in plaintext, and a JWT stayed valid for seven
days whatever happened to the account.

## Decision
1. **One outbound policy.** `IOutboundUrlValidator` judges the resolved IP inside
   `SocketsHttpHandler.ConnectCallback`, so a DNS answer cannot change between check and connect.
   Redirects and HTTP proxies are off. S3 clients are built only by `GuardedS3Client`.
2. **Internal destinations are opt-in** through `Security:AllowedInternalHosts`.
3. **Credential columns are encrypted by EF value converters** with ASP.NET Core Data Protection.
   Values without the `enc:v1:` prefix are read as they are, and the API encrypts them after
   migrating.
4. **The key ring is a directory**, `Security:DataProtectionKeysPath`, shared by the API and all
   workers. A container without it refuses to start, because the default location dies with the
   container.
5. **`User.SecurityStamp`** travels in the JWT and is compared on every request.
6. **The Hangfire dashboard answers direct loopback requests only.** A request carrying a proxy
   header is refused, because the frontend proxy reaches the API over loopback for remote users.

## Consequences
- Backups need the key directory as well as the database.
- An outbound HTTP proxy configured through `HTTP_PROXY` is ignored by guarded clients.
- MonoTorrent's UDP tracker announces and peer connections are outside the guard.
