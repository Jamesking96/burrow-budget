<#
  Optional belt-and-braces: adds Windows Firewall rules that block ALL inbound and outbound
  network traffic for Burrow.exe. The app has no network code anyway; this makes it
  impossible at the OS level too.

  Run from an elevated (Administrator) PowerShell:
      powershell -ExecutionPolicy Bypass -File scripts\block-network.ps1 -ExePath "C:\path\to\Burrow.exe"
  Remove the rules again with:  -Remove
#>
param(
    [string]$ExePath = (Join-Path $PSScriptRoot "..\publish\Burrow.exe"),
    [switch]$Remove
)

$ErrorActionPreference = "Stop"
$names = "Burrow - block outbound", "Burrow - block inbound"

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Error "Please run this from an Administrator PowerShell."
}

foreach ($n in $names) { Get-NetFirewallRule -DisplayName $n -ErrorAction SilentlyContinue | Remove-NetFirewallRule }
if ($Remove) { Write-Host "Firewall rules removed."; return }

$full = (Resolve-Path $ExePath).Path
New-NetFirewallRule -DisplayName $names[0] -Direction Outbound -Program $full -Action Block -Profile Any | Out-Null
New-NetFirewallRule -DisplayName $names[1] -Direction Inbound  -Program $full -Action Block -Profile Any | Out-Null
Write-Host "Blocked all network traffic for $full"
