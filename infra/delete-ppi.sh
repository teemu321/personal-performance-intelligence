#!/usr/bin/env bash
# Deletes the real server from Azure and Entra ID: the container app with its secrets and both app registrations.
# The environment and the resource group are deleted only when nothing else is left in them.
# By hand afterwards: the image and the GitHub token (the script prints the addresses).
# Load infra/settings.sh first.
set -euo pipefail

SUBSCRIPTION=${AZURE_SUBSCRIPTION_ID:?Load infra/settings.sh first}
GITHUB_OWNER=${PPI_GITHUB_OWNER:?Load infra/settings.sh first}
API_NAME=${PPI_API_NAME:?Load infra/settings.sh first}
CLIENT_NAME=${PPI_CLIENT_NAME:?Load infra/settings.sh first}
GROUP=${PPI_RESOURCE_GROUP:?Load infra/settings.sh first}
ENVIRONMENT=${PPI_ENVIRONMENT:?Load infra/settings.sh first}
APP=${PPI_APP:?Load infra/settings.sh first}

[[ "$(az account show --query id -o tsv)" == "$SUBSCRIPTION" ]] || { echo "Wrong Azure subscription, stopping." >&2; exit 1; }

echo "This deletes: container app $APP, app registrations $API_NAME and $CLIENT_NAME."
echo "If only $ENVIRONMENT is left in $GROUP after that, $GROUP is deleted too."
read -r -p "Type $APP to continue: " ANSWER
[[ "$ANSWER" == "$APP" ]] || { echo "Nothing deleted."; exit 1; }

for NAME in "$CLIENT_NAME" "$API_NAME"; do
  for ID in $(az ad app list --filter "displayName eq '$NAME'" --query '[].appId' -o tsv); do
    az ad app delete --id "$ID"
    echo "Deleted $NAME"
  done
done
if [[ "$(az group exists -n $GROUP)" == true ]]; then
  if az containerapp show -g $GROUP -n $APP -o none 2>/dev/null; then
    az containerapp delete -g $GROUP -n $APP --yes -o none
    echo "Deleted $APP"
  fi
  OTHERS=$(az resource list -g $GROUP --query "[?name!='$ENVIRONMENT' && name!='$APP'].name" -o tsv)
  if [[ -z "$OTHERS" ]]; then
    az group delete -n $GROUP --yes
    echo "Deleted $GROUP"
  else
    echo "Kept $GROUP, it still contains: $OTHERS"
  fi
fi
echo "Delete by hand: https://github.com/users/$GITHUB_OWNER/packages/container/ppi-mcp/settings and https://github.com/settings/tokens"
