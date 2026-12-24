param([Parameter(Mandatory=$true)][string]$TestExe,[object]$AccountFrame)
$ErrorActionPreference='Stop'
if(!('TestPackage' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'TestPackage.cs') }
$assembly=[TestPackage]::Open((Resolve-Path -LiteralPath $TestExe).Path)
$flags=[Reflection.BindingFlags]'Instance,NonPublic'
$opType=$assembly.GetType('Desktop+StoreOperation',$true)
$candidate=$opType.GetMethod('Candidate',$flags)
if(!$candidate){throw 'Expected Pilot with store discovery'}
$retry=$assembly.GetType('Desktop',$true).GetMethod('RetryClosedLink',[Reflection.BindingFlags]'Static,NonPublic')
if(!$retry){throw 'Missing update retry policy'}
foreach($case in @(
    @(2000077,$false,$false,'uia_refused',-1,26,$true),
    @(0,$false,$false,'uia_refused',-1,26,$false),
    @(2000077,$true,$false,'uia_refused',-1,26,$false),
    @(2000077,$false,$true,'uia_refused',-1,26,$false),
    @(2000077,$false,$false,'card_wait',-1,26,$false),
    @(2000077,$false,$false,'uia_refused',5,26,$false),
    @(2000077,$false,$false,'uia_refused',-1,18,$false),
    @(2000077,$false,$false,'uia_refused',-1,30,$false)
)){
    if($retry.Invoke($null,$case[0..5]) -ne $case[6]){throw 'Unexpected retry decision'}
}
'OK: retry only for a closed unexpired original link before download or installer start'
$empty=$assembly.GetType('Desktop',$true).GetMethod('RetryEmptyScreen',[Reflection.BindingFlags]'Static,NonPublic')
# WinWin10 reported a flat frame 45,051 ms after the first window opened.
foreach($case in @(
    @(2000077,45051L,$false,$false,0,'flat_samples',$true),
    @(2000077,44999L,$false,$false,0,'flat_samples',$false),
    @(0,45051L,$false,$false,0,'flat_samples',$false),
    @(2000077,45051L,$true,$false,0,'flat_samples',$false),
    @(2000077,45051L,$false,$true,0,'flat_samples',$false),
    @(2000077,45051L,$false,$false,2,'flat_samples',$false),
    @(2000077,45051L,$false,$false,0,'welcome',$false),
    @(2000077,45051L,$false,$false,0,'card_mismatch',$false),
    @(2000077,45051L,$false,$false,0,'capture_failed',$false)
)){
    if($empty.Invoke($null,$case[0..5]) -ne $case[6]){throw 'Unexpected empty screen retry decision'}
}
'OK: WinWin10 first screen timeout, no retry after interaction or on other screens'
foreach($discover in @($true,$false)){
    $start=[Diagnostics.ProcessStartInfo]::new()
    $start.EnvironmentVariables.Remove('SR_STORE_DISCOVER')
    if($discover){$start.EnvironmentVariables['SR_STORE_DISCOVER']='1'}
    $op=[Activator]::CreateInstance($opType,$flags,$null,@($start,77,'2.20.0'),$null)
    $key=$start.EnvironmentVariables['SR_STORE_OPERATION']
    $gate=[Threading.Semaphore]::OpenExisting($key+'.write')
    $map=[IO.MemoryMappedFiles.MemoryMappedFile]::OpenExisting($key)
    $view=$map.CreateViewAccessor()
    try {
        if($gate.WaitOne(0) -eq $discover){throw 'Wrong writer permit'}
        foreach($case in @(
            @(6,78,'2.21.0',102,$true),
            @(6,78,'2.21.0',0,$false),
            @(2,78,'2.21.0',102,$false),
            @(4,78,'2.21.0',102,$false),
            @(6,77,'2.20.0',102,$false),
            @(7,77,'2.20.0',102,$false),
            @(7,76,'2.19.0',102,$false),
            @(7,78,'2.21.0',102,$false),
            @(6,76,'2.19.0',102,$false),
            @(6,79,'2..22',102,$false)
        )){
            $view.Write(4,[int]$case[3])
            $view.Write(8,[int]$case[0])
            $view.Write(16,[int]$case[1])
            $bytes=[Text.Encoding]::Unicode.GetBytes($case[2].PadRight(28,[char]0))
            for($i=0;$i -lt 56;$i++){ $view.Write(64+$i,[byte]$bytes[$i]) }
            $ok=$false
            try {
                $offer=$candidate.Invoke($op,@(77))
                if($offer.GetType().GetField('Name',$flags).GetValue($offer) -ne $case[2]){throw 'Wrong name'}
                $ok=$true
            } catch {
                if($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]){throw}
            }
            if($ok -ne ($discover -and $case[4])) {throw 'Wrong candidate decision'}
            $none=$opType.GetMethod('NoNewerPackage',$flags).Invoke($op,@(77))
            if($none -ne ($discover -and $case[0] -eq 7 -and $case[1] -le 77)){throw 'Wrong current package decision'}
        }
    } finally {
        $view.Dispose()
        $map.Dispose()
        $gate.Dispose()
        $op.Dispose()
    }
}
'OK: only a newer valid discovery result, no writer permit'
if($null -ne $AccountFrame){
    # In-memory 360x800 fixture. Only the card header and VK ID heading are needed.
    $identify=$assembly.GetType('Desktop',$true).GetMethod('IdentifyStore',[Reflection.BindingFlags]'Static,NonPublic')
    $copy=$AccountFrame.Clone()
    try {
        foreach($point in @(@(0,0),@(110,130),@(80,350))){
            $x,$y=$point
            $pixel=$copy.GetPixel($x,$y)
            if($x){$copy.SetPixel($x,$y,[Drawing.Color]::FromArgb($pixel.R -bxor 1,$pixel.G,$pixel.B))}
            $frame=$identify.Invoke($null,@($copy,$false))
            $kind=$frame.GetType().GetField('Kind',$flags).GetValue($frame)
            $result=$frame.GetType().GetField('Result',$flags).GetValue($frame)
            if(!$x -and ($kind -ne 5 -or $result -ne 'open_under_account')){throw 'Expected Open under VK ID'}
            if($x -and $kind -ne 0){throw 'Changed card or heading accepted'}
            $copy.SetPixel($x,$y,$pixel)
        }
    } finally {$copy.Dispose()}
    'OK: Open under VK ID, changed card and changed heading rejected'
}
