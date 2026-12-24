param([string]$Mutation = 'registry-windows-share')
$ErrorActionPreference = 'Continue'
$script = Join-Path $PSScriptRoot 'auto-init-mutations.ps1'
& powershell.exe -NoProfile -File $script -OnlyPublicationMutation $Mutation 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Windows PowerShell mutation check failed: $Mutation" }
