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
foreach ($name in @("web.config", "DEPLOY-API.txt", "FIX-500.txt", "SqlCon.txt", "SqlCon.txt.LOCAL-DEV-DO-NOT-USE", "AiChatKey.txt", "SecretsKey.txt")) {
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
foreach ($name in @("web.config", "FIX-500.txt", "SqlCon.txt", "SqlCon.txt.LOCAL-DEV-DO-NOT-USE", "AiChatKey.txt", "SecretsKey.txt")) {
    if ($preserve.ContainsKey($name)) {
        Set-Content -LiteralPath (Join-Path $dest $name) -Value $preserve[$name] -Encoding UTF8 -NoNewline
    }
}

# appsettings.json carries ENC:v1: values encrypted with the dev key; the server needs the same key file.
$devKey = Join-Path $apiRoot "WebApplication2\SecretsKey.txt"
$destKey = Join-Path $dest "SecretsKey.txt"
if (-not (Test-Path -LiteralPath $destKey)) {
    if (Test-Path -LiteralPath $devKey) {
        Copy-Item -LiteralPath $devKey -Destination $destKey
    } else {
        Write-Warning "SecretsKey.txt missing - encrypted appsettings values will be blank on the server."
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
3. Keep server-specific secrets (SqlCon.txt, AiChatKey.txt, appsettings production passwords) if your server already has them — do not overwrite production secrets with local Dev passwords unless intended.
   Smart chat AI mode: put the OpenAI API key on the first line of AiChatKey.txt in the API root (no file = basic mode).
   SecretsKey.txt decrypts the ENC:v1: passwords in appsettings.json - it must be in the API root, or SMTP / admin login stop working.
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
    $rarExe = "C:\Program Files\WinRAR\Rar.exe"
    if (-not (Test-Path $rarExe)) { $rarExe = "C:\Program Files\WinRAR\WinRAR.exe" }
    $rarOut = Join-Path $apiRoot "publish\api.rar"
    if (Test-Path $rarExe) {
        if (Test-Path $rarOut) { Remove-Item $rarOut -Force }
        # -ep1 keeps a top-level api folder (extract, then copy that folder to the site).
        & $rarExe a -r -ep1 -y -x*\logs\* $rarOut $dest | Out-Null
        if ($LASTEXITCODE -gt 1 -or -not (Test-Path $rarOut)) {
            throw "WinRAR failed creating $rarOut (exit $LASTEXITCODE)"
        }
        Write-Host "Archive => $rarOut"
    } else {
        Write-Warning "WinRAR not found - skipped api.rar"
    }
}

Write-Host "API_BUILD_OK"
