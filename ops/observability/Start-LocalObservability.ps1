[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$directory = Split-Path -Parent $MyInvocation.MyCommand.Path
docker compose --project-directory $directory -f (Join-Path $directory 'docker-compose.yml') up -d
Write-Output 'Grafana Loki is available at http://localhost:3100.'
