$ErrorActionPreference='Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $release=(Get-Content -LiteralPath releases.json -Encoding UTF8 -Raw|ConvertFrom-Json).records[-1]
    if($release.channel -ne 'stable' -or $release.state -ne 'release-ready' -or $release.version -notmatch '^\d+\.\d+\.\d+$'){throw 'Expected three-part stable metadata'}
    $history=Get-Content -LiteralPath version.json -Encoding UTF8 -Raw|ConvertFrom-Json
    if($history.version -ne $release.version -or $history.history[0].version -ne $release.version -or
       $history.history[0].time -ne $release.time -or $history.history[0].changes[0] -ne $release.summary){
        throw 'Check release metadata before compiling'
    }
    foreach($doc in 'USAGE.md','RIGHTS.md','THIRD-PARTY-NOTICES.md'){
        if(!(Test-Path -LiteralPath $doc -PathType Leaf)){throw "Required notice missing: $doc"}
    }
    if((Get-FileHash -LiteralPath USAGE.md -Algorithm SHA256).Hash -ne '732C15A1D43D35BA7A63284CF2CB0D10BF291A14BEC88905547481328088222E'){throw 'Usage terms changed'}
    $terms=Get-Content -LiteralPath USAGE.md -Encoding UTF8 -Raw
    if(!(Get-Content -LiteralPath RIGHTS.md -Encoding UTF8 -Raw).Contains($terms)){throw 'Rights must include usage terms'}
    $notice=Get-Content -LiteralPath THIRD-PARTY-NOTICES.md -Encoding UTF8 -Raw
    $match=[regex]::Match($notice,'(?s)MIT License\r?\n.+?SOFTWARE\.\r?\n')
    $text=$match.Value.Replace("`r","")
    $bytes=[Text.Encoding]::UTF8.GetBytes($text)
    $hash=[BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-','')
    if($hash -ne '788F172717E164DE5E458FAE02E22D91DE84B796976023157EBD4780B317F939'){throw 'MicroKit license text differs from the verified snapshot'}
    $icons=@{'RayDisk.ico'='EE0DCECB8BED1A5F0CC54C3DE9DBCC0E36647EC551BD4FF682EE573A3BC248A9';'RayDisk-eject.ico'='D9D98E1F9ED6326FBCAEB9F49E9EFB99103B346ED71E9E3EC146F25F881F5C14'}
    foreach($name in $icons.Keys){
        if((Get-FileHash -LiteralPath (Join-Path icons $name) -Algorithm SHA256).Hash -ne $icons[$name]){throw "Icon mismatch: $name"}
    }
    $csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if(!(Test-Path -LiteralPath src/AssemblyInfo.g.cs)){throw 'Version resource is required on first build'}
    $files=@(Get-ChildItem -Path src,shared -File -Filter *.cs | ForEach-Object FullName)
    $refs='System.Windows.Forms,System.Drawing,System.Security,System.Management,System.Web.Extensions,System.IO.Compression,System.IO.Compression.FileSystem'.Split(',') | ForEach-Object {"/r:$_.dll"}
    & $csc /nologo /platform:x64 /target:winexe /codepage:65001 /optimize+ /main:Program $refs /out:RayDisk.exe /win32icon:icons\RayDisk.ico /win32manifest:src\app.manifest /resource:version.json,PublicHistory /resource:releases.json,PublicLedger /resource:CHANGELOG.md,PublicChangelog /resource:RIGHTS.md,PublicRights /resource:USAGE.md,PublicUsage /resource:THIRD-PARTY-NOTICES.md,PublicThirdPartyNotices $files
    if($LASTEXITCODE){throw 'RayDisk build failed'}
    $file=Get-Item -LiteralPath RayDisk.exe
    if($file.VersionInfo.ProductVersion -ne $release.version -or $file.VersionInfo.FileVersion -ne $release.fileVersion){throw 'Incorrect version'}
    if($file.VersionInfo.FileDescription -cne 'RayDisk 睿存 公开版' -or $file.VersionInfo.ProductName -cne 'RayDisk'){throw 'Product identity mismatch'}
    Write-Output "$($file.Name) $($file.VersionInfo.ProductVersion) / $($file.VersionInfo.FileVersion)"
} finally {Pop-Location}

