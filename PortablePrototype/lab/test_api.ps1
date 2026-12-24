param([Parameter(Mandatory=$true)][string]$TestExe,[switch]$Seed216,[switch]$CheckUpdate,[switch]$VmApi,[switch]$ManualStore)
$ErrorActionPreference='Stop'
if(!('TestPackage' -as [type])) {Add-Type -Path (Join-Path $PSScriptRoot TestPackage.cs)}
$exe=(Resolve-Path -LiteralPath $TestExe).Path
$assembly=[TestPackage]::Open($exe)
$s=[Reflection.BindingFlags]'Static,NonPublic'
$i=[Reflection.BindingFlags]'Instance,NonPublic'
$r=$assembly.GetType('Trial110',$true)
$d=$assembly.GetType('Desktop',$true)
$api=$assembly.GetType('RuStoreApi',$true)
$shared=$assembly.GetType('SharedProbe',$true)
$v=$assembly.GetType('StoreVersion',$true)
$labHome=$r.GetField('BaseHome',$s).GetValue($null)
$owner=$shared.GetField('Owner',$s).GetRawConstantValue()
$root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) SmartReserveLab
$expected=if($VmApi){'VMShared216'}else{'DesktopApi'}
if([bool]$api.GetMethod('PrepareFixture',$i) -ne [bool]$VmApi){throw 'Wrong API build'}
if($VmApi -and $Seed216){throw 'Use the VM executable to install the fixture'}
if($VmApi){
    $path=Join-Path ([IO.Path]::GetTempPath()) ('vm-api-'+[guid]::NewGuid().ToString('N'))
    $null=[IO.Directory]::CreateDirectory($path)
    $form=[Activator]::CreateInstance($d,$i,$null,@($true,$null,$false),$null)
    try {
        $client=$d.GetMethod('ApiProgress',$i).Invoke($form,$null)
        $fixture=Join-Path $path 'app-release-2.16.2-73.apk'
        foreach($case in 'missing','invalid'){
            if($case -eq 'invalid'){[IO.File]::WriteAllText($fixture,'invalid')}
            try {
                $api.GetMethod('PrepareFixture',$i).Invoke($client,@([string](Join-Path $path 'SmartReserve.exe')))
                throw 'Accepted invalid APK'
            } catch {
                if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}
            }
        }
        'OK missing and incorrect fixture refused'
    } finally {
        $form.Dispose()
        [IO.File]::Delete($fixture)
        [IO.Directory]::Delete($path)
    }
}
if($Seed216 -or $CheckUpdate){
    if($env:SR_API_TEST_ID -cnotmatch '^[a-f0-9]{8}$'){throw 'Specify a new SR_API_TEST_ID'}
    $expected="$expected-$env:SR_API_TEST_ID"
    if($Seed216 -and (Test-Path -LiteralPath $labHome)){throw 'Use a fresh lab'}
}
if($labHome -cne (Join-Path $root $expected)){throw 'Unexpected home'}
$store=$shared.GetField('Store',$s).GetValue($null)
if($store -cne (Join-Path $labHome "p-$owner\Win.apk")){throw 'Unexpected owner'}
if(!$r.GetField('Root',$s).GetValue($null).StartsWith("$labHome\runtime-")){throw 'Unexpected runtime'}
"OK $expected and dedicated owner"
function New-Version($code,$name){
    [Activator]::CreateInstance($v,$i,$null,@($code,$name),$null)
}
$old=New-Version 2000073 '2.16.2'
if($CheckUpdate){
    if(!(Test-Path -LiteralPath "$labHome\code.v1") -or (Test-Path -LiteralPath "$labHome\api.pending")){throw 'Incomplete installation'}
    $lock=[IO.File]::Open("$labHome\pilot.lock",'Open','ReadWrite','None')
    try {
        $r.GetField('Selected',$s).SetValue($null,$owner)
        if(!$api.GetMethod('Existing',$s).Invoke($null,$null)){throw 'Missing installation'}
        $actual=$v.GetMethod('Read',$s).Invoke($null,@($store))
        if(!$v.GetMethod('Needed',$i).Invoke($actual,@($old))){throw 'Expected a newer code'}
        if($ManualStore){
            if([IO.File]::ReadAllLines("$store\installer-of-record.properties") -cnotcontains 'ru.yandex.smartreserve=ru.vk.store'){throw 'Expected RuStore installation'}
        } elseif([IO.File]::ReadAllText("$store\installer-of-record.properties") -cne $api.GetField('Origin',$s).GetRawConstantValue()){throw 'Source'}
        $rows=[IO.File]::ReadAllLines("$labHome\restaurants.v1")
        $id=($rows[3] -split "`t")[0]
        if($rows.Length -ne 4 -or $rows[0] -ne 'main' -or $id -cnotmatch '^[a-f0-9]{32}$'){throw 'Profiles'}
        foreach($name in 'Win.apk',"p-$id\Win.apk"){
            if([IO.File]::ReadAllText("$labHome\$name\synthetic.txt") -cne $name){throw 'Profile data'}
            if(Test-Path -LiteralPath "$labHome\$name\library\ru.yandex.smartreserve.apk"){throw 'Leftover link'}
        }
        if([IO.File]::ReadAllText("$labHome\settings.v2") -ne '00:0:55'){throw 'Settings'}
        if(Get-ChildItem -LiteralPath $labHome -Directory | Where-Object {$_.Name -match '^(download|verify|retired)-'}){throw 'Leftover files'}
        $apk=$r.GetMethod('Installed',$s).Invoke($null,@($store))
        $form=[Activator]::CreateInstance($d,$i,$null,@($true,$null,$false),$null)
        try {
            $d.GetMethod('Components',$i).Invoke($form,$null)
            $client=$d.GetMethod('ApiProgress',$i).Invoke($form,$null)
            $api.GetMethod('Verify',$i).Invoke($client,@($apk,$actual))
        } finally {$form.Dispose()}
        "OK update, signature, source, proof, data and settings, code "+$v.GetField('Code',$i).GetValue($actual)
    } finally {
        $shared.GetMethod('ReleaseCode',$s).Invoke($null,$null)
        $lock.Dispose()
    }
    return
}
if($Seed216){
    $r.GetField('Selected',$s).SetValue($null,$owner)
    $r.GetMethod('RequireLayout',$s).Invoke($null,@($labHome))
    $form=[Activator]::CreateInstance($d,$i,$null,@($true,$null,$false),$null)
    $fixture=Join-Path $PSScriptRoot '../../app-release-2.16.2-73.apk'
    $source=[IO.File]::OpenRead((Resolve-Path $fixture).Path)
    try {
        if((Get-FileHash -LiteralPath $fixture).Hash -cne $r.GetField('Local216Hash',$s).GetRawConstantValue()){throw 'Bad fixture'}
        $d.GetMethod('Components',$i).Invoke($form,$null)
        $client=$d.GetMethod('ApiProgress',$i).Invoke($form,$null)
        $api.GetField('version',$i).SetValue($client,$old)
        $api.GetMethod('Verify',$i).Invoke($client,@($source.Name,$old))
        $api.GetMethod('Replace',$i).Invoke($client,@($source,$null,$api.GetField('Fixture',$s).GetRawConstantValue()))
        $shared.GetMethod('ReleaseCode',$s).Invoke($null,$null)
        $bookType=$assembly.GetType('ProfileBook',$true)
        $book=[Activator]::CreateInstance($bookType,$i,$null,@($labHome),$null)
        $bookType.GetMethod('Configure',$i).Invoke($book,@($false,$false,0,55))
        $null=$bookType.GetMethod('Add',$i).Invoke($book,@('B',$null,$null))
        $id=([IO.File]::ReadAllLines("$labHome\restaurants.v1")[3] -split "`t")[0]
        if($id -cnotmatch '^[a-f0-9]{32}$' -or $id -eq $owner){throw 'Invalid restaurant'}
        foreach($name in 'Win.apk',"p-$id\Win.apk"){
            $path=[IO.Directory]::CreateDirectory((Join-Path $labHome $name))
            [IO.File]::WriteAllText((Join-Path $path.FullName 'synthetic.txt'),$name)
        }
        'OK local 2.16.2 verified and installed with two test restaurants'
        # Only this branch both requires and creates a fresh test home.
        $proof=(Get-FileHash -LiteralPath "$labHome\code.v1").Hash
        if(!$VmApi -and $assembly.GetName().Version -ge [version]'0.4.0.2'){
            $jar=$r.GetMethod('Safe',$s).Invoke($null,@("$store\apps\ru.yandex.smartreserve\classes.jar"))
            $original=(Get-FileHash -LiteralPath $jar -ErrorAction Stop).Hash
            $copy=$jar+'.test-backup'
            [IO.File]::Move($jar,$copy)
            try {
                $shared.GetMethod('Verify',$s).Invoke($null,@($false))
                if((Get-FileHash -LiteralPath $jar -ErrorAction Stop).Hash -cne $original -or
                   (Get-FileHash -LiteralPath "$labHome\code.v1" -ErrorAction Stop).Hash -cne $proof){
                    throw 'DEX recovery changed the original code or proof'
                }
                [IO.File]::Delete($r.GetMethod('Safe',$s).Invoke($null,@([string]$copy)))
                'OK rebuilt classes.jar matches installation, proof unchanged'
            } finally {
                $shared.GetMethod('ReleaseCode',$s).Invoke($null,$null)
                if(![IO.File]::Exists($jar)){[IO.File]::Move($copy,$jar)}
            }
        }
        $aborted=[Action]{throw [OperationCanceledException]::new()}
        try {
            $api.GetMethod('UpdateFromStore',$i).Invoke($client,@($aborted,$old))
            throw 'Cancelled installation succeeded'
        } catch {
            if($_.Exception.GetBaseException() -isnot [OperationCanceledException]){throw}
        }
        if((Get-FileHash -LiteralPath "$labHome\code.v1").Hash -ne $proof -or
           !$api.GetMethod('Existing',$s).Invoke($null,$null) -or
           !$old.GetType().GetMethod('Matches',$i).Invoke($old,@($v.GetMethod('Read',$s).Invoke($null,@($store))))){throw 'Rollback failed'}
        foreach($name in 'Win.apk',"p-$id\Win.apk"){
            if([IO.File]::ReadAllText("$labHome\$name\synthetic.txt") -cne $name){throw 'Profile lost'}
        }
        'OK cancelled manual update recovered previous verified package and two restaurants'
        $cache=Join-Path ($r.GetField('Root',$s).GetValue($null)) 'rustore.jks'
        $digest=(Get-FileHash -LiteralPath $cache).Hash
        [IO.File]::WriteAllText($cache,'synthetic corruption')
        $d.GetMethod('Components',$i).Invoke($form,$null)
        if((Get-FileHash -LiteralPath $cache).Hash -ne $digest){throw 'Repair failed'}
        'OK damaged runtime component restored from the verified bundle'
        $cache=$r.GetMethod('Safe',$s).Invoke($null,@([string]$cache))
        if(!$cache.StartsWith("$labHome\runtime-",[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected test cache'}
        $saved=$cache+'.test-backup'
        [IO.File]::Move($cache,$saved)
        try {
            $d.GetMethod('Components',$i).Invoke($form,$null)
            if((Get-FileHash -LiteralPath $cache -ErrorAction Stop).Hash -ne $digest){throw 'Missing file recovery failed'}
            if((Get-FileHash -LiteralPath "$labHome\code.v1").Hash -ne $proof){throw 'Installation changed'}
            foreach($name in 'Win.apk',"p-$id\Win.apk"){
                if([IO.File]::ReadAllText("$labHome\$name\synthetic.txt") -cne $name){throw 'Profile lost during recovery'}
            }
            if((Get-FileHash -LiteralPath $saved -ErrorAction Stop).Hash -ne $digest){throw 'Unexpected backup'}
            [IO.File]::Delete($r.GetMethod('Safe',$s).Invoke($null,@([string]$saved)))
            'OK missing component restored, installation and both restaurants retained'
        } finally {
            if(![IO.File]::Exists($cache)){[IO.File]::Move($saved,$cache)}
        }
        [IO.File]::WriteAllText("$labHome\update-probe.v1",$env:SR_API_TEST_ID)
    } finally {$source.Dispose();$form.Dispose()}
    return
}

function Expect-Rejection([scriptblock]$operation) {
    try { & $operation } catch {
        $ex=$_.Exception.GetBaseException()
        if($ex -is [IO.InvalidDataException] -or $ex -is [OperationCanceledException]){return}
        throw
    }
    throw "Invalid input accepted $operation"
}
$channel=if($VmApi){'VM216'}else{'SharedApi1'}
if([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).Comments -cne $channel){throw 'Wrong channel'}
$update=$assembly.GetType('UpdatePackage',$true)
if($update.GetField('Manifest',$s).GetRawConstantValue() -cne 'update-shared.signed'){throw 'Wrong manifest'}
$menu=[Windows.Forms.ContextMenuStrip]::new()
try {
    $assembly.GetType('DesktopUpdate').GetMethod('AddMenu',$s).Invoke($null,@($menu))
    if($menu.Items.Count -ne 1 -or !$menu.Items[0].Enabled -or $menu.Items[0].Text -notlike '*SR Desktop*'){throw 'Menu'}
} finally {$menu.Dispose()}
$slot=$r.GetMethod('ApiSlot',$s)
$slots=foreach($folder in 'DesktopApi','VMShared216','DesktopApi-abcd1234'){
    foreach($id in 'main','aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'){
        $slot.Invoke($null,@($folder,$id))
    }
}
if(($slots | Sort-Object -Unique).Count -ne 6 -or $slots -contains 'desktop-0ab998f611be438580bb3dc091aad825'){throw 'GMS overlap'}
$layout=$r.GetMethod('RequireLayout',$s)
$trial=Join-Path ([IO.Path]::GetTempPath()) ('Layout-'+[guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($trial)
try {
    foreach($file in 'restaurants.v1','code.v1','layout.v1'){
        [IO.File]::WriteAllText("$trial\$file",'synthetic')
        Expect-Rejection {$layout.Invoke($null,@([string]$trial))}
        if([IO.File]::ReadAllText("$trial\$file") -cne 'synthetic'){throw 'Changed legacy data'}
        [IO.File]::Delete("$trial\$file")
    }
    1..2 | ForEach-Object {$layout.Invoke($null,@([string]$trial))}
    [IO.File]::Delete("$trial\layout.v1")
} finally {if(![IO.Directory]::GetFileSystemEntries($trial).Length){[IO.Directory]::Delete($trial)}}
'OK channel, menu, service slots, legacy refusal and repeat layout'
$cleanup=$api.GetMethod('DisposableFolder',$s)
$suffix='a'*32
foreach($prefix in 'stage','verify','download','retired','unfinished-store'){
    if(!$cleanup.Invoke($null,@("$prefix-$suffix"))){throw 'Missing cleanup type'}
}
foreach($entry in "p-$suffix","runtime-$suffix","stage-$suffix.old","verify-123","download-../$suffix","api.pending"){
    if($cleanup.Invoke($null,@($entry))){throw 'Unsafe cleanup'}
}
'OK transient directory allowlist'
$parse=$api.GetMethod('Parse',$s)
$valid='{"code":"OK","body":{"appId":2063712358,"packageName":"ru.yandex.smartreserve","versionCode":2000073,"versionName":"2.16.2","fileSize":200}}'
$link='{"code":"OK","body":{"appId":2063712358,"versionCode":2000073,"apkUrl":"https://static-m.rustore.ru/file"}}'
function Read-Response($json,$info) {
    $null=$parse.Invoke($null,@([Text.Encoding]::UTF8.GetBytes($json),$info))
}
Read-Response $valid $true
Read-Response $link $false
foreach($bad in '{}','{',$valid.Replace('OK','BAD'),$valid.Replace('smartreserve','wrong'),$valid.Replace('2063','1234'),$valid.Replace(':200}',':0}'),$valid.Replace(':200}',':300000000}')){
    Expect-Rejection {Read-Response $bad $true}
}
foreach($bad in 'http://static-m.rustore.ru','https://static-m.rustore.ru:444','https://a@static-m.rustore.ru','https://static-m.rustore.ru.invalid'){
    Expect-Rejection {Read-Response $link.Replace('https://static-m.rustore.ru',$bad) $false}
}
$facts="VERIFIED`t1`nPACKAGE`tru.yandex.smartreserve`nVERSIONCODE`t2000073`nVERSIONNAME`t2.16.2`nSIGNER`taca405ded8b25cb2e8c6da69425d2b4307d087c1276fc06ad5942731ccc51dba"
$check=$api.GetMethod('CheckFacts',$s)
$check.Invoke($null,@($facts,$old))
foreach($bad in $facts.Replace('aca4','bcd4'),$facts.Replace('smartreserve','other'),$facts.Replace('2000073','2000074'),$facts.Replace('2.16','2.17'),$facts.Replace("VERIFIED`t1","VERIFIED`t0"),"$facts`nVERIFIED`t1"){
    Expect-Rejection {$check.Invoke($null,@($bad,$old))}
}
$needed=$v.GetMethod('Needed',$i)
if($needed.Invoke($old,@($old)) -or $needed.Invoke($old,@((New-Version 2000074 '2.17.0')))){throw 'Downgrade'}
foreach($length in 2,4,3){
    $cancel=[Threading.CancellationToken]::new($length -eq 3)
    $from=[IO.MemoryStream]::new([byte[]](1,2,3))
    Expect-Rejection {$api.GetMethod('Copy',$s).Invoke($null,@($from,[IO.Stream]::Null,[long]$length,$true,$cancel,$null))}
}
'OK metadata, host, signature, duplicate, version, downgrade, overflow, interruption and cancellation'

Add-Type -AssemblyName System.IO.Compression
$bundle=[IO.Compression.ZipArchive]::new([TestPackage]::Payload($assembly),[IO.Compression.ZipArchiveMode]::Read)
try {
    $list=Join-Path $PSScriptRoot '../build/winapk-110-review/SmartReserve-110-Push3/trial.sha256'
    if((Get-FileHash -LiteralPath $list).Hash -ne 'ecb235b957ea5204ae3b318a9316f17d862890ad36285dceaebf53aabb0034cd'){throw 'Unexpected reference'}
    $downloadStore=[bool]$assembly.GetType('StoreDownload')
    if($downloadStore -eq [bool]$VmApi){throw 'Unexpected manual store downloader'}
    $names=@([IO.File]::ReadAllLines($list) | ForEach-Object {$_.Substring(66)} | Where-Object {$_ -cne 'RuStore.apk'})
    $index=0
    foreach($entry in $bundle.Entries){
        if($entry.FullName -cne $names[$index++]){throw 'Unexpected component'}
    }
    $apks=@($bundle.Entries | Where-Object {$_.FullName -like '*.apk'} | ForEach-Object {$_.FullName})
    if($bundle.Entries.Count -ne $names.Count -or $apks.Count -ne 1 -or
       $apks[0] -cne 'Win.apk/bin/aosp/framework-res-34.apk'){throw 'Unexpected APK payload'}
} finally {$bundle.Dispose()}
$zipfile=[IO.Path]::GetTempFileName()
$form=[Activator]::CreateInstance($d,$i,$null,@($true,$null,$false),$null)
try {
    $bundle=[IO.Compression.ZipArchive]::new([IO.File]::OpenWrite($zipfile),[IO.Compression.ZipArchiveMode]::Create)
    try {
        $null=$bundle.CreateEntry('base.apk')
        $null=$bundle.CreateEntry('split_config.apk')
    } finally {$bundle.Dispose()}
    $client=$d.GetMethod('ApiProgress',$i).Invoke($form,$null)
    Expect-Rejection {$api.GetMethod('Extract',$i).Invoke($client,@($zipfile,($zipfile+'.apk')))}
    if(Test-Path -LiteralPath ($zipfile+'.apk')){throw 'Unexpected extraction'}
} finally {$form.Dispose();[IO.File]::Delete($zipfile)}
'OK payload and split rejection'
# Simulate power loss between owner replacement and commit. Use only a new scratch home.
$sandbox=Join-Path ([IO.Path]::GetTempPath()) ('Api-'+[guid]::NewGuid().ToString('N'))
$target=Join-Path $sandbox "p-$owner\Win.apk"
$pending=Join-Path $sandbox api.pending
$backup=Join-Path $pending old
$r.GetField('BaseHome',$s).SetValue($null,$sandbox)
$shared.GetField('Store',$s).SetValue($null,$target)
if($api.GetProperty('Store',$s).GetValue($null) -cne $target -or
   $api.GetProperty('Pending',$s).GetValue($null) -cne $pending -or
   $api.GetProperty('Proof',$s).GetValue($null) -cne "$sandbox\code.v1"){throw 'Isolation failure'}
$null=[IO.Directory]::CreateDirectory($backup)
$null=[IO.Directory]::CreateDirectory($target)
$names='classes.jar','installed_apps.json','app.apk','installer-of-record.properties'
foreach($name in $names){
    [IO.File]::WriteAllText("$backup\$name",'old')
    [IO.File]::WriteAllText("$target\$name",'partial')
}
[IO.File]::WriteAllText("$pending\proof",'good')
[IO.File]::WriteAllText("$sandbox\code.v1",'broken')
[IO.File]::WriteAllText("$sandbox\restaurants.v1",'saved')
[IO.File]::WriteAllText("$target\cache.jsa",'cache')
[IO.File]::SetAttributes("$target\cache.jsa",[IO.FileAttributes]::ReadOnly)
1..2 | ForEach-Object {$api.GetMethod('Recover',$s).Invoke($null,$null)}
foreach($name in $names){
    if([IO.File]::ReadAllText("$target\$name") -ne 'old'){throw 'Incomplete rollback'}
    [IO.File]::Delete("$target\$name")
}
if([IO.File]::ReadAllText("$sandbox\code.v1") -ne 'good' -or [IO.File]::ReadAllText("$sandbox\restaurants.v1") -ne 'saved'){throw 'Rollback'}
[IO.File]::Delete("$sandbox\code.v1")
[IO.File]::Delete("$sandbox\restaurants.v1")
[IO.Directory]::Delete($target)
[IO.Directory]::Delete((Split-Path $target))
$panelType=$assembly.GetType('ProfilePanel',$true)
$bookType=$assembly.GetType('ProfileBook',$true)
$book=[Activator]::CreateInstance($bookType,$i,$null,@([string]$sandbox),$null)
$stateType=$panelType.GetConstructors($i)[0].GetParameters()[1].ParameterType
$status=[Management.Automation.LanguagePrimitives]::ConvertTo({param($item) 'test'},$stateType)
foreach($zoom in 1,1.25,1.5,2){
    $panel=[Activator]::CreateInstance($panelType,$i,$null,@($book,$status,[single]$zoom),$null)
    try {
        $button=$panelType.GetField('updateButton',$i).GetValue($panel)
        foreach($available in $false,$true,$false){
            $panelType.GetMethod('SetUpdateAvailable',$i).Invoke($panel,@($available))
            $panelType.GetMethod('Rebuild',$i).Invoke($panel,$null)
            if($button.Visible -ne $available){throw "Unexpected icon visibility at $zoom"}
        }
    } finally {$panel.Dispose()}
}
'OK update icon hidden, shown and hidden after rebuild at 100-200%'
[IO.File]::Delete("$sandbox\restaurants.v1")
$configure=$r.GetMethod('ConfigureFramework',$s)
if(!$VmApi -and $assembly.GetName().Version -ge [version]'0.4.0.1'){
    $expectedCache=Join-Path $sandbox ('cds-'+[IO.Path]::GetFileName($r.GetField('Root',$s).GetValue($null)))
    $starts=foreach($profile in $owner,'main',('a'*32)){
        $start=$r.GetMethod('StartFor',$s).Invoke($null,@([string]$profile,'synthetic.apk'))
        if($start.EnvironmentVariables['WINAPK_CDS_DIR']){throw 'Unexpected cache for unconfigured child'}
        $null=$configure.Invoke($null,@($start))
        if($start.EnvironmentVariables['WINAPK_CDS_DIR'] -cne $expectedCache){throw 'Unexpected cache directory'}
        $start
    }
    foreach($key in 'LOCALAPPDATA','SR_PROBE_PROFILE','WEBVIEW2_USER_DATA_FOLDER'){
        if(@($starts | ForEach-Object {$_.EnvironmentVariables[$key]} | Sort-Object -Unique).Count -ne 3){throw "Shared $key"}
    }
    if(@($starts | ForEach-Object {$_.EnvironmentVariables['MACAPK_JVM_OPTS']} | Sort-Object -Unique).Count -ne 1){throw 'JVM mismatch'}
    [IO.Directory]::Delete($expectedCache)
    'OK common framework cache, separate data, GMS and WebView paths'
}
[IO.Directory]::Delete($sandbox)
'OK interrupted transaction, idempotent recovery, proof and restaurants'
