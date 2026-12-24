param([switch]$Initialize, [string]$Exe)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security
$dir=Join-Path $env:LOCALAPPDATA 'SRDesktopSigning'
$secret=Join-Path $dir 'release.dpapi'
$public=Join-Path $PSScriptRoot 'update-public.xml'
$flags=[Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
$params=[Security.Cryptography.CspParameters]::new(24)
$params.Flags=$flags
$rsa=[Security.Cryptography.RSACryptoServiceProvider]::new(3072,$params)
try {
    if ($Initialize) {
        if ((Test-Path -LiteralPath $public) -or (Test-Path -LiteralPath $secret)) {throw 'Existing signing identity. Refusing to overwrite.'}
        [void][IO.Directory]::CreateDirectory($dir)
        $blob=[Security.Cryptography.ProtectedData]::Protect($rsa.ExportCspBlob($true),$null,'CurrentUser')
        $stream=[IO.File]::Open($secret,'CreateNew','Write','None')
        try {$stream.Write($blob,0,$blob.Length)} finally {$stream.Dispose()}
        [IO.File]::WriteAllText($public,$rsa.ToXmlString($false))
        return
    }
    if (!$Exe) {throw 'Specify -Exe SmartReserve.exe'}
    $rsa.ImportCspBlob([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,'CurrentUser'))
    if ($rsa.ToXmlString($false) -cne [IO.File]::ReadAllText($public)) {throw 'Unexpected signing key'}
    $file=Get-Item -LiteralPath $Exe
    $stream=[IO.File]::OpenRead($file.FullName)
    try {
        $meta=[Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName)
        $version=[version]$meta.FileVersion
        if ($file.Name -cne 'SmartReserve.exe' -or $meta.ProductName -cne 'SR Desktop' -or $version.Revision -ne 0 -or $file.Length -gt 536870912) {throw 'Unexpected build'}
        $tag='v'+$version.ToString(3)
        $hash=(Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
        $channel='SR-Desktop-x64/1'
        $manifest='update.signed'
        if($meta.Comments -ceq 'SharedApi1'){
            $channel='SR-Desktop-SharedApi-x64/1'
            $manifest='update-shared.signed'
        } elseif($meta.Comments -cne 'Store' -and $meta.Comments){throw 'Unsupported release channel'}
        $message="$channel $tag $($stream.Length) $hash"
        $signature=[Convert]::ToBase64String($rsa.SignData([Text.Encoding]::ASCII.GetBytes($message),'SHA256'))
        [IO.File]::WriteAllText((Join-Path $file.DirectoryName $manifest),"$message $signature",[Text.Encoding]::ASCII)
        "GitHub release $tag - SmartReserve.exe and $manifest"
    } finally {$stream.Dispose()}
} finally {$rsa.Dispose()}
