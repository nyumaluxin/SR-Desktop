param([Parameter(Mandatory=$true)][string]$TestExe)
$ErrorActionPreference='Stop'
if(!('TestPackage' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot 'TestPackage.cs')}
$assembly=[TestPackage]::Open((Resolve-Path -LiteralPath $TestExe).Path)
$flags=[Reflection.BindingFlags]'Static,NonPublic'
$instance=[Reflection.BindingFlags]'Instance,NonPublic'
$runtime=$assembly.GetType('Trial110',$true)
$shared=$assembly.GetType('SharedProbe',$true)
$desktop=$assembly.GetType('Desktop',$true)
$base=$runtime.GetField('BaseHome',$flags)
if($base.GetValue($null) -ne (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'SmartReserveLab\VM216Test')){
    throw 'Expected the isolated VM build'
}
$root=Join-Path ([IO.Path]::GetTempPath()) ('vm216-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
$base.SetValue($null,[string]$root)
$owner=$shared.GetField('Owner',$flags).GetRawConstantValue()
$runtime.GetField('Selected',$flags).SetValue($null,$owner)
$store=$shared.GetField('Store',$flags).GetValue($null)
if($store -ne (Join-Path $root "p-$owner\Win.apk")){throw 'Unexpected store folder'}
$null=New-Item -ItemType Directory -Path $store
$desktop.GetField('PackagePath',$flags).SetValue($null,[string](Join-Path $root 'SmartReserve.exe'))
$form=[Activator]::CreateInstance($desktop,$instance,$null,@($true,$null,$false),$null)
try {
    foreach($case in 'missing','wrong','existing'){
        if($case -eq 'wrong'){[IO.File]::WriteAllText((Join-Path $root 'app-release-2.16.2-73.apk'),'dummy')}
        if($case -eq 'existing'){[IO.File]::WriteAllText((Join-Path $store 'installed_apps.json'),'keep')}
        try {
            $desktop.GetMethod('PrepareVm216',$instance).Invoke($form,$null)
            throw 'Unexpected setup success'
        } catch {
            if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}
        }
        if(Test-Path (Join-Path $store 'library')){throw 'Unexpected install'}
        if(Test-Path (Join-Path $store 'vm216.pending')){throw 'Unexpected pending setup'}
    }
    if([IO.File]::ReadAllText((Join-Path $store 'installed_apps.json')) -ne 'keep'){throw 'Changed existing store'}
    'OK: missing or invalid local APK refused, existing store preserved'
} finally {$form.Dispose()}
