param([switch]$Profiles,[switch]$Logs,[switch]$Feedback,[string]$TestExe,[switch]$TestNotification)
$ErrorActionPreference='Stop'
$folder=if($Feedback){'SR-Desktop'}elseif($Logs){'DesktopProfilesLogs'}elseif($Profiles){'DesktopProfiles'}else{'Desktop'}
if (!$TestExe) { $TestExe=Join-Path $PSScriptRoot "../build/winapk-110-review/$folder/SmartReserve.exe" }
$exe=(Resolve-Path -LiteralPath $TestExe).Path
if(!('TestPackage' -as [type])) {Add-Type -Path (Join-Path $PSScriptRoot 'TestPackage.cs')}
$assembly=[TestPackage]::Open($exe)
if([Diagnostics.FileVersionInfo]::GetVersionInfo($exe).ProductName -ne 'SR Desktop'){throw 'Unexpected product name'}
if($Profiles -or $Feedback -or $Logs) {
    $key=$assembly.GetManifestResourceStream('update-key')
    $helper=$assembly.GetManifestResourceStream('update-helper')
    if(!$key -or !$helper -or $helper.Length -lt 1024){throw 'Missing updater'}
    $reader=[IO.StreamReader]::new($key)
    try {
        $xml=$reader.ReadToEnd()
        if($xml -cne [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update-public.xml')) -or $xml.Contains('<D>')){throw 'Unexpected signing key'}
        if($assembly.GetName().Version.ToString() -ne [Diagnostics.FileVersionInfo]::GetVersionInfo($exe).FileVersion){throw 'Version mismatch'}
    } finally {$reader.Dispose();$helper.Dispose()}
    'Update helper, public key and version passed'
}
$type=$assembly.GetType('Desktop')
$check=$type.GetMethod('Check',[Reflection.BindingFlags]'Static,NonPublic')
foreach($case in @(@($true,$true,3GB,$true,$true),@($false,$true,3GB,$false,$false),@($true,$false,3GB,$true,$false),@($true,$true,1GB,$true,$false),@($true,$true,1GB,$false,$true))){
$pass=$true
try{$check.Invoke($null,@($case[0],$case[1],[long]$case[2],$case[3]))}catch{if($_.Exception.InnerException -isnot [IO.InvalidDataException]){throw};$pass=$false}
if($pass -ne $case[4]){throw 'compatibility'}
}
'Compatibility cases passed'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$staticFlags=[Reflection.BindingFlags]'Static,NonPublic'
$branding=$assembly.GetType('Desktop+Branding',$true)
$appIcon=$branding.GetField('App',$staticFlags).GetValue($null)
$trayIcon=$branding.GetField('Tray',$staticFlags).GetValue($null)
$fileIcon=[Drawing.Icon]::ExtractAssociatedIcon($exe)
try {
    foreach($candidate in @($fileIcon,$appIcon,$trayIcon)) {
        $bitmap=$candidate.ToBitmap()
        try {
            $gold=$bitmap.GetPixel([int]($bitmap.Width*0.2),[int]($bitmap.Height*0.65))
            if($gold.R -lt 200 -or $gold.G -lt 115 -or $gold.B -gt 120){throw 'Missing SmartReserve logo'}
        } finally {$bitmap.Dispose()}
    }
} finally {$fileIcon.Dispose()}
'EXE, window and tray icons passed'
if($TestNotification) {
    $tray=[Windows.Forms.NotifyIcon]::new()
    try {
        $tray.Icon=$trayIcon
        $tray.Text='SmartReserve'
        $tray.Visible=$true
        $send=$assembly.GetType('Push110').GetMethod('BrandedBanner',$staticFlags)
        if(!$send.Invoke($null,@($tray,'SmartReserve','Проверка значка уведомлений'))){throw 'Shell rejected banner'}
        'Windows accepted custom notification icon'
        $watch=[Diagnostics.Stopwatch]::StartNew()
        while($watch.ElapsedMilliseconds -lt 6000){
            [Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 50
        }
    } finally {$tray.Dispose()}
}
$ctor=$type.GetConstructor($flags,$null,[type[]]@([bool],[string],[bool]),$null)
$legacy=$type.GetConstructor($flags,$null,[type[]]@([bool]),$null)
if($Profiles -and !$ctor){throw 'Missing profile splash constructor'}
foreach($scale in @(1.0,1.25,1.5,2.0)){
    if($Profiles) {
        $name='Ш'*32
        $switch=$ctor.Invoke(@($true,$name,$false))
        $image=[Drawing.Bitmap]::new([int](560*$scale),[int](396*$scale))
        try {
            if($switch.Icon -ne $appIcon){throw 'Installer icon mismatch'}
            $type.GetField('scale',$flags).SetValue($switch,[single]$scale)
            $switch.ClientSize=$image.Size
            $switch.DrawToBitmap($image,$switch.ClientRectangle)
            if($type.GetField('status',$flags).GetValue($switch) -ne 'Переключаемся на профиль'){throw 'Unexpected switch text'}
            if($type.GetField('profileCaption',$flags).GetValue($switch) -ne "«$name»"){throw 'Missing profile name'}
            $ink=0
            for($x=0;$x -lt $image.Width;$x++) {
                if($image.GetPixel($x,[int](247*$scale)).R -lt 160){$ink++}
            }
            if($ink -lt 32){throw "Profile name missing at scale $scale"}
        } finally {$image.Dispose(); $switch.Dispose()}
    }
    $form=if($ctor){$ctor.Invoke(@($true,$null,$false))}else{$legacy.Invoke(@($true))}
    try {
        $type.GetField('scale',$flags).SetValue($form,[single]$scale)
        $form.ClientSize=New-Object Drawing.Size ([int](560*$scale)),([int](396*$scale))
        $type.GetMethod('ShowSetup',$flags).Invoke($form,$null)
        $button=$type.GetField('install',$flags).GetValue($form)
        $rules=$type.GetField('rules',$flags).GetValue($form)
        if(!$button.Enabled -or $form.Controls.Count -ne 2 -or $button.Text -ne 'Установить'){throw 'single action'}
        if($rules.Text -ne 'Нажимая «Установить», вы принимаете правила RuStore.'){throw 'unexpected first-run notice'}
        if($type.GetField('approved',$flags).GetValue($form)){throw 'installation before click'}
        if($rules.LinkArea.Length -lt 1 -or $rules.Right -gt $form.ClientSize.Width -or $rules.Bottom -gt $form.ClientSize.Height -or $rules.Top -le $button.Bottom){throw "setup layout $scale"}
        $action=$type.GetMethod('ShowStoreAction',$flags)
        if($action){
            $rules.Hide()
            $action.Invoke($form,$null)
            if($button.Text -cne 'Понятно' -or $button.Top -lt 240*$scale -or
                $button.Bottom -ge $form.ClientSize.Height -or $button.Right -gt $form.ClientSize.Width){
                throw "Manual store layout $scale"
            }
        }
    } finally {$form.Dispose()}
}
'Consent and layout cases passed'
$parent=$type.GetNestedType("StoreHost",[Reflection.BindingFlags]'NonPublic')
if($assembly.GetType('RuStoreApi')) {
    $vmApi=[bool]$assembly.GetType('RuStoreApi').GetMethod('PrepareFixture',40)
    if([bool]$parent -eq $vmApi -or [bool]$action -eq $vmApi -or $type.GetNestedType('StoreAutomation',32)){
        throw 'Unexpected manual store configuration'
    }
} elseif(!$parent){throw 'Missing store host'}
if($parent){
$window=[Activator]::CreateInstance($parent,$true)
try {
    if($window.Opacity -ne 0 -or $window.ShowInTaskbar -or $window.ClientSize.Width -ne 360 -or $window.ClientSize.Height -ne 800) {
        throw 'Unexpected RuStore host'
    }
    $hidden=$parent.GetProperty("ShowWithoutActivation",$flags)
    if(!$hidden.GetValue($window,$null)){throw 'Store can take focus'}
} finally {$window.Dispose()}
'Store host defaults passed'
}
Add-Type -AssemblyName System.IO.Compression
$payload=[IO.Compression.ZipArchive]::new([TestPackage]::Payload($assembly),[IO.Compression.ZipArchiveMode]::Read)
try {
    $native=$payload.GetEntry('Win.apk/Win.apk.exe')
    if(!$native -or $native.Length -gt 16MB){throw 'unexpected helper'}
    $stream=$native.Open()
    $buf=[IO.MemoryStream]::new()
    try {
        $stream.CopyTo($buf)
        $strings=[Text.Encoding]::Unicode.GetString($buf.ToArray())
        foreach($phrase in @('SR Desktop запросит подтверждение перед каждой установкой.','находить устройства поблизости','устройствах Bluetooth','Не разрешать','Разрешить','записывать звук','доступ к фото и видео')) {
            if(!$strings.Contains($phrase)){throw "Missing permission text $phrase"}
        }
    } finally {$stream.Dispose();$buf.Dispose()}
} finally {$payload.Dispose()}
'Russian permission strings in packaged helper passed'
$trial=$assembly.GetType("Trial110")
$sampleHome=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$trial.GetField("BaseHome",[Reflection.BindingFlags]"Static,NonPublic").SetValue($null,[string]$sampleHome)
$launch=$trial.GetMethod("Launch",[Reflection.BindingFlags]"Static,NonPublic")
$tablet=$launch.Invoke($null,@('sample.apk'))
$storeStart=$launch.Invoke($null,[object[]]@(,$null))
if($tablet.EnvironmentVariables['WINAPK_PHONE_SIZE'] -ne '1280x800' -or $storeStart.EnvironmentVariables.ContainsKey('WINAPK_PHONE_SIZE')){throw 'tablet size leaked to store or not set'}
'Tablet launch settings passed'
if($tablet.EnvironmentVariables['SR_DESKTOP_MODEL'] -ne 'Windows' -or $storeStart.EnvironmentVariables.ContainsKey('SR_DESKTOP_MODEL')){throw 'Unexpected device model'}
'Model selected for SmartReserve only'
$select=$trial.GetMethod("Installed",[Reflection.BindingFlags]"Static,NonPublic")
$dir=Join-Path ([IO.Path]::GetTempPath()) ("Пробный профиль "+[guid]::NewGuid().ToString('N'))
$lib=Join-Path $dir library
[void][IO.Directory]::CreateDirectory($lib)
$record=Join-Path $dir installer-of-record.properties
$package=Join-Path $lib sample.package
$apk=Join-Path $lib sample.apk
try {
    [IO.File]::WriteAllText($package,'ru.yandex.smartreserve')
    [IO.File]::WriteAllText($apk,'synthetic')
    $api=$assembly.GetType('RuStoreApi')
    foreach($store in 'other','ru.vk.store') {
        [IO.File]::WriteAllText($record,"ru.yandex.smartreserve=$store")
        $result=$select.Invoke($null,@([string]$dir))
        if($api){if($null -ne $result){throw 'Foreign API installation'};continue}
        if(($store -eq 'other' -and $null -ne $result) -or ($store -eq 'ru.vk.store' -and $result -ne $apk)){throw 'installer'}
    }
    'Package selection passed'
} finally {
    foreach($file in @($record,$package,$apk)){[IO.File]::Delete($file)}
    [IO.Directory]::Delete($lib)
    [IO.Directory]::Delete($dir)
}
