# Makes the secret the relay and the website share, gives it to the relay and copies it to your clipboard for Vercel.
# It is never printed or written to a file. Running it again replaces the secret: update Vercel too.
$ErrorActionPreference = "Stop"
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$secret = [Convert]::ToBase64String($bytes)

Push-Location $PSScriptRoot
try {
    $secret | wrangler secret put RELAY_SECRET
    if ($LASTEXITCODE -ne 0) { throw "Cloudflare didn't take the secret. Nothing was copied." }
}
finally { Pop-Location }

Set-Clipboard -Value $secret
""
"Done. The secret is on your clipboard: paste it into Vercel as RELAY_SECRET, then copy something else."
