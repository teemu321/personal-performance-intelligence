#!/usr/bin/env bash
# Deploys the real MCP server (src/Mcp) to Azure Container Apps behind Entra ID sign-in.
# Safe to run again: existing resources, app registrations, secrets and redirect URIs are kept.
#
# Load your own values first (infra/settings.example.sh). The resource group and the Container Apps environment
# must exist: README.md shows how to create them once.
#
# First deployment, in this order:
#   1. infra/deploy-ppi.sh                    publishes the private image, creates the Entra apps and an app
#                                             without a public address (secrets need an existing app)
#   2. infra/set-secrets.sh                   you enter the Garmin key and the GitHub token
#   3. IMAGE_TAG=<tag> infra/deploy-ppi.sh    starts the real image and opens the address
# Later versions: infra/deploy-ppi.sh
#
# Needs: az (signed in as the one allowed user), gh (with write:packages), dotnet, curl, python3.
set -euo pipefail
cd "$(dirname "$0")/.."

SUBSCRIPTION=${AZURE_SUBSCRIPTION_ID:?Load infra/settings.sh first}
GROUP=${PPI_RESOURCE_GROUP:?Load infra/settings.sh first}
ENVIRONMENT=${PPI_ENVIRONMENT:?Load infra/settings.sh first}
APP=${PPI_APP:?Load infra/settings.sh first}
API_NAME=${PPI_API_NAME:?Load infra/settings.sh first}
CLIENT_NAME=${PPI_CLIENT_NAME:?Load infra/settings.sh first}
SCOPE=mcp.access
GITHUB_OWNER=${PPI_GITHUB_OWNER:?Load infra/settings.sh first}
PACKAGE=ppi-mcp
REPOSITORY=$GITHUB_OWNER/$PACKAGE
PLACEHOLDER=mcr.microsoft.com/k8se/quickstart:latest

stop() { echo "$1" >&2; exit 1; }

[[ "$(az account show --query id -o tsv)" == "$SUBSCRIPTION" ]] || stop "Wrong Azure subscription, stopping."

# --- Image ---
if [[ -z "${IMAGE_TAG:-}" ]]; then
  IMAGE_TAG=$(date -u +%Y%m%d%H%M%S)
  gh auth status 2>&1 | grep -q write:packages || stop "Run first: gh auth refresh -h github.com -s write:packages"

  # DebugType and PathMap keep local paths out of the files.
  BUILD=(src/Mcp -c Release --os linux --arch x64 -p:DebugType=none "-p:PathMap=$PWD=/src" --nologo -v quiet)
  OUTPUT=src/Mcp/bin/Release/net10.0/linux-x64/publish
  rm -rf "$OUTPUT"
  dotnet publish "${BUILD[@]}"
  UNEXPECTED=$(find "$OUTPUT" -type f ! -name '*.dll' ! -name Mcp ! -name Mcp.deps.json \
    ! -name Mcp.runtimeconfig.json ! -name Mcp.staticwebassets.endpoints.json)
  [[ -z "$UNEXPECTED" ]] || stop "Unexpected files, not publishing: $UNEXPECTED"
  if grep -q UseNetworkFramework "$OUTPUT/Mcp.runtimeconfig.json"; then stop "The macOS TLS option is in the Linux build."; fi

  echo "Publishing ghcr.io/$REPOSITORY:$IMAGE_TAG"
  # The credentials reach the .NET SDK through the environment only.
  DOTNET_CONTAINER_REGISTRY_UNAME=$GITHUB_OWNER DOTNET_CONTAINER_REGISTRY_PWORD=$(gh auth token) \
    dotnet publish "${BUILD[@]}" -t:PublishContainer \
    -p:ContainerRegistry=ghcr.io -p:ContainerRepository="$REPOSITORY" -p:ContainerImageTag="$IMAGE_TAG"
fi
IMAGE=ghcr.io/$REPOSITORY:$IMAGE_TAG
VISIBILITY=$(gh api "/users/$GITHUB_OWNER/packages/container/$PACKAGE" --jq .visibility)
[[ "$VISIBILITY" == private ]] || stop "The image must be private, but it is: $VISIBILITY"

# --- Entra ID ---
DOMAIN=$(az containerapp env show -g $GROUP -n $ENVIRONMENT --query properties.defaultDomain -o tsv)
RESOURCE=https://$APP.$DOMAIN/mcp

app_id() { az ad app list --filter "displayName eq '$1'" --query '[0].appId' -o tsv; }
ensure_app() {
  local id; id=$(app_id "$1")
  [[ -n "$id" ]] || id=$(az ad app create --display-name "$1" --sign-in-audience AzureADMyOrg --query appId -o tsv)
  az ad sp show --id "$id" -o none 2>/dev/null || az ad sp create --id "$id" -o none
  echo "$id"
}

API_ID=$(ensure_app $API_NAME)
SCOPE_ID=$(az ad app show --id "$API_ID" --query "api.oauth2PermissionScopes[?value=='$SCOPE'].id | [0]" -o tsv)
SCOPE_ID=${SCOPE_ID:-$(uuidgen | tr '[:upper:]' '[:lower:]')}

# Token version 2 must be set before the https identifier URI: Entra's URI policy exempts only v2 apps.
az rest --method PATCH --url "https://graph.microsoft.com/v1.0/applications(appId='$API_ID')" -o none --body "{
  \"api\": {
    \"requestedAccessTokenVersion\": 2,
    \"oauth2PermissionScopes\": [{
      \"id\": \"$SCOPE_ID\", \"value\": \"$SCOPE\", \"type\": \"User\", \"isEnabled\": true,
      \"adminConsentDisplayName\": \"Read PPI data\", \"adminConsentDescription\": \"Read PPI data\",
      \"userConsentDisplayName\": \"Read PPI data\", \"userConsentDescription\": \"Read PPI data\"
    }]
  }
}"
az ad app update --id "$API_ID" --identifier-uris "$RESOURCE"

CLIENT_ID=$(ensure_app $CLIENT_NAME)
# Redirect URIs are left alone here, so one added later survives a new run.
az rest --method PATCH --url "https://graph.microsoft.com/v1.0/applications(appId='$CLIENT_ID')" -o none --body "{
  \"isFallbackPublicClient\": true,
  \"requiredResourceAccess\": [{
    \"resourceAppId\": \"$API_ID\", \"resourceAccess\": [{ \"id\": \"$SCOPE_ID\", \"type\": \"Scope\" }]
  }]
}"

# --- Container app ---
SIZE=(--cpu 0.25 --memory 0.5Gi --min-replicas 0 --max-replicas 1)
if ! az containerapp show -g $GROUP -n $APP -o none 2>/dev/null; then
  # Microsoft's sample image, no ingress: only a place to store the secrets.
  az containerapp create -g $GROUP -n $APP --environment $ENVIRONMENT --image $PLACEHOLDER "${SIZE[@]}" -o none
fi

SECRETS=$(az containerapp secret list -g $GROUP -n $APP --query '[].name' -o tsv)
if ! { grep -qx garmin-api-key <<<"$SECRETS" && grep -qx ghcr-token <<<"$SECRETS"; }; then
  echo "The secrets are missing. Run:"
  echo "  infra/set-secrets.sh"
  echo "  IMAGE_TAG=$IMAGE_TAG infra/deploy-ppi.sh"
  exit 2
fi

# ASPNETCORE_FORWARDEDHEADERS_ENABLED: TLS ends at Azure's proxy, and the metadata URL must still say https.
az containerapp update -g $GROUP -n $APP --image "$IMAGE" "${SIZE[@]}" -o none --set-env-vars \
  ASPNETCORE_FORWARDEDHEADERS_ENABLED=true \
  TZ=Europe/Helsinki \
  "Auth__TenantId=$(az account show --query tenantId -o tsv)" \
  "Auth__ClientId=$API_ID" \
  "Auth__AllowedObjectId=$(az ad signed-in-user show --query id -o tsv)" \
  "Auth__Resource=$RESOURCE" \
  Garmin__ApiKey=secretref:garmin-api-key
az containerapp ingress enable -g $GROUP -n $APP --type external --target-port 8080 -o none

echo "Server URL:        $RESOURCE"
echo "ChatGPT client id: $CLIENT_ID"
