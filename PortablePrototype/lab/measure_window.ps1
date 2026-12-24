param([Parameter(Mandatory=$true)][string]$TestExe,[Parameter(Mandatory=$true)][string]$LabId,
      [switch]$CompareSize)
# A/B test of the foreground JVM. Only use an unoccupied, synthetic SessionProbe home.
$ErrorActionPreference='Stop'
if($LabId -cnotmatch '^[0-9a-f]{8}$'){throw 'Bad lab id'}
$env:SR_API_TEST_ID=$LabId
Add-Type -Path (Join-Path $PSScriptRoot TestPackage.cs)
Add-Type -AssemblyName System.Windows.Forms
$asm=[TestPackage]::Open((Resolve-Path -LiteralPath $TestExe).Path)
$s=[Reflection.BindingFlags]'Static,NonPublic'
$i=[Reflection.BindingFlags]'Instance,NonPublic'
$trial=$asm.GetType('Trial110',$true)
$desktop=$asm.GetType('Desktop',$true)
$shared=$asm.GetType('SharedProbe',$true)
$bookType=$asm.GetType('ProfileBook',$true)
$root=$trial.GetField('BaseHome',$s).GetValue($null)
if($root -cne (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "SmartReserveLab\DesktopApi-$LabId")){throw 'Unexpected home'}
function Get-LabPath([string]$name){$trial.GetMethod('Safe',$s).Invoke($null,@([string](Join-Path $root $name)))}
if([IO.File]::ReadAllText((Get-LabPath 'session-probe.v1')) -cne $LabId -or
   [IO.File]::ReadAllText((Get-LabPath 'restaurants.v1')) -cnotmatch "\Amain\r?\n0\r?\nmain\tA(\r?\n[a-f0-9]{32}\tB)?(\r?\n)?\z"){throw 'Unexpected profiles'}
$lock=[IO.File]::Open((Get-LabPath 'pilot.lock'),'Open','ReadWrite','None')
try {
    $owner=$shared.GetField('Owner',$s).GetRawConstantValue()
    $trial.GetField('Selected',$s).SetValue($null,$owner)
    if(!$asm.GetType('RuStoreApi',$true).GetMethod('Existing',$s).Invoke($null,$null)){throw 'Not installed'}
    $store=$shared.GetField('Store',$s).GetValue($null)
    $app=$trial.GetMethod('Installed',$s).Invoke($null,@($store))
    $book=[Activator]::CreateInstance($bookType,$i,$null,@($root),$null)
    $item=$bookType.GetMethod('Find',$i).Invoke($book,@('main'))
    $variant='compact'
    if(!$CompareSize){
        $folder='verify-'+[guid]::NewGuid().ToString('N')
        $null=[IO.Directory]::CreateDirectory((Join-Path $root $folder))
        $cache=Get-LabPath $folder
        $variant='small'
    }
    $modes=@('base',$variant,$variant,'base','base',$variant)
    foreach($mode in $modes){
        $start=$trial.GetMethod('StartFor',$s).Invoke($null,@('main',$app))
        $trial.GetMethod('ConfigureFramework',$s).Invoke($null,@($start))
        if($mode -eq 'small'){
            $start.EnvironmentVariables['MACAPK_JVM_OPTS']='-Xms32m -XX:MinHeapFreeRatio=10 -XX:MaxHeapFreeRatio=20'
            $start.EnvironmentVariables['WINAPK_CDS_DIR']=$cache
        }
        $archive=$start.EnvironmentVariables['WINAPK_CDS_DIR']
        if(!(Get-ChildItem -LiteralPath $archive -Filter '*.jsa')){
            if($CompareSize){throw 'Use a prepared SessionProbe lab'}
            $argsBefore=$start.Arguments
            $start.Arguments='--data "'+$cache+'\scratch" --cds-prepare'
            $job=$asm.GetType('StoreJob',$true).GetMethod('Start',$s).Invoke($null,@($start))
            try {
                $prepare=$job.GetType().GetField('Child',$i).GetValue($job)
                if(!$prepare.WaitForExit(120000) -or $prepare.ExitCode){throw 'Archive preparation failed'}
            } finally {$job.Dispose()}
            $start.Arguments=$argsBefore
        }
        $frame=[Windows.Forms.Form]::new()
        # Only vary the host client area. Leave density, launch size and JVM options unchanged.
        $size=if($mode -eq 'compact'){[Drawing.Size]::new(1024,640)}else{[Drawing.Size]::new(1280,800)}
        $frame.ClientSize=$size
        $frame.Text='SR Desktop test'
        $start.EnvironmentVariables['WINAPK_EMBED_PARENT']=$frame.Handle.ToInt64().ToString()
        $start.RedirectStandardError=$true
        $start.RedirectStandardOutput=$true
        $shared.GetMethod('Attach',$s).Invoke($null,@($item,$start,$false))
        $p=$null
        try {
            $clock=[Diagnostics.Stopwatch]::StartNew()
            $p=[Diagnostics.Process]::Start($start)
            $p.BeginErrorReadLine()
            $p.BeginOutputReadLine()
            $opened=0
            while(!$p.HasExited -and $clock.Elapsed.TotalSeconds -lt 60){
                [Windows.Forms.Application]::DoEvents()
                $child=$desktop.GetMethod('GetWindow',$s).Invoke($null,@($frame.Handle,[uint32]5))
                if($asm.GetType('Push110').GetMethod('IsAppWindow',$s).Invoke($null,@($child,$p.Id))){
                    if(!$opened){
                        $frame.Show()
                        $opened=$clock.ElapsedMilliseconds
                        if(!$desktop.GetMethod('SetWindowPos',$s).Invoke($null,@(
                            $child,[IntPtr]::Zero,0,0,$size.Width,$size.Height,[uint32]0x4014))){
                            throw 'Cannot fit the application window'
                        }
                    }
                    if($clock.ElapsedMilliseconds-$opened -ge 12000){break}
                }
                Start-Sleep -Milliseconds 80
            }
            if(!$opened -or $p.HasExited -or $clock.Elapsed.TotalSeconds -ge 60){throw 'Missing window'}
            $p.Refresh()
            $rect=@($child,[Drawing.Rectangle]::Empty)
            if($frame.ClientSize -ne $size -or !$desktop.GetMethod('GetClientRect',$s).Invoke($null,$rect) -or
               $rect[1].Size -ne $size){throw 'Unexpected application window size'}
            if(!(Get-ChildItem -LiteralPath $archive -Filter '*.ok')){throw 'Archive not mapped'}
            '{0} open_ms={1} private_MiB={2:N1} ws_MiB={3:N1} cpu_ms={4:N0}' -f $mode,$opened,($p.PrivateMemorySize64/1MB),($p.WorkingSet64/1MB),$p.TotalProcessorTime.TotalMilliseconds
        } finally {
            if($p){
                if(!$p.HasExited){
                    if($asm.GetType('Push110').GetMethod('IsAppWindow',$s).Invoke($null,@($child,$p.Id))){
                        $null=$desktop.GetMethod('PostMessage',$s).Invoke($null,@($child,16,0,0))
                    }
                    if(!$p.WaitForExit(12000)){throw 'Window did not close'}
                }
                $p.Dispose()
            }
            $shared.GetMethod('Detach',$s).Invoke($null,@($item))
            $frame.Dispose()
        }
    }
} finally {
    $shared.GetMethod('ReleaseCode',$s).Invoke($null,$null)
    $lock.Dispose()
}
