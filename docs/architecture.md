# Architecture

One .NET 10 solution, a modular monolith. The MCP server calls the Garmin Connect Personal API when a question is asked. There is no database and no sync.

## Modules
- src/Garmin.Api: HTTP client, token provider, throttle and retry, unpacking of the original activity file. Shared by the server and the probe.
- src/Mcp: the MCP server. GarminTools (the five tools), GarminData (typed Garmin calls), the builders and Calculations (pure code without I/O), FitActivityReader, SegmentDetector and Timeline (one activity from its FIT file), ActivityCache, EntraAccess (sign-in).
- src/Cli: the probe that verified how the API behaves. Unlike the server, it saves files: raw responses, FIT files and reports, all in the gitignored probe-output/.

## Tools
| Tool | Garmin data |
|---|---|
| list_activities | activity search |
| get_training_summary | activity search, all pages of the period |
| get_activity | activity details, plus activity search for zone times, VO2max and the comparison |
| get_activity_details | activity details and the original FIT file |
| get_heart_rate_zones | heart rate zones |

## Garmin API
- The token provider caches the 24 h token in memory and renews it 1 h before it expires, or once after a 401.
- At most one request per second. Exponential backoff with jitter on 5xx and network errors; the server makes at most 2 attempts of 20 s each, because somebody is waiting for the answer. HTTP 429 is never retried.
- HTTP 204, or HTTP 200 with empty values, means no data.
- Activity search paging: start + limit=99. Yearly sums matched the sum of the full period (verified 2026-12-28). A period stops at 1485 activities and the result says so.
- Garmin's per-activity training load (activityTrainingLoad) is shown as is.

## Calculations
- Sums are calculated by the server (get_training_summary), never by the assistant: ChatGPT gave three different totals for the same list_activities result.
- get_activity compares with the median of up to 5 earlier activities of the same type, distance within 20 %, at most 180 days before. A median, because one outlier distorted the mean.
- Every result has fetchedAt. In get_activity_details it is the time of the download, which can be up to 15 minutes old.
- Activities belong to the day of their local start time, as in Garmin's date filter. Europe/Helsinki decides which week is still running.
- Garmin's running power is a watch estimate, so comparing pace with power is partly circular.

## FIT files
- get_activity_details downloads the original file of one activity on demand and calculates segments, totals by segment type, kilometre splits and a curve of at most 200 points. Files are parsed in memory. Parsed samples stay in memory for 15 minutes, at most 5 activities. Position fields are never read.
- Samples (verified 2026-12-28 with real runs): mostly one per second; the timer start and stop events give the pauses; cadence counts one leg; timestamps are whole seconds, so timer time can differ by 1 s from Garmin's.
- The cumulative distance can freeze and jump for about 10 s, while the recorded speed (enhanced_speed) stays smooth. So changes of speed are detected from the recorded speed, and average pace is always time divided by distance.
- Segments are calculated for runs only. Cadence decides what is walking; without cadence, speed does. Fast is relative to the typical pace of the same run.

## Hosting (decided 2026-12-28)
- Azure Container Apps, consumption plan, 0-1 replicas, no Log Analytics. Names and ids come from environment variables (infra/settings.example.sh). Commands: infra/deploy-ppi.sh, infra/set-secrets.sh, infra/delete-ppi.sh.
- infra/deploy-ppi.sh expects the resource group and the Container Apps environment to exist. They are created once by hand, see README.md.
- The server validates Entra v2 tokens itself and allows one user by object id. Protected resource metadata points to Entra's OAuth 2.1 profile (oauth21/2026-08), because the v2.0 metadata does not advertise S256, which ChatGPT requires.
- Fail closed: without the Auth settings the server listens on localhost only; with partial settings it does not start.
- The image is private in the GitHub container registry. Azure pulls it with a classic GitHub token (read:packages only); when that token expires, new replicas cannot start.

## Next
1. get_recovery (sleep, HRV)
2. Running progress
3. Weight. The API returned weight entries but no body composition values.

What the probe found is in [probe-findings.md](probe-findings.md).
