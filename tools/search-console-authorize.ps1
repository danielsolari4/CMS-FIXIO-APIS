<#
  Autoriza a RinoCMS a leer Search Console y Google Analytics con TU cuenta de Google (propietaria de la propiedad)
  y guarda un archivo de credenciales que usa DiscoverManager (appSettings:SearchConsole:CredentialsPath).

  Uso:
    .\search-console-authorize.ps1 -ClientSecretFile C:\ruta\client_secret_XXXX.json -OutFile C:\secretos\search-console-user.json

  - ClientSecretFile: el JSON que baja Google Cloud al crear el cliente OAuth de tipo "Aplicación de escritorio".
  - OutFile: dónde guardar la credencial. Ponelo FUERA del repo. No se imprime ningún secreto.
  Solo pide permisos de lectura: Search Console (webmasters.readonly) y Analytics (analytics.readonly).
#>
param(
    [Parameter(Mandatory = $true)][string]$ClientSecretFile,
    [Parameter(Mandatory = $true)][string]$OutFile
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Web
# Solo lectura: Search Console (Discover, News, búsquedas) y Analytics (lecturas en tiempo real).
$scope = 'https://www.googleapis.com/auth/webmasters.readonly https://www.googleapis.com/auth/analytics.readonly'

$raw = Get-Content -Raw -LiteralPath $ClientSecretFile | ConvertFrom-Json
$client = if ($raw.installed) { $raw.installed } elseif ($raw.web) { $raw.web } else { throw 'El archivo no parece un cliente OAuth de Google.' }
$clientId = $client.client_id
$clientSecret = $client.client_secret

# Puerto libre en loopback para recibir la respuesta de Google.
$tcp = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
$tcp.Start(); $port = $tcp.LocalEndpoint.Port; $tcp.Stop()
$redirect = "http://127.0.0.1:$port/"
$state = [guid]::NewGuid().ToString('N')

$authUrl = 'https://accounts.google.com/o/oauth2/v2/auth?' + (@(
    "client_id=$([uri]::EscapeDataString($clientId))",
    "redirect_uri=$([uri]::EscapeDataString($redirect))",
    'response_type=code',
    "scope=$([uri]::EscapeDataString($scope))",
    'access_type=offline',
    'prompt=consent',
    "state=$state"
) -join '&')

$listener = [System.Net.HttpListener]::new()
$listener.Prefixes.Add($redirect)
$listener.Start()

Write-Host 'Se abre el navegador: iniciá sesión con la cuenta PROPIETARIA de la propiedad y aceptá los permisos de solo lectura (Search Console y Analytics).'
Start-Process $authUrl

try {
    $ctx = $listener.GetContext()
    $query = [System.Web.HttpUtility]::ParseQueryString($ctx.Request.Url.Query)
    $html = '<html><body style="font-family:sans-serif"><h3>Listo, ya podés cerrar esta pestaña.</h3></body></html>'
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($html)
    $ctx.Response.ContentType = 'text/html; charset=utf-8'
    $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
    $ctx.Response.Close()
}
finally { $listener.Stop() }

if ($query['state'] -ne $state) { throw 'La respuesta no coincide con la solicitud (state). Se cancela.' }
if ($query['error']) { throw "Google devolvió: $($query['error'])" }
$code = $query['code']
if (-not $code) { throw 'Google no devolvió un código.' }

$token = Invoke-RestMethod -Method Post -Uri 'https://oauth2.googleapis.com/token' -Body @{
    code          = $code
    client_id     = $clientId
    client_secret = $clientSecret
    redirect_uri  = $redirect
    grant_type    = 'authorization_code'
}
if (-not $token.refresh_token) { throw 'Google no entregó refresh_token. Revocá el acceso previo de la app en myaccount.google.com/permissions y repetí.' }

$dir = Split-Path -Parent $OutFile
if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }

[ordered]@{
    type          = 'authorized_user'
    client_id     = $clientId
    client_secret = $clientSecret
    refresh_token = $token.refresh_token
} | ConvertTo-Json | Set-Content -LiteralPath $OutFile -Encoding UTF8

Write-Host "Credencial guardada en $OutFile (no la subas al repo ni la pegues en el chat)."
