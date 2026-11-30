@echo off
set "BAT_PATH=%~f0"
set "BAT_DIR=%~dp0"

net session >nul 2>&1
if %errorlevel% neq 0 (
    powershell -NoProfile -Command "Start-Process -FilePath $env:BAT_PATH -Verb RunAs"
    exit /b
)

powershell -NoProfile -ExecutionPolicy Bypass -Command "try { $code = (Get-Content -LiteralPath $env:BAT_PATH -Encoding UTF8 | Where-Object { $_ -like '#PS#*' } | ForEach-Object { $_.Substring(4) }) -join [Environment]::NewLine; Invoke-Expression $code } catch { Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'Error') | Out-Null }"
if %errorlevel% neq 0 pause
exit /b

#PS#Add-Type -AssemblyName System.Windows.Forms
#PS#Add-Type -AssemblyName System.Drawing
#PS#[System.Windows.Forms.Application]::EnableVisualStyles()
#PS#[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
#PS#
#PS#$localJson = Join-Path $env:BAT_DIR "mods-he.json"
#PS#$localModsMirror = Join-Path $env:BAT_DIR "mods"
#PS#
#PS## Optional: put your GitHub raw mods-he.json URL here after uploading to GitHub
#PS#$remoteJsonUrl = "https://raw.githubusercontent.com/e0534131896-eng/windhawk-hebrew-hub/main/mods-he.json"
#PS#
#PS#if (-not (Test-Path -LiteralPath $localJson)) {
#PS#    [System.Windows.Forms.MessageBox]::Show("הקובץ mods-he.json לא נמצא ליד התוכנה.", "שגיאה", "OK", "Error", "Button1", "RtlReading") | Out-Null
#PS#    exit
#PS#}
#PS#
#PS#$modsSourceDir = "C:\ProgramData\Windhawk\ModsSource"
#PS#if (-not (Test-Path -LiteralPath $modsSourceDir)) {
#PS#    $alt = Join-Path $env:ProgramFiles "Windhawk\Data\ModsSource"
#PS#    if (Test-Path -LiteralPath $alt) { $modsSourceDir = $alt }
#PS#}
#PS#if (-not (Test-Path -LiteralPath $modsSourceDir)) {
#PS#    New-Item -ItemType Directory -Force -Path $modsSourceDir | Out-Null
#PS#}
#PS#
#PS#$script:catalog = Get-Content -LiteralPath $localJson -Raw -Encoding UTF8 | ConvertFrom-Json
#PS#if ($remoteJsonUrl) {
#PS#    try {
#PS#        $remoteText = (Invoke-WebRequest -Uri $remoteJsonUrl -UseBasicParsing -TimeoutSec 6).Content
#PS#        $script:catalog = $remoteText | ConvertFrom-Json
#PS#    } catch { }
#PS#}
#PS#
#PS#function Get-InstalledVersion($id) {
#PS#    $f = Join-Path $modsSourceDir "$id.wh.cpp"
#PS#    if (-not (Test-Path -LiteralPath $f)) { return $null }
#PS#    $head = (Get-Content -LiteralPath $f -TotalCount 20 -Encoding UTF8) -join "`n"
#PS#    if ($head -match '//\s*@version\s+([^\r\n]+)') { return $Matches[1].Trim() }
#PS#    return "?"
#PS#}
#PS#
#PS#$form = New-Object System.Windows.Forms.Form
#PS#$form.Text = "מנהל המודים בעברית ל-Windhawk"
#PS#$form.Size = New-Object System.Drawing.Size(920, 620)
#PS#$form.StartPosition = "CenterScreen"
#PS#$form.RightToLeft = "Yes"
#PS#$form.RightToLeftLayout = $true
#PS#$form.Font = New-Object System.Drawing.Font("Segoe UI", 9.5)
#PS#
#PS#$lblCat = New-Object System.Windows.Forms.Label
#PS#$lblCat.Text = "קטגוריה:"
#PS#$lblCat.Location = New-Object System.Drawing.Point(15, 16)
#PS#$lblCat.Size = New-Object System.Drawing.Size(65, 24)
#PS#$form.Controls.Add($lblCat)
#PS#
#PS#$cmbCat = New-Object System.Windows.Forms.ComboBox
#PS#$cmbCat.DropDownStyle = "DropDownList"
#PS#$cmbCat.Location = New-Object System.Drawing.Point(85, 12)
#PS#$cmbCat.Size = New-Object System.Drawing.Size(210, 28)
#PS#[void]$cmbCat.Items.Add("הכל")
#PS#$cats = $script:catalog.mods | ForEach-Object { $_.category } | Select-Object -Unique
#PS#foreach ($c in $cats) { [void]$cmbCat.Items.Add($c) }
#PS#$cmbCat.SelectedIndex = 0
#PS#$form.Controls.Add($cmbCat)
#PS#
#PS#$lblSearch = New-Object System.Windows.Forms.Label
#PS#$lblSearch.Text = "חיפוש:"
#PS#$lblSearch.Location = New-Object System.Drawing.Point(315, 16)
#PS#$lblSearch.Size = New-Object System.Drawing.Size(55, 24)
#PS#$form.Controls.Add($lblSearch)
#PS#
#PS#$txtSearch = New-Object System.Windows.Forms.TextBox
#PS#$txtSearch.Location = New-Object System.Drawing.Point(375, 13)
#PS#$txtSearch.Size = New-Object System.Drawing.Size(300, 26)
#PS#$form.Controls.Add($txtSearch)
#PS#
#PS#$btnSync = New-Object System.Windows.Forms.Button
#PS#$btnSync.Text = "בדוק עדכונים מהרשת"
#PS#$btnSync.Location = New-Object System.Drawing.Point(700, 11)
#PS#$btnSync.Size = New-Object System.Drawing.Size(185, 30)
#PS#$form.Controls.Add($btnSync)
#PS#
#PS#$list = New-Object System.Windows.Forms.ListView
#PS#$list.Location = New-Object System.Drawing.Point(15, 52)
#PS#$list.Size = New-Object System.Drawing.Size(870, 465)
#PS#$list.View = "Details"
#PS#$list.FullRowSelect = $true
#PS#$list.GridLines = $true
#PS#$list.CheckBoxes = $true
#PS#[void]$list.Columns.Add("שם המוד", 210)
#PS#[void]$list.Columns.Add("קטגוריה", 145)
#PS#[void]$list.Columns.Add("סטטוס", 145)
#PS#[void]$list.Columns.Add("תיאור בעברית", 345)
#PS#$form.Controls.Add($list)
#PS#
#PS#$btnInstall = New-Object System.Windows.Forms.Button
#PS#$btnInstall.Text = "התקן / עדכן מסומנים"
#PS#$btnInstall.Location = New-Object System.Drawing.Point(15, 530)
#PS#$btnInstall.Size = New-Object System.Drawing.Size(180, 38)
#PS#$form.Controls.Add($btnInstall)
#PS#
#PS#$btnSelectUpdates = New-Object System.Windows.Forms.Button
#PS#$btnSelectUpdates.Text = "סמן את כל העדכונים"
#PS#$btnSelectUpdates.Location = New-Object System.Drawing.Point(205, 530)
#PS#$btnSelectUpdates.Size = New-Object System.Drawing.Size(165, 38)
#PS#$form.Controls.Add($btnSelectUpdates)
#PS#
#PS#$btnOpenWh = New-Object System.Windows.Forms.Button
#PS#$btnOpenWh.Text = "פתח את Windhawk"
#PS#$btnOpenWh.Location = New-Object System.Drawing.Point(380, 530)
#PS#$btnOpenWh.Size = New-Object System.Drawing.Size(150, 38)
#PS#$form.Controls.Add($btnOpenWh)
#PS#
#PS#$lblStatus = New-Object System.Windows.Forms.Label
#PS#$lblStatus.Text = "תיקיית מודים: $modsSourceDir"
#PS#$lblStatus.Location = New-Object System.Drawing.Point(545, 538)
#PS#$lblStatus.Size = New-Object System.Drawing.Size(340, 25)
#PS#$form.Controls.Add($lblStatus)
#PS#
#PS#function Populate-List {
#PS#    $list.BeginUpdate()
#PS#    $list.Items.Clear()
#PS#    $selCat = $cmbCat.SelectedItem
#PS#    $q = $txtSearch.Text.Trim()
#PS#    foreach ($m in $script:catalog.mods) {
#PS#        if ($selCat -ne "הכל" -and $m.category -ne $selCat) { continue }
#PS#        if ($q -and ($m.name -notlike "*$q*" -and $m.description_he -notlike "*$q*" -and $m.id -notlike "*$q*")) { continue }
#PS#        $instVer = Get-InstalledVersion $m.id
#PS#        $statusText = if (-not $instVer) { "לא מותקן (v$($m.version))" }
#PS#                      elseif ($instVer -ne $m.version) { "עדכון זמין: $instVer -> $($m.version)" }
#PS#                      else { "מותקן (v$instVer)" }
#PS#        $lvi = New-Object System.Windows.Forms.ListViewItem($m.name)
#PS#        $lvi.Tag = $m
#PS#        [void]$lvi.SubItems.Add($m.category)
#PS#        [void]$lvi.SubItems.Add($statusText)
#PS#        [void]$lvi.SubItems.Add($m.description_he)
#PS#        [void]$list.Items.Add($lvi)
#PS#    }
#PS#    $list.EndUpdate()
#PS#}
#PS#
#PS#$cmbCat.Add_SelectedIndexChanged({ Populate-List })
#PS#$txtSearch.Add_TextChanged({ Populate-List })
#PS#
#PS#$btnSync.Add_Click({
#PS#    $lblStatus.Text = "בודק עדכונים..."
#PS#    $form.Refresh()
#PS#    try {
#PS#        $live = Invoke-RestMethod -Uri "https://mods.windhawk.net/catalog.json" -TimeoutSec 10
#PS#        foreach ($m in $script:catalog.mods) {
#PS#            $entry = $live.mods.($m.id)
#PS#            if ($entry) { $m.version = $entry.metadata.version }
#PS#        }
#PS#        Populate-List
#PS#        $lblStatus.Text = "הרשימה עודכנה בהצלחה!"
#PS#    } catch {
#PS#        $lblStatus.Text = "שגיאה בבדיקת עדכונים מהרשת."
#PS#    }
#PS#})
#PS#
#PS#$btnSelectUpdates.Add_Click({
#PS#    foreach ($lvi in $list.Items) {
#PS#        if ($lvi.SubItems[2].Text -like "עדכון זמין*") { $lvi.Checked = $true }
#PS#    }
#PS#})
#PS#
#PS#$btnInstall.Add_Click({
#PS#    $checked = @($list.CheckedItems)
#PS#    if ($checked.Count -eq 0) {
#PS#        [System.Windows.Forms.MessageBox]::Show("סמן לפחות מוד אחד להתקנה או עדכון.", "מידע", "OK", "Information", "Button1", "RtlReading") | Out-Null
#PS#        return
#PS#    }
#PS#    $ok = 0; $fail = 0
#PS#    foreach ($lvi in $checked) {
#PS#        $m = $lvi.Tag
#PS#        $dest = Join-Path $modsSourceDir "$($m.id).wh.cpp"
#PS#        $localCopy = Join-Path $localModsMirror "$($m.id).wh.cpp"
#PS#        $lblStatus.Text = "מוריד: $($m.name)..."
#PS#        $form.Refresh()
#PS#        try {
#PS#            Invoke-WebRequest -Uri $m.sourceUrl -OutFile $dest -UseBasicParsing -TimeoutSec 15
#PS#            $ok++
#PS#        } catch {
#PS#            if (Test-Path -LiteralPath $localCopy) {
#PS#                Copy-Item -LiteralPath $localCopy -Destination $dest -Force
#PS#                $ok++
#PS#            } else {
#PS#                $fail++
#PS#            }
#PS#        }
#PS#    }
#PS#    Populate-List
#PS#    $lblStatus.Text = "הושלם: $ok הותקנו/עודכנו."
#PS#    [System.Windows.Forms.MessageBox]::Show("הסתיים! $ok מודים הועתקו בהצלחה (נכשלו: $fail).`nפתח את Windhawk ולחץ Compile / הפעל על המודים החדשים.", "הושלם", "OK", "Information", "Button1", "RtlReading") | Out-Null
#PS#})
#PS#
#PS#$btnOpenWh.Add_Click({
#PS#    $wh = Join-Path $env:ProgramFiles "Windhawk\windhawk.exe"
#PS#    if (Test-Path -LiteralPath $wh) { Start-Process $wh }
#PS#    else { [System.Windows.Forms.MessageBox]::Show("windhawk.exe לא נמצא ב-Program Files.", "שגיאה", "OK", "Error", "Button1", "RtlReading") | Out-Null }
#PS#})
#PS#
#PS#Populate-List
#PS#[void]$form.ShowDialog()
