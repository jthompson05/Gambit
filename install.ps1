# Publishes Gambit (Release, x64) and installs or updates it for this user: %LOCALAPPDATA%\Programs\Gambit,
# a Start menu shortcut, and an entry in Settings > Apps with an uninstaller. Gambit's own data
# (%LOCALAPPDATA%\Gambit: sign-in, settings) is left alone.
$ErrorActionPreference = 'Stop'
$g = $PSScriptRoot
$publish = Join-Path ([IO.Path]::GetTempPath()) "Gambit.publish"; $dest = Join-Path $env:LOCALAPPDATA "Programs\Gambit"

# 1. Release build
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish "$g\Gambit.csproj" -c Release -p:Platform=x64 -r win-x64 --self-contained false -o $publish -nologo -v:q 2>&1 | Select-String ' error |warning CS' | Select-Object -First 10
if (-not (Test-Path "$publish\Gambit.exe")) { throw "publish failed" }
"published: {0:N0} MB" -f ((Get-ChildItem $publish -Recurse | Measure-Object Length -Sum).Sum / 1MB)

# 2. Close any running Gambit (the development copy included: one copy at a time)
Get-Process Gambit -ErrorAction SilentlyContinue | ForEach-Object { $null = $_.CloseMainWindow(); if (-not $_.WaitForExit(4000)) { $_.Kill() } }
Start-Sleep -Milliseconds 500

# 3. Copy into place
if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$publish\*" $dest -Recurse -Force
@'
# Removes Gambit's program files, Start menu shortcut and Apps entry. Your sign-in and settings
# in %LOCALAPPDATA%\Gambit stay; delete that folder too to remove everything.
Get-Process Gambit -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-Item (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Gambit.lnk') -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C3B2E-8A4D-4C7B-9E21-5D0A7F3C9B64}_is1' -Recurse -ErrorAction SilentlyContinue
Start-Process cmd -ArgumentList '/c timeout /t 2 >nul & rmdir /s /q "%LOCALAPPDATA%\Programs\Gambit"' -WindowStyle Hidden
'@ | Set-Content (Join-Path $dest "Uninstall.ps1") -Encoding UTF8
"installed to $dest"

# 4. Start menu shortcut
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut((Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Gambit.lnk"))
$lnk.TargetPath = Join-Path $dest "Gambit.exe"; $lnk.WorkingDirectory = $dest; $lnk.IconLocation = (Join-Path $dest "Gambit.exe") + ",0"
$lnk.Description = "Unofficial Chess.com desktop app"; $lnk.Save()
"Start menu shortcut created"

# 5. Settings > Apps entry (this user only)
# The same entry the setup program (installer\Gambit.iss) makes, so Gambit is listed once
# whichever way it was installed. Older versions of this script used the key "Gambit".
Remove-Item "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Gambit" -Recurse -ErrorAction SilentlyContinue
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C3B2E-8A4D-4C7B-9E21-5D0A7F3C9B64}_is1"
New-Item -Path $key -Force | Out-Null
$version = (Get-Item (Join-Path $dest "Gambit.exe")).VersionInfo.ProductVersion.Split('+')[0]
Set-ItemProperty $key -Name DisplayName -Value "Gambit"
Set-ItemProperty $key -Name DisplayVersion -Value $version
Set-ItemProperty $key -Name Publisher -Value "Gambit (unofficial Chess.com app)"
Set-ItemProperty $key -Name DisplayIcon -Value ((Join-Path $dest "Gambit.exe") + ",0")
Set-ItemProperty $key -Name InstallLocation -Value $dest
Set-ItemProperty $key -Name UninstallString -Value ("powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"" + (Join-Path $dest "Uninstall.ps1") + "`"")
Set-ItemProperty $key -Name NoModify -Value 1 -Type DWord
Set-ItemProperty $key -Name NoRepair -Value 1 -Type DWord
Set-ItemProperty $key -Name EstimatedSize -Value ([int]((Get-ChildItem $dest -Recurse | Measure-Object Length -Sum).Sum / 1KB)) -Type DWord
"Apps entry added (version $version)"

# 6. Start the installed copy
Start-Process (Join-Path $dest "Gambit.exe")
"started"
