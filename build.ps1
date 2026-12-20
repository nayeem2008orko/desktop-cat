# Builds DesktopCat.exe with the C# compiler that ships with Windows. Nothing to install.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item -ItemType Directory -Force obj, assets | Out-Null

& $csc /nologo /optimize /out:obj\ExtractSprites.exe /r:System.Drawing.dll tools\ExtractSprites.cs
if ($LASTEXITCODE) { throw 'Could not compile the sprite extractor' }
& obj\ExtractSprites.exe 'Ginger Cat Pixel Animation Sprite Sheet.png' assets\cat_atlas.png obj\contact_sheet.png assets\cat.ico
if ($LASTEXITCODE) { throw 'Sprite extraction failed' }

& $csc /nologo /optimize /unsafe /target:winexe /platform:x64 /out:DesktopCat.exe `
    /win32manifest:src\app.manifest /win32icon:assets\cat.ico /resource:assets\cat_atlas.png,cat_atlas.png `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll src\*.cs
if ($LASTEXITCODE) { throw 'Build failed (is the cat still running? Choose "Goodbye, cat" first)' }
Write-Host 'Built DesktopCat.exe'
