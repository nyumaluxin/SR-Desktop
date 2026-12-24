param([Parameter(Mandatory=$true)][string]$TestExe,[string]$Preview)
$ErrorActionPreference='Stop'
$oldId=$env:SR_API_TEST_ID
$oldOffline=$env:SR_API_TEST_OFFLINE
$env:SR_API_TEST_ID=[guid]::NewGuid().ToString('N').Substring(0,8)
$env:SR_API_TEST_OFFLINE='1'
function Read-Field($name){$d.GetField($name,$i).GetValue($form)}
function Wait-Form([scriptblock]$done,[int]$seconds=90){
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        if((Read-Field failed) -and !(Read-Field closing)){throw (Read-Field hint)}
        if(& $done){return}
        Start-Sleep -Milliseconds 50
    } while($timer.Elapsed.TotalSeconds -lt $seconds)
    throw "Timeout $(Read-Field status)"
}
try {
    if(!('TestPackage' -as [type])){Add-Type -Path (Join-Path $PSScriptRoot TestPackage.cs)}
    $asm=[TestPackage]::Open((Resolve-Path -LiteralPath $TestExe).Path)
    $s=[Reflection.BindingFlags]'Static,NonPublic'
    $i=[Reflection.BindingFlags]'Instance,NonPublic'
    $d=$asm.GetType('Desktop',$true)
    $r=$asm.GetType('Trial110',$true)
    $shared=$asm.GetType('SharedProbe',$true)
    $root=$r.GetField('BaseHome',$s).GetValue($null)
    $expected=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "SmartReserveLab\DesktopApi-$env:SR_API_TEST_ID"
    if($root -cne $expected -or (Test-Path -LiteralPath $root)){throw 'Expected a fresh test home'}
    $r.GetMethod('RequireLayout',$s).Invoke($null,@($root))
    $storeFile=Join-Path $r.GetField('Root',$s).GetValue($null) 'RuStore.apk'
    $r.GetField('Selected',$s).SetValue($null,$shared.GetField('Owner',$s).GetRawConstantValue())
    foreach($attempt in 1,2,3){
        $form=[Activator]::CreateInstance($d,$i,$null,@($false,$null,$false),$null)
        try {
            $form.Show()
            Wait-Form {Read-Field setup}
            $button=Read-Field install
            $button.PerformClick()
            Wait-Form {Read-Field awaitingStore}
            if($attempt -le 2 -and (Test-Path -LiteralPath $storeFile)){throw 'RuStore fetched before confirmation'}
            if(!$button.Visible -or $button.Text -cne 'Понятно' -or (Read-Field host) -or
                (Test-Path "$root\store.pending")){throw "Unexpected store state attempt=$attempt visible=$($button.Visible) disposed=$($form.IsDisposed) caption=$($button.Text) host=$([bool](Read-Field host)) pending=$(Test-Path "$root\store.pending")"}
            "OK $attempt prompt before store"
            if($attempt -eq 1 -and $Preview){
                $bmp=[Drawing.Bitmap]::new($form.Width,$form.Height)
                try {$form.DrawToBitmap($bmp,$form.ClientRectangle);$bmp.Save($Preview,[Drawing.Imaging.ImageFormat]::Png)}
                finally {$bmp.Dispose()}
            }
            if($attempt -eq 2){
                $button.PerformClick()
                Wait-Form {(Read-Field host).Opacity -eq 1} 300
                if(!(Test-Path -LiteralPath $storeFile)){throw 'Missing approved store download'}
                'OK manual RuStore visible'
            }
        } finally {
            $form.Close()
            Wait-Form {-not (Read-Field busy)} 35
            $form.Dispose()
        }
    }
    if(Test-Path "$root\store.pending"){throw 'Interrupted installation was not recovered'}
    "OK cancel, restart and recovery in DesktopApi-$env:SR_API_TEST_ID"
} finally {
    $env:SR_API_TEST_ID=$oldId
    $env:SR_API_TEST_OFFLINE=$oldOffline
}
