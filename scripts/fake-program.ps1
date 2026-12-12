# Installs / removes "Fake Notes", a fake program for trying CleanDeck's uninstall -> leftovers -> put back on a test copy
# (this user only: an HKCU Uninstall entry, a folder, AppData, a Start menu shortcut, an HKCU settings key).
# Its uninstaller removes only the exe and its entry, like many real ones. Run with -Do remove to clean everything up.
param([string]$Do = 'install', [string]$Where = (Join-Path $env:TEMP 'CleanDeckFake'))
$root = $Where
$appData = Join-Path $env:APPDATA 'CleanDeckFakeVendor'
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Fake Notes.lnk'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\CleanDeckFakeNotes'
$settings = 'HKCU:\Software\CleanDeckFakeVendor'
if ($Do -eq 'install') {
  New-Item -ItemType Directory -Force (Join-Path $root 'Fake Notes') | Out-Null
  Copy-Item "$env:SystemRoot\System32\notepad.exe" (Join-Path $root 'Fake Notes\fakenotes.exe')
  Set-Content (Join-Path $root 'Fake Notes\notes.db') 'user notes'
  # the uninstaller removes the program file and its entry, and leaves the rest (like many real ones)
  $un = Join-Path $root 'Fake Notes\uninstall.cmd'
  Set-Content $un "@echo off`r`ndel /f /q `"%~dp0fakenotes.exe`"`r`nreg delete `"HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\CleanDeckFakeNotes`" /f >nul`r`n" -Encoding ASCII
  New-Item -ItemType Directory -Force (Join-Path $appData 'Fake Notes') | Out-Null
  Set-Content (Join-Path $appData 'Fake Notes\config.ini') '[fake]'
  $s = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk); $s.TargetPath = (Join-Path $root 'Fake Notes\fakenotes.exe'); $s.Save()
  New-Item -Force $key | Out-Null
  Set-ItemProperty $key DisplayName 'Fake Notes 1.2 (x64)'
  Set-ItemProperty $key Publisher 'CleanDeckFakeVendor Inc.'
  Set-ItemProperty $key DisplayVersion '1.2'
  Set-ItemProperty $key InstallLocation (Join-Path $root 'Fake Notes')
  Set-ItemProperty $key DisplayIcon ((Join-Path $root 'Fake Notes\fakenotes.exe') + ',0')
  Set-ItemProperty $key UninstallString ('cmd.exe /c "' + $un + '"')
  New-Item -Force "$settings\Fake Notes" | Out-Null
  Set-ItemProperty "$settings\Fake Notes" Theme 'dark'
  'installed'
} else {
  Remove-Item -Recurse -Force $root, $appData -ErrorAction SilentlyContinue
  Remove-Item -Force $lnk -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $key, $settings -ErrorAction SilentlyContinue
  'removed'
}
