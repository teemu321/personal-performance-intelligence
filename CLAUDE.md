# Personal Performance Intelligence (PPI)

Personal single-user analytics backend on top of the official Garmin Connect Personal API, exposed to AI assistants (Claude, ChatGPT) through an MCP server. Code, identifiers, comments, commit messages and docs in the repo: English.

## Principles
- Modular monolith, .NET 10, no microservices, no unnecessary infrastructure.
- Live only: the MCP server calls the Garmin API when a question is asked. No database, no sync. FIT files only in get_activity_details: one activity on demand, parsed in memory. Parsed samples are cached in memory for 15 minutes.
- Analytics is pure code without I/O. Metrics are computed at read time.
- MCP tools are meaningful analytical tools, never raw JSON dumps. The server calculates, the assistant interprets.
- Do only what the task asks. No extra features, restructuring or speculative abstractions.
- Distinguish verified API behaviour (observed from real responses) from assumptions; record findings in docs/.
- Prefer positive conditions in code (avoid negated/inverted conditions where a positive form is clear).

## Garmin Personal API facts (verified by the probe 2026-12-27 unless marked; details in docs/probe-findings.md)
- Token: POST https://personal.connectapi.garmin.com/personalapitoken-service/personal-api/personal-api-key/token with header `Authorization: ApiKey <key>`. Response is the JWT as plain text (not JSON). Valid 24 h. No refresh token (documented by Garmin).
- Data host: https://personal.connectapi.garmin.com, header `Authorization: Bearer <token>`. GET only, pull only.
- The host accepts only TLS 1.3. On macOS .NET needs the `System.Net.Security.UseNetworkFramework` runtime option (see src/Cli/Cli.csproj).
- Range limits per call: steps/stress 28 days, sleep/body battery/hydration 31 days, daily summaries v2 365 days. HRV: 28 days works, no limit documented, longer ranges not tried.
- Rate limits exist but are unpublished: 480 requests at 1 request/s gave no 429. Throttle, back off, stop on 429.
- All response fields may be null or missing: models must be nullable.
- A date without data returns HTTP 200 with empty values or HTTP 204, not 404.
- Per-activity training load is available (`activityTrainingLoad`). Training Readiness, Training Status and acute/chronic load are not.
- Daily VO2max is available from the maxmet endpoint. Weight data has no body composition values.
- FIT files contain watch running power, running dynamics and training effect. VO2max and recovery time are not named Session fields.
- Terms: personal use only, the API key must never be shared. Never log or commit the key or token.

## Secrets and privacy
- API key only via `dotnet user-secrets` (Garmin:ApiKey) or env var GARMIN_PERSONAL_API_KEY.
- In Azure the key is a container app secret. The owner enters it with infra/set-secrets.sh; never run that script or read user-secrets.
- Never print the key or token, never write them to files. Never commit health data.
- Azure names, ids and the GitHub username only in infra/settings.sh (gitignored).
- probe-output/ and data/ are gitignored. Reports that leave the machine contain field names, types, counts and dates only: no personal values, no GPS coordinates.

## Structure
- src/Garmin.Api: HTTP client, token provider, throttle/retry.
- src/Mcp: MCP server (ModelContextProtocol C# SDK, official Garmin FIT SDK). Tools: list_activities, get_training_summary, get_activity, get_activity_details, get_heart_rate_zones.
- src/Cli: the probe. Saves raw responses and FIT files to probe-output/. All its output, also the generated findings, goes there. docs/probe-findings.md is maintained by hand, without personal metadata.
- tests/, infra/ (Azure scripts), docs/.

## Status and next steps
In use: the five tools above, hosted in Azure Container Apps with Entra ID OAuth sign-in for one user (since 2026-12-28, see docs/architecture.md). The phone is the main client.
Next, in this order: 1 get_recovery (sleep, HRV) · 2 running progress · 3 weight.
Not scheduled: key expiry watch.
