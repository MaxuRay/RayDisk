$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $files=@(Get-ChildItem -Path src,shared -File -Filter *.cs | ForEach-Object FullName)
    $refs='System.Windows.Forms,System.Drawing,System.Security,System.Management,System.Web.Extensions,System.IO.Compression,System.IO.Compression.FileSystem'.Split(',') | ForEach-Object {"/r:$_.dll"}
    & $csc /nologo /platform:x64 /target:exe /codepage:65001 /main:Offline /out:tests\Offline.exe $refs $files tests\Offline.cs
    if($LASTEXITCODE){throw 'Offline tests failed to compile'}
    & .\tests\Offline.exe
    if($LASTEXITCODE){throw 'Offline tests failed'}
} finally { Pop-Location }
