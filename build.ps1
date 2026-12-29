# Builds MouseBatteryTray.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# If the app is running from the output folder, exit it from its menu first.
param([string]$Out = "$PSScriptRoot\bin")
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
Add-Type -Path "$PSScriptRoot\Art.cs" -ReferencedAssemblies System.Drawing
[Art]::SaveAppIcon("$PSScriptRoot\app.ico")
$src = 'Hid.cs', 'Art.cs', 'Widget.cs', 'Tray.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:x64 /optimize+ "/win32icon:$PSScriptRoot\app.ico" "/win32manifest:$PSScriptRoot\app.manifest" "/out:$Out\MouseBatteryTray.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll $src
exit $LASTEXITCODE
