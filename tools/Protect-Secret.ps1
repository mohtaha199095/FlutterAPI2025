<#
  Encrypt / decrypt values for appsettings*.json (AES-256-GCM, key in WebApplication2\SecretsKey.txt).

  .\tools\Protect-Secret.ps1                 # prompts for the value (hidden), prints ENC:v1:...
  .\tools\Protect-Secret.ps1 -Decrypt "ENC:v1:..."
  .\tools\Protect-Secret.ps1 -NewKey         # creates WebApplication2\SecretsKey.txt (once)
  .\tools\Protect-Secret.ps1 -Check          # confirms every ENC: value in appsettings decrypts

  On the server (no source needed), from the API folder:
    dotnet WebApplication2.dll secrets check
#>
param(
    [string]$Value,
    [switch]$Decrypt,
    [switch]$NewKey,
    [switch]$Check
)

$ErrorActionPreference = "Stop"
$apiRoot = Split-Path $PSScriptRoot -Parent
$projDir = Join-Path $apiRoot "WebApplication2"
$proj = Join-Path $projDir "WebApplication2.csproj"
$outDir = Join-Path $apiRoot "WebApplication2\bin\SecretsTool"

dotnet build $proj -c Debug -o $outDir --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed: $LASTEXITCODE" }
$dll = Join-Path $outDir "WebApplication2.dll"

Push-Location $projDir
try {
    if ($NewKey) {
        dotnet $dll secrets newkey (Join-Path $projDir "SecretsKey.txt")
        return
    }

    if ($Check) {
        foreach ($envName in @("Production", "Development")) {
            $env:ASPNETCORE_ENVIRONMENT = $envName
            dotnet $dll secrets check
        }
        Remove-Item Env:ASPNETCORE_ENVIRONMENT
        return
    }

    if (-not $Value) {
        if ($Decrypt) {
            $Value = Read-Host "Encrypted value"
        } else {
            $secure = Read-Host "Value to encrypt" -AsSecureString
            $Value = [System.Net.NetworkCredential]::new("", $secure).Password
        }
    }

    $command = if ($Decrypt) { "decrypt" } else { "encrypt" }
    $Value | dotnet $dll secrets $command
} finally {
    Pop-Location
}
