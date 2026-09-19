param(
    # Optional WinRAR archive next to the folder (publish\api\api.rar).
    [switch]$NoRar
)

$ErrorActionPreference = "Stop"
$apiRoot = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $apiRoot "WebApplication2\WebApplication2.csproj"
$stage = Join-Path $apiRoot "WebApplication2\bin\Release\net8.0\publish"
$dest = Join-Path $apiRoot "publish\api"

if (-not (Test-Path -LiteralPath $proj)) {
    throw "API project not found: $proj"
}

# Preserve server-oriented files that publish may wipe/overwrite
$preserve = @{}
foreach ($name in @("web.config", "DEPLOY-API.txt", "FIX-500.txt", "SqlCon.txt", "SqlCon.txt.LOCAL-DEV-DO-NOT-USE")) {
    $p = Join-Path $dest $name
    if (Test-Path -LiteralPath $p) {
        $preserve[$name] = Get-Content -LiteralPath $p -Raw
    }
}

Write-Host "Publishing API (framework-dependent, net8.0)..."
dotnet publish $proj -c Release -o $stage --self-contained false
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $LASTEXITCODE" }

Write-Host "Copying to publish\api..."
New-Item -ItemType Directory -Force -Path $dest | Out-Null
robocopy $stage $dest /E /NFL /NDL /NJH /NJS /nc /ns /np | Out-Null
# robocopy exit 0-7 = success
if ($LASTEXITCODE -ge 8) { throw "robocopy failed: $LASTEXITCODE" }

# Restore production web.config + notes (dotnet publish generates a generic web.config)
foreach ($name in @("web.config", "FIX-500.txt", "SqlCon.txt", "SqlCon.txt.LOCAL-DEV-DO-NOT-USE")) {
    if ($preserve.ContainsKey($name)) {
        Set-Content -LiteralPath (Join-Path $dest $name) -Value $preserve[$name] -Encoding UTF8 -NoNewline
    }
}

# Ensure production-style web.config if missing/wrong
$webCfgPath = Join-Path $dest "web.config"
$webCfgText = if (Test-Path -LiteralPath $webCfgPath) { Get-Content -LiteralPath $webCfgPath -Raw } else { "" }
if ($webCfgText -notmatch "ASPNETCORE_ENVIRONMENT") {
    $webConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <location path="." inheritInChildApplications="false">
    <system.webServer>
      <httpErrors errorMode="Detailed" />
      <handlers>
        <add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" />
      </handlers>
      <aspNetCore processPath="dotnet"
                  arguments=".\WebApplication2.dll"
                  stdoutLogEnabled="true"
                  stdoutLogFile=".\logs\stdout"
                  hostingModel="inprocess"
                  forwardWindowsAuthToken="false">
        <environmentVariables>
          <environmentVariable name="ASPNETCORE_ENVIRONMENT" value="Production" />
        </environmentVariables>
      </aspNetCore>
    </system.webServer>
  </location>
</configuration>
"@
    [System.IO.File]::WriteAllText($webCfgPath, $webConfig)
}

$stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
$deployNotes = @"
FlutterAPI deploy package
=========================
Built: $stamp
Output: publish\api

Deploy to api.mtsofts.com (IIS / Kestrel host):
1. Stop the site / app pool (or stop the running service).
2. Copy ALL contents of this folder over the API document root / publish folder.
3. Keep server-specific secrets (SqlCon.txt, appsettings production passwords) if your server already has them — do not overwrite production secrets with local Dev passwords unless intended.
4. Restart the site / app pool.
5. Verify: https://api.mtsofts.com/api/ctlDesktopUpdate/SelectReleases
   (should not be 404; may be 401 without admin token)
"@
Set-Content -LiteralPath (Join-Path $dest "DEPLOY-API.txt") -Value $deployNotes -Encoding UTF8

New-Item -ItemType Directory -Force -Path (Join-Path $dest "logs") | Out-Null

$dll = Get-Item -LiteralPath (Join-Path $dest "WebApplication2.dll")
Write-Host ""
Write-Host "API publish complete."
Write-Host "Deploy folder => $dest"
Write-Host ("WebApplication2.dll => {0:N1} KB  {1}" -f ($dll.Length / 1KB), $dll.LastWriteTime)
Write-Host "DEPLOY-API.txt Built => $stamp"

if (-not $NoRar) {
    $winRar = "C:\Program Files\WinRAR\WinRAR.exe"
    $rarOut = Join-Path $apiRoot "publish\api.rar"
    if (Test-Path $winRar) {
        if (Test-Path $rarOut) { Remove-Item $rarOut -Force }
        & $winRar a -r -x*\logs\* $rarOut (Join-Path $dest "*") | Out-Null
        Write-Host "Archive => $rarOut"
    } else {
        Write-Warning "WinRAR not found - skipped api.rar"
    }
}

Write-Host "API_BUILD_OK"
