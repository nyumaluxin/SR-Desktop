param([Parameter(Mandatory=$true)][string]$TestExe,[switch]$Live)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $TestExe).Path
if([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).Comments -cne 'SharedStore'){throw 'Wrong variant'}
if(!('TestPackage' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot TestPackage.cs)}
$previous=$env:SR_STORE_TEST_ID
$env:SR_STORE_TEST_ID=[guid]::NewGuid().ToString('N').Substring(0,8)
try {
    $asm=[TestPackage]::Open($exe)
    $s=[Reflection.BindingFlags]'Static,NonPublic'
    $i=[Reflection.BindingFlags]'Instance,NonPublic'
    $d=$asm.GetType('Desktop',$true)
    $r=$asm.GetType('Trial110',$true)
    $shared=$asm.GetType('SharedProbe',$true)
    $owner=$shared.GetField('Owner',$s).GetRawConstantValue()
    $root=$r.GetField('BaseHome',$s).GetValue($null)
    $expected=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "SmartReserveLab\SharedStore-$env:SR_STORE_TEST_ID"
    if($root -cne $expected -or (Test-Path -LiteralPath $root) -or $asm.GetType('RuStoreApi')){throw 'Isolation or source'}
    Add-Type -AssemblyName System.IO.Compression
    $archive=[IO.Compression.ZipArchive]::new([TestPackage]::Payload($asm),[IO.Compression.ZipArchiveMode]::Read)
    try {
        $apkNames=@($archive.Entries | Where-Object {$_.FullName -match '\.apk$'} | ForEach-Object FullName)
        if($apkNames.Count -ne 1 -or $apkNames[0] -cne 'Win.apk/bin/aosp/framework-res-34.apk'){
            throw 'Unexpected application in the package'
        }
        if($archive.Entries.Count -ne 692 -or !$archive.GetEntry('Win.apk/LICENSE.txt') -or
           !$archive.GetEntry('Win.apk/THIRD_PARTY_NOTICES.txt')){throw 'Incomplete runtime'}
    } finally {$archive.Dispose()}
    $download=$asm.GetType('StoreDownload',$true)
    $bad=[IO.Path]::GetTempFileName()
    try {
        foreach($length in 0,$download.GetField('Size',$s).GetRawConstantValue()){
            $stream=[IO.File]::OpenWrite($bad)
            try {$stream.SetLength($length)} finally {$stream.Dispose()}
            try {
                $download.GetMethod('Verified',$s).Invoke($null,@($bad))
                throw 'Accepted an invalid store'
            } catch {if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}}
        }
        try {
            $download.GetMethod('Open',$s).Invoke($null,@([Threading.CancellationToken]::new($true),$null))
            throw 'Ignored cancellation'
        } catch {if($_.Exception.GetBaseException() -isnot [OperationCanceledException]){throw}}
        if(Test-Path -LiteralPath $root){throw 'Cancelled before download but wrote to disk'}
    } finally {[IO.File]::Delete($bad)}
    'OK runtime notices, no bundled store or SmartReserve, corrupt store and cancellation refused'
    $selector=$d.GetMethod('InstallationOwner',$s)
    $second=[guid]::NewGuid().ToString('N')
    foreach($id in 'main',$second,'main'){
        if($selector.Invoke($null,@($id)) -cne $owner){throw 'Installation requested in restaurant home'}
    }
    'OK shared installation owner A-B-A, isolated home and official store only'
    if(!$Live){return}
    $r.GetMethod('RequireLayout',$s).Invoke($null,@($root))
    $bookType=$asm.GetType('ProfileBook',$true)
    $book=[Activator]::CreateInstance($bookType,$i,$null,@([string]$root),$null)
    $bookType.GetMethod('Configure',$i).Invoke($book,@($false,$false,0,55))
    $b=$bookType.GetMethod('Add',$i).Invoke($book,@('B',$null,$null))
    $second=$b.GetType().GetField('Id',$i).GetValue($b)
    $run=@{count=0;failure='';last='';clock=[Diagnostics.Stopwatch]::StartNew()}
    $timer=[Windows.Forms.Timer]::new()
    $timer.Interval=250
    $timer.Add_Tick({
        foreach($f in @([Windows.Forms.Application]::OpenForms)){
            if($f.GetType() -ne $d -or !$f.Visible){continue}
            $btn=$d.GetField('install',$i).GetValue($f)
            $status=$d.GetField('status',$i).GetValue($f)
            if($run.last -ne $status){$run.last=$status;[Console]::WriteLine($status)}
            if($d.GetField('failed',$i).GetValue($f)){$run.failure=$d.GetField('hint',$i).GetValue($f)}
            if($run.clock.Elapsed.TotalSeconds -gt 420){$run.failure='Timed out'}
            if($btn.Parent -eq $f -and $btn.Visible -and $btn.Enabled -and $d.GetField('setup',$i).GetValue($f)){
                $run.count++
                if($run.count -eq 1 -and $btn.Text -ceq 'Установить'){$btn.PerformClick()}
                else{$run.failure='Unexpected installation prompt'}
            }
            if($run.failure){$f.Close()}
        }
    })
    $timer.Start()
    try {
        $apk=$null
        $step=0
        foreach($id in 'main',$second,'main'){
            $title=if($step){'Test'}else{$null}
            $f=$d.GetMethod('Prepare',$s).Invoke($null,@($id,$title,$false,$book))
            if(!$f){throw "Preparation failed $($run.failure)"}
            try {
                $path=$d.GetField('app',$i).GetValue($f)
                $data=$r.GetProperty('Profile',$s).GetValue($null)
                $restaurantHome=if($id -eq 'main'){$root}else{Join-Path $root "p-$id"}
                if($data -cne "$restaurantHome\Win.apk" -or $path -cne "$root\p-$owner\Win.apk\library\ru.yandex.smartreserve.apk"){throw 'Unexpected paths'}
                if(!$apk){$apk=$path}
                if($path -cne $apk -or $run.count -ne 1 -or $run.failure){throw 'Repeated installation'}
                $marker=Join-Path $data 'synthetic.txt'
                if($step -lt 2){[IO.File]::WriteAllText($marker,$id)}
                if([IO.File]::ReadAllText($marker) -cne $id){throw 'Lost data'}
                $step++
                "OK prepare $step, installation prompts $($run.count)"
            } finally {$f.Dispose()}
        }
    } finally {
        $timer.Dispose()
        $shared.GetMethod('ReleaseCode',$s).Invoke($null,$null)
    }
} finally {$env:SR_STORE_TEST_ID=$previous}
