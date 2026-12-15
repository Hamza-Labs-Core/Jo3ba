<#
.SYNOPSIS
    Deploys the Make-It-Offline Dashboard Studio dashboard to Splunk through its REST API.

.DESCRIPTION
    Posts makeitoffline_dashboard.json as the "makeitoffline_monitoring" view. The REST API is on Splunk's
    management port (8089 by default), not the HTTP Event Collector port (8088) the app sends events to.
    Nothing about your server is built in: give its address, and enter the user name and password when asked.

.PARAMETER SplunkUrl
    Address of Splunk's management API, for example https://splunk.example.com:8089

.PARAMETER Credential
    A Splunk user allowed to create dashboards. Asked for when not given.

.PARAMETER DashboardPath
    The dashboard definition. Defaults to makeitoffline_dashboard.json next to this script.

.PARAMETER SkipCertificateCheck
    Accept the server's certificate without checking it. Only for a test server with a self-signed certificate.

.EXAMPLE
    .\deploy_dashboard.ps1 -SplunkUrl https://splunk.example.com:8089
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^https?://')]
    [string]$SplunkUrl,

    [Parameter(Mandatory = $true)]
    [System.Management.Automation.PSCredential]
    [System.Management.Automation.Credential()]
    $Credential,

    [string]$DashboardPath = (Join-Path $PSScriptRoot 'makeitoffline_dashboard.json'),

    [switch]$SkipCertificateCheck
)

$ErrorActionPreference = 'Stop'
$SplunkUrl = $SplunkUrl.TrimEnd('/')
$dashboardJson = Get-Content -LiteralPath $DashboardPath -Raw

$body = @{
    "name"      = "makeitoffline_monitoring"
    "eai:type"  = "dashboards"
    "eai:data"  = $dashboardJson
}

$request = @{
    Uri         = "$SplunkUrl/servicesNS/$($Credential.UserName)/search/data/ui/views"
    Method      = 'Post'
    Credential  = $Credential
    Body        = $body
    ContentType = 'application/x-www-form-urlencoded'
}

if ($SkipCertificateCheck) {
    if ($PSVersionTable.PSVersion.Major -ge 6) {
        $request.SkipCertificateCheck = $true
    }
    else {
        Add-Type @"
            using System.Net;
            using System.Security.Cryptography.X509Certificates;
            public class TrustAllCertsPolicy : ICertificatePolicy {
                public bool CheckValidationResult(
                    ServicePoint srvPoint, X509Certificate certificate,
                    WebRequest request, int certificateProblem) {
                    return true;
                }
            }
"@
        [System.Net.ServicePointManager]::CertificatePolicy = New-Object TrustAllCertsPolicy
    }
}
[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12

try {
    Invoke-RestMethod @request | Out-Null
    Write-Host "Dashboard deployed." -ForegroundColor Green
    Write-Host "Open it in Splunk Web under Dashboards: makeitoffline_monitoring"
}
catch {
    Write-Host "Error deploying dashboard: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
