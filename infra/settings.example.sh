# Copy to infra/settings.sh (gitignored), replace every <...> and load it before the other scripts:
#   source infra/settings.sh
export AZURE_SUBSCRIPTION_ID='<subscription-id>'
export AZURE_LOCATION='<region>'                       # for example swedencentral
export PPI_RESOURCE_GROUP='<resource-group>'
export PPI_ENVIRONMENT='<container-apps-environment>'
export PPI_APP='<container-app>'
export PPI_API_NAME='<entra-app-name-for-the-api>'
export PPI_CLIENT_NAME='<entra-app-name-for-the-client>'
export PPI_GITHUB_OWNER='<github-username>'            # lower case, owner of the private image
