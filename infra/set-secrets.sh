#!/usr/bin/env bash
# Asks for the Garmin key and the GitHub token and stores them. Load infra/settings.sh and
# run infra/deploy-ppi.sh once before this.
#   Garmin key    -> Azure and the local dotnet user-secrets
#   GitHub token  -> Azure only; Azure pulls the private image with it
# The GitHub token must be a classic personal access token whose only scope is read:packages:
#   https://github.com/settings/tokens/new?scopes=read:packages&description=ppi-azure-pull
# Values are never printed, written to other files or passed as command line arguments (ps would show those).
# Run again to replace the values; both are asked every time.
set -euo pipefail
set +x
cd "$(dirname "$0")/.."

SUBSCRIPTION=${AZURE_SUBSCRIPTION_ID:?Load infra/settings.sh first}
GROUP=${PPI_RESOURCE_GROUP:?Load infra/settings.sh first}
APP=${PPI_APP:?Load infra/settings.sh first}
GITHUB_OWNER=${PPI_GITHUB_OWNER:?Load infra/settings.sh first}

stop() { echo "$1" >&2; exit 1; }

[[ "$(az account show --query id -o tsv)" == "$SUBSCRIPTION" ]] || stop "Wrong Azure subscription, stopping."
az containerapp show -g $GROUP -n $APP -o none 2>/dev/null || stop "$APP does not exist. Run infra/deploy-ppi.sh first."

read -rsp "Garmin API key (hidden): " GARMIN_KEY; echo
read -rsp "GitHub token, classic, read:packages only (hidden): " GITHUB_TOKEN; echo
[[ -n "$GARMIN_KEY" && "$GARMIN_KEY" != *[[:space:]\"\\]* ]] || stop "The Garmin key is empty or has unexpected characters. Nothing was changed."
[[ "$GITHUB_TOKEN" =~ ^ghp_[A-Za-z0-9]+$ ]] || stop "This is not a classic GitHub token (ghp_...). Nothing was changed."

# curl reads the header from standard input, so the token is not on the command line.
SCOPES=$(printf 'header = "Authorization: Bearer %s"\n' "$GITHUB_TOKEN" |
  curl -s -K - -o /dev/null -D - https://api.github.com/user | tr -d '\r' | sed -n 's/^x-oauth-scopes: *//Ip')
[[ "$SCOPES" == read:packages ]] || stop "GitHub rejected the token, or its scopes are not exactly read:packages (scopes: ${SCOPES:-none}). Nothing was changed."

URL="https://management.azure.com/subscriptions/$SUBSCRIPTION/resourceGroups/$GROUP/providers/Microsoft.App/containerApps/$APP?api-version=2025-01-01"
printf '{"properties":{"configuration":{"secrets":[{"name":"garmin-api-key","value":"%s"},{"name":"ghcr-token","value":"%s"}],"registries":[{"server":"ghcr.io","username":"%s","passwordSecretRef":"ghcr-token"}]}}}' \
  "$GARMIN_KEY" "$GITHUB_TOKEN" "$GITHUB_OWNER" |
  az rest --method PATCH --url "$URL" --body @- -o none
printf '{"Garmin:ApiKey":"%s"}' "$GARMIN_KEY" | dotnet user-secrets set --project src/Mcp >/dev/null
unset GARMIN_KEY GITHUB_TOKEN

STATE=
for _ in {1..30}; do
  STATE=$(az containerapp show -g $GROUP -n $APP --query properties.provisioningState -o tsv 2>/dev/null || true)
  [[ "$STATE" == Succeeded || "$STATE" == Failed ]] && break
  sleep 5
done
[[ "$STATE" == Succeeded ]] || stop "Azure did not finish the update (state: $STATE)."

# A running server reads a changed secret only after a restart.
REVISION=$(az containerapp revision list -g $GROUP -n $APP -o tsv \
  --query "[?properties.active && starts_with(properties.template.containers[0].image, 'ghcr.io/')].name | [0]")
if [[ -n "$REVISION" ]]; then az containerapp revision restart -g $GROUP -n $APP --revision "$REVISION" -o none; fi
echo "Saved. Secrets in Azure: $(az containerapp secret list -g $GROUP -n $APP --query '[].name' -o tsv | tr '\n' ' ')"
