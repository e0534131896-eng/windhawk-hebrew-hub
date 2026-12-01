$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$catalog = Invoke-RestMethod -Uri "https://mods.windhawk.net/catalog.json"

foreach ($file in @("mods-he.json", "all-mods-he.json")) {
    $path = Join-Path $root $file
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $data = Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json
    $updated = 0

    foreach ($mod in $data.mods) {
        $entry = $catalog.mods.($mod.id)
        if ($null -eq $entry) { continue }
        if ($mod.version -ne $entry.metadata.version) {
            $mod.version = $entry.metadata.version
            $mod.name = $entry.metadata.name
            $mod.users = [int]$entry.details.users
            $updated++
        }
    }

    $data.updatedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
    $jsonOut = $data | ConvertTo-Json -Depth 5
    [System.IO.File]::WriteAllText($path, $jsonOut, [System.Text.UTF8Encoding]::new($false))
    Write-Host "$file synced. Updated $updated mod(s)."
}
