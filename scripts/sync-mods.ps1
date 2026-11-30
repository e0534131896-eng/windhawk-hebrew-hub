$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$jsonPath = Join-Path $root "mods-he.json"
$modsDir = Join-Path $root "mods"
New-Item -ItemType Directory -Force -Path $modsDir | Out-Null

$data = Get-Content -LiteralPath $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
$catalog = Invoke-RestMethod -Uri "https://mods.windhawk.net/catalog.json"

$updated = 0
foreach ($mod in $data.mods) {
    $entry = $catalog.mods.($mod.id)
    if ($null -eq $entry) { continue }

    $remoteVer = $entry.metadata.version
    $modFile = Join-Path $modsDir "$($mod.id).wh.cpp"

    if ($mod.version -ne $remoteVer -or -not (Test-Path -LiteralPath $modFile)) {
        $url = "https://mods.windhawk.net/mods/$($mod.id).wh.cpp"
        Invoke-WebRequest -Uri $url -OutFile $modFile -UseBasicParsing
        $mod.version = $remoteVer
        $mod.name = $entry.metadata.name
        $mod.users = [int]$entry.details.users
        $updated++
        Write-Host "Updated $($mod.id) -> v$remoteVer"
    }
}

$data.updatedAt = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
$jsonOut = $data | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText($jsonPath, $jsonOut, [System.Text.UTF8Encoding]::new($false))
Write-Host "Sync complete. Updated $updated mod(s)."
