param([Parameter(Mandatory=$true)][string]$TestExe)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $TestExe).Path
$dir=Split-Path $exe
if((Split-Path $exe -Leaf) -cne 'SmartReserve.exe' -or (Split-Path $dir -Leaf) -notmatch ' - VM( \(\d+\))?$'){throw 'Expected isolated VM build'}
& (Join-Path $PSScriptRoot test_api.ps1) -VmApi -TestExe $exe
$apk='app-release-2.16.2-73.apk'
$original=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "../../$apk")).Path
$sha='7D606DEF2DD2BAA6AA47D7DC1BB8FC010244125CC4037D5B386BF435AB6BE43B'
if((Get-FileHash -LiteralPath $original).Hash -cne $sha){throw 'Unexpected APK'}
$iso=Join-Path $dir 'SR-VM-API-2.16.2.iso'
if(Test-Path -LiteralPath $iso){throw 'ISO already exists'}
if(!('ApiDisc' -as [type])){
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Runtime.InteropServices.ComTypes;
public static class ApiDisc {
    public static void Write(object raw, string path, long size) {
        var source=(IStream)raw;
        byte[] buffer=new byte[1048576];
        IntPtr n=System.Runtime.InteropServices.Marshal.AllocCoTaskMem(4);
        try {
            using(var output=File.Open(path,FileMode.CreateNew)) {
                while(size>0) {
                    int count=(int)Math.Min(size,buffer.Length);
                    source.Read(buffer,count,n);
                    if(System.Runtime.InteropServices.Marshal.ReadInt32(n)!=count) throw new EndOfStreamException();
                    output.Write(buffer,0,count);
                    size-=count;
                }
            }
        } finally {System.Runtime.InteropServices.Marshal.FreeCoTaskMem(n);}
    }
}
"@
}
$image=New-Object -ComObject IMAPI2FS.MsftFileSystemImage
$image.FileSystemsToCreate=3
$image.VolumeName='SR_API_216'
$streams=@()
$tmp=Join-Path $dir ([guid]::NewGuid().ToString('N')+'.tmp')
try {
    foreach($source in $exe,$original){
        $stream=New-Object -ComObject ADODB.Stream
        $stream.Type=1
        $stream.Open()
        $streams+=$stream
        $stream.LoadFromFile($source)
        $image.Root.AddFile([IO.Path]::GetFileName($source),$stream)
    }
    $result=$image.CreateResultImage()
    [ApiDisc]::Write($result.ImageStream,$tmp,([long]$result.TotalBlocks*$result.BlockSize))
    [IO.File]::Move($tmp,$iso)
} finally {foreach($stream in $streams){$stream.Close()}}
Get-FileHash -LiteralPath $iso
