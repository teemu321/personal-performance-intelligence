# Personal Performance Intelligence (PPI)

An MCP server that lets an AI assistant answer questions about my own Garmin training data. It reads the Garmin Connect Personal API live, does the calculations itself, and returns finished figures for the assistant to interpret.

It runs in Azure, and I use it from ChatGPT on my phone.

This is a personal, single-user project. It is not affiliated with, endorsed by or supported by Garmin.

If you want to use the code yourself:

- You need your own Garmin Connect Personal API key. Never share it.
- Use of the API must be personal and non-commercial.
- Your training and heart rate data goes to the AI service you connect. Check how that service handles it.

## The problem

I used to send screenshots of my runs to ChatGPT and ask what it thought. The assistant could use only what was visible in the picture.

## Example

All figures below are **synthetic**. They show the kind of question the tools are built for and are not from a real run.

> **Question:** Why was my latest run slower than usual?
>
> **Answer:** The run was 8.00 km in 52:00, on average 6:30 min/km. That is 18 s/km slower than the median of your five previous similar runs (6:12 min/km). The average includes three walking breaks, 6:00 in total. Without them you ran 7.50 km at 6:08 min/km. The earlier runs may also include walking, so the two paces are not directly comparable.

The assistant did not calculate these figures. The comparison comes from `get_activity`, and the split between running and walking from `get_activity_details`:

```json
{
  "totalsByType": {
    "run":  { "segments": 4, "durationHms": "0:46:00", "distanceKm": 7.5, "averagePace": "6:08 min/km", "averageHeartRateBpm": 149 },
    "walk": { "segments": 3, "durationHms": "0:06:00", "distanceKm": 0.5, "averagePace": "12:00 min/km", "averageHeartRateBpm": 128 },
    "runningWithoutWalking": { "segments": 4, "durationHms": "0:46:00", "distanceKm": 7.5, "averagePace": "6:08 min/km", "averageHeartRateBpm": 149 }
  }
}
```

(Synthetic, and shortened: the full result also has segments, kilometre splits, pauses, a curve and notes.)

## Architecture

![Architecture diagram. The AI assistant, ChatGPT on a phone or in a browser, signs in with Microsoft Entra ID and gets an access token. It sends a tool call with the token over MCP to a .NET 10 server in Azure Container Apps. The server validates the token, allows one user and runs one of five tools: list_activities, get_training_summary, get_activity, get_activity_details or get_heart_rate_zones. The tools use a calculation module and a Garmin client. The client reads the Garmin API key from the secrets and requests JSON and FIT files from the Garmin Connect Personal API, which gets its data from a Garmin watch. Finished figures go back to the assistant as JSON. The server is deployed by script from a private container image on GitHub.](docs/ppi-architecture.svg)

The sign-in happens when the connector is set up, not for every question.

| Path | Content |
|---|---|
| [src/Mcp](src/Mcp) | MCP server: tools, calculations, FIT reading, sign-in |
| [src/Garmin.Api](src/Garmin.Api) | HTTP client, token exchange, throttle and retry |
| [src/Cli](src/Cli) | Probe that checked how the API really behaves |
| [tests](tests) | Automated tests |
| [infra](infra) | Deployment scripts for Azure and Entra ID |
| [docs](docs) | [Architecture](docs/architecture.md) and [probe findings](docs/probe-findings.md) |

Built with .NET 10, the ModelContextProtocol C# SDK and Garmin's FIT SDK.

## Tools

All tools are read-only.

| Tool | Returns |
|---|---|
| `list_activities` | Activities, newest first, filtered by date and type: distance, duration, pace, heart rate, training load |
| `get_training_summary` | Totals of a period, per activity type and per week, with time in heart rate zones. Incomplete weeks are marked |
| `get_activity` | One activity with zones and training effect, compared with the median of up to five earlier similar activities |
| `get_activity_details` | What happened during one activity: run, walk and fast segments, kilometre splits, pauses and a curve. Can zoom into a time range |
| `get_heart_rate_zones` | Current heart rate zone limits per sport |

## Design decisions

**The server calculates, the model interprets.** Given a list of activities, the model gave three different totals for the same month. `get_training_summary` now does the sums, and the tool descriptions tell the model not to add up results itself.

**Median instead of mean.** One outlier run distorted the comparison with earlier runs. With at most five runs to compare with, a single unusual one moves a mean a lot and a median little.

**Dates and `fetchedAt` in the responses.** The model once answered from memory instead of calling the tool. Every response now says when its data was fetched, activities carry their local start time, and the tool descriptions ask for a new call each time. This makes an old answer easier to notice; it cannot force the model to call the tool.

**Segments from second-by-second data.** The average pace of a run hid its walking breaks. The server reads the original FIT file, where most samples are one second apart, and detects running, walking and fast parts from cadence and speed.

**No database.** Data is fetched when a question is asked, so there is no sync to maintain and no stored copy of health data to protect. The cost is that every question depends on Garmin's API, and long periods take several requests at one request per second.

## Security and privacy

- **Sign-in:** the hosted server validates Entra ID access tokens (signature, issuer, audience, lifetime, scope) and accepts one user, identified by object id.
- **Fails closed:** without sign-in settings the server listens on localhost only. With incomplete settings it does not start.
- **Secrets:** the Garmin API key is in .NET user-secrets or an environment variable locally, and in a container app secret in Azure. It is not in the repository.
- **Logs:** log filters keep tokens, the key and activity data out of the logs, and a test checks this.
- **Location:** coordinates are not read from Garmin's responses or FIT files. Garmin's place name is removed from activity names. A place typed into a name by hand is not recognised.
- **Storage:** the server writes no activity data to disk. At most five parsed activities stay in memory, for 15 minutes each.
- **What leaves the server:** tool results go to the AI assistant, so the AI service you connect receives the training and heart rate data in them.

The probe in `src/Cli` is different: it saves raw API responses and FIT files to `probe-output/`, which is excluded from git. All its reports go there too.

## Testing

```bash
dotnet test Ppi.sln
```

The tests use invented data only and need no Garmin account or network access to Garmin. They cover:

- calculations, period totals, incomplete weeks and paging
- segment detection with noise, pauses, sensor dropouts and distance jumps
- FIT reading, with files generated in the test
- access control: wrong user, scope, audience, issuer, signature or expired token
- that logs contain no secrets and that output contains no positions
- that the probe writes only to `probe-output/`

Not covered by automated tests: Garmin's live API, the retry and throttle logic, the probe's analysis and the deployment scripts. There is no CI pipeline.

## Running locally

You need the .NET 10 SDK and your own Garmin Connect Personal API key. The project is developed on macOS, and the deployed container runs on Linux.

```bash
read -rs GARMIN_PERSONAL_API_KEY && export GARMIN_PERSONAL_API_KEY   # paste the key, then press Enter
dotnet run --project src/Mcp
```

The server listens on `http://localhost:5100/mcp` (streamable HTTP, no sign-in, reachable from the same computer only). For example, with Claude Code:

```bash
claude mcp add --transport http garmin http://localhost:5100/mcp
```

## Deploying to Azure

The scripts in [infra](infra) deploy the server to Azure Container Apps behind Entra ID sign-in. They need the Azure CLI, the GitHub CLI with the `write:packages` scope, the .NET 10 SDK, curl and Python 3. Resources in Azure can cost money.

**The parameterised scripts and the commands below have not yet been run against Azure.** They are adapted from the scripts that deployed my own server, where the names were fixed.

Your own names and ids go in a file that git ignores. Copy the example, replace every placeholder and load it:

```bash
cp infra/settings.example.sh infra/settings.sh
source infra/settings.sh
```

Create the resource group and the Container Apps environment once:

```bash
az login
az account set --subscription "$AZURE_SUBSCRIPTION_ID"
az provider register -n Microsoft.App --wait
az group create -n "$PPI_RESOURCE_GROUP" -l "$AZURE_LOCATION"
az containerapp env create -g "$PPI_RESOURCE_GROUP" -n "$PPI_ENVIRONMENT" -l "$AZURE_LOCATION" --logs-destination none
```

Then deploy:

```bash
infra/deploy-ppi.sh                    # publishes the private image, creates the Entra apps, prints the image tag
infra/set-secrets.sh                   # asks for the Garmin key and a GitHub token that can only read packages
IMAGE_TAG=<tag> infra/deploy-ppi.sh    # starts the server and prints its address and the client id
```

The AI client's redirect URI must be added by hand to the Entra app named in `PPI_CLIENT_NAME`. The signed-in Azure user becomes the only allowed user. `infra/delete-ppi.sh` removes the app and its registrations.

## Limitations

- One user and one Garmin account.
- Garmin's Personal API does not offer Training Readiness, Training Status or acute and chronic load.
- Segments are calculated for runs only. Their boundaries can be off by a few seconds, and they have been checked only against my own runs.
- Running power is the watch's estimate, not a measurement.
- A period summary covers at most 1,485 activities. If there are more, the response says so.
- The time zone that decides which day and week is current is fixed to Europe/Helsinki.
- Garmin does not publish its rate limits. The server sends at most one request per second and does not retry after HTTP 429.
- The assistant can still misread correct figures.

## Roadmap

1. `get_recovery`: sleep, HRV and related recovery data
2. Running progress over time
3. Weight

None of these exist yet.

## How it was built

I planned this with Claude and built it with Claude Code. I set the requirements, chose between the options, and checked the results against Garmin Connect and my own runs. The instructions Claude Code worked under are in [CLAUDE.md](CLAUDE.md).

## Licence

[MIT](LICENSE). It covers the code in this repository, not Garmin's API, data or FIT SDK, which have their own terms. The FIT SDK is not included; it is downloaded from NuGet when you build.

Garmin and Garmin Connect are trademarks of Garmin Ltd. or its subsidiaries.
